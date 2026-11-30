using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CmlLib.Core.Auth;

namespace WinterClient;

// Microsoft -> Xbox Live -> XSTS -> Minecraft login using the device-code flow.
public static class MicrosoftAuth
{
    const string ClientId = "00000000402b5328";
    const string Scope = "service::user.auth.xboxlive.com::MBI_SSL";
    static readonly HttpClient Http = new();

    public static async Task<MSession> LoginAsync(Action<string, string> showCode)
    {
        var dc = await PostForm("https://login.live.com/oauth20_connect.srf", new()
        {
            ["client_id"] = ClientId, ["scope"] = Scope, ["response_type"] = "device_code"
        });
        var deviceCode = dc.GetProperty("device_code").GetString()!;
        var userCode = dc.GetProperty("user_code").GetString()!;
        var url = dc.TryGetProperty("verification_uri", out var vu) ? vu.GetString()! : "https://www.microsoft.com/link";
        var interval = dc.TryGetProperty("interval", out var iv) ? iv.GetInt32() : 5;
        var expires = dc.TryGetProperty("expires_in", out var ex) ? ex.GetInt32() : 900;
        showCode(userCode, url);

        string? msToken = null;
        var deadline = DateTime.UtcNow.AddSeconds(expires);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(Math.Max(interval, 2) * 1000);
            var r = await PostForm("https://login.live.com/oauth20_token.srf", new()
            {
                ["client_id"] = ClientId,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                ["device_code"] = deviceCode
            });
            if (r.TryGetProperty("access_token", out var at)) { msToken = at.GetString(); break; }
            var err = r.TryGetProperty("error", out var e) ? e.GetString() : "unknown";
            if (err is "authorization_pending" or "slow_down") continue;
            throw new Exception("Microsoft login failed: " + err);
        }
        if (msToken == null) throw new Exception("Login code expired. Try again.");

        var xbl = await PostJson("https://user.auth.xboxlive.com/user/authenticate", new
        {
            Properties = new { AuthMethod = "RPS", SiteName = "user.auth.xboxlive.com", RpsTicket = "t=" + msToken },
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT"
        });
        var xblToken = xbl.GetProperty("Token").GetString()!;

        var xsts = await PostJson("https://xsts.auth.xboxlive.com/xsts/authorize", new
        {
            Properties = new { SandboxId = "RETAIL", UserTokens = new[] { xblToken } },
            RelyingParty = "rp://api.minecraftservices.com/",
            TokenType = "JWT"
        });
        var xstsToken = xsts.GetProperty("Token").GetString()!;
        var uhs = xsts.GetProperty("DisplayClaims").GetProperty("xui")[0].GetProperty("uhs").GetString()!;

        var mc = await PostJson("https://api.minecraftservices.com/authentication/login_with_xbox", new
        {
            identityToken = $"XBL3.0 x={uhs};{xstsToken}"
        });
        var mcToken = mc.GetProperty("access_token").GetString()!;

        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mcToken);
        using var resp = await Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
            throw new Exception("This Microsoft account doesn't own Minecraft Java Edition.");
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var name = doc.RootElement.GetProperty("name").GetString()!;
        var id = doc.RootElement.GetProperty("id").GetString()!;
        return new MSession(name, mcToken, id) { UserType = "msa" };
    }

    static async Task<JsonElement> PostForm(string url, Dictionary<string, string> form)
    {
        using var resp = await Http.PostAsync(url, new FormUrlEncodedContent(form));
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    static async Task<JsonElement> PostJson(string url, object body)
    {
        // Xbox needs exact PascalCase names, so serialize with default options (not web/camelCase).
        var json = JsonSerializer.Serialize(body);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync(url, content);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            if (text.Contains("2148916233")) throw new Exception("This Microsoft account has no Xbox profile. Sign in at xbox.com once, then retry.");
            if (text.Contains("2148916238")) throw new Exception("Child account: add it to a Family group first.");
            var step = new Uri(url).Host.Split('.')[0];
            var detail = text.Length > 120 ? text[..120] : text;
            throw new Exception($"Login step '{step}' failed ({(int)resp.StatusCode}): {detail}");
        }
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }
}

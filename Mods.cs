using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace WinterClient;

// Installs the Fabric loader for the chosen Minecraft version (via meta.fabricmc.net).
public static class Fabric
{
    static readonly HttpClient Http = new();

    public static async Task<HashSet<string>> SupportedGameVersionsAsync()
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://meta.fabricmc.net/v2/versions/game"));
        return doc.RootElement.EnumerateArray().Select(e => e.GetProperty("version").GetString()!).ToHashSet();
    }

    public static async Task<string> InstallAsync(string mc, string gameDir)
    {
        using var list = JsonDocument.Parse(await Http.GetStringAsync($"https://meta.fabricmc.net/v2/versions/loader/{mc}"));
        string? loader = null;
        foreach (var e in list.RootElement.EnumerateArray())
        {
            var l = e.GetProperty("loader");
            if (l.GetProperty("stable").GetBoolean()) { loader = l.GetProperty("version").GetString(); break; }
        }
        if (loader == null) throw new Exception("Fabric doesn't support Minecraft " + mc + ".");

        var profile = await Http.GetStringAsync($"https://meta.fabricmc.net/v2/versions/loader/{mc}/{loader}/profile/json");
        using var pd = JsonDocument.Parse(profile);
        var id = pd.RootElement.GetProperty("id").GetString()!;
        var dir = Path.Combine(gameDir, "versions", id);
        var file = Path.Combine(dir, id + ".json");
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(file, profile);
        }
        return id;
    }
}

// Shared mods: everything in the "mods" folder of the GitHub repo is downloaded by every client on PLAY.
// Admins publish by uploading a jar into that folder with a GitHub token (never saved by the app).
public static class ModSync
{
    // CHANGE THIS to your public GitHub repo ("owner/name") that holds the shared mods.
    public const string Repo = "martinekjanco-lab/WinterOSSuPERFIX";
    const string Dir = "mods";
    const long MaxSize = 100L * 1024 * 1024;

    static readonly HttpClient Http = Make();
    static HttpClient Make()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("WinterClient");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    public record RemoteMod(string Name, string Sha, string DownloadUrl, long Size);

    public static async Task<List<RemoteMod>> ListRemoteAsync()
    {
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/contents/{Dir}");
        if (resp.StatusCode == HttpStatusCode.NotFound) return new();
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var list = new List<RemoteMod>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var name = e.GetProperty("name").GetString()!;
            if (e.GetProperty("type").GetString() != "file" || !name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new(name, e.GetProperty("sha").GetString()!, e.GetProperty("download_url").GetString()!, e.GetProperty("size").GetInt64()));
        }
        return list;
    }

    // Makes the local mods folder match the published list.
    public static async Task SyncAsync(string gameDir, Action<string> status)
    {
        var remote = await ListRemoteAsync();
        var mods = Path.Combine(gameDir, "mods");
        Directory.CreateDirectory(mods);
        var keep = new HashSet<string>(remote.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(mods, "*.jar"))
            if (!keep.Contains(Path.GetFileName(f))) File.Delete(f);

        foreach (var m in remote)
        {
            var dest = Path.Combine(mods, Path.GetFileName(m.Name));
            if (File.Exists(dest) && GitBlobSha(dest) == m.Sha) continue;
            if (m.Size > MaxSize) continue;
            status("Downloading mod " + m.Name);
            var bytes = await Http.GetByteArrayAsync(m.DownloadUrl);
            if (bytes.Length < 4 || bytes[0] != 0x50 || bytes[1] != 0x4B) throw new Exception("Bad mod file: " + m.Name);
            await File.WriteAllBytesAsync(dest, bytes);
        }
    }

    public static async Task PublishAsync(string token, string localPath)
    {
        var name = Path.GetFileName(localPath);
        var url = $"https://api.github.com/repos/{Repo}/contents/{Dir}/{Uri.EscapeDataString(name)}";
        string? sha = null;
        using (var g = await Send(HttpMethod.Get, url, token, null))
            if (g.IsSuccessStatusCode)
            {
                using var d = JsonDocument.Parse(await g.Content.ReadAsStringAsync());
                sha = d.RootElement.GetProperty("sha").GetString();
            }
        var body = new Dictionary<string, object>
        {
            ["message"] = "Add mod " + name + " [skip ci]",
            ["content"] = Convert.ToBase64String(await File.ReadAllBytesAsync(localPath))
        };
        if (sha != null) body["sha"] = sha;
        using var r = await Send(HttpMethod.Put, url, token, JsonSerializer.Serialize(body));
        if (!r.IsSuccessStatusCode) throw new Exception(Explain(r.StatusCode));
    }

    public static async Task RemoveAllAsync(string token)
    {
        foreach (var m in await ListRemoteAsync())
        {
            var url = $"https://api.github.com/repos/{Repo}/contents/{Dir}/{Uri.EscapeDataString(m.Name)}";
            var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["message"] = "Remove mod " + m.Name + " [skip ci]", ["sha"] = m.Sha });
            using var r = await Send(HttpMethod.Delete, url, token, body);
            if (!r.IsSuccessStatusCode) throw new Exception(Explain(r.StatusCode));
        }
    }

    static Task<HttpResponseMessage> Send(HttpMethod method, string url, string token, string? json)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (json != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return Http.SendAsync(req);
    }

    static string Explain(HttpStatusCode c) => c switch
    {
        HttpStatusCode.Unauthorized => "Bad GitHub token.",
        HttpStatusCode.Forbidden or HttpStatusCode.NotFound => "Token has no write access to " + Repo + ".",
        _ => "GitHub error " + (int)c + "."
    };

    static string GitBlobSha(string path)
    {
        var data = File.ReadAllBytes(path);
        var header = Encoding.ASCII.GetBytes($"blob {data.Length}\0");
        using var sha = SHA1.Create();
        sha.TransformBlock(header, 0, header.Length, null, 0);
        sha.TransformFinalBlock(data, 0, data.Length);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }
}

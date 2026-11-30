using System;
using System.IO;
using System.Security.Cryptography;

namespace WinterClient;

public static class Security
{
    // Admin code is stored only as a salted PBKDF2 hash (current code: "admin").
    // To change it: compute Hash("your new code") once, and paste the result below.
    static readonly byte[] Salt = Convert.FromHexString("7F3A9C21D85E4B60A1C2E9F40B7D3586");
    const string AdminHash = "1531B9E38EE6E9CBA41CE50DF5F57B4FF769E1B4A5E7F7A2E3DCE2423FEA49E8";

    static int fails;
    static DateTime lockUntil = DateTime.MinValue;

    public static string Hash(string pw) =>
        Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(pw, Salt, 200000, HashAlgorithmName.SHA256, 32));

    public static bool CheckAdmin(string? pw, out string message)
    {
        message = "";
        if (DateTime.UtcNow < lockUntil)
        {
            message = $"Too many tries. Wait {(int)(lockUntil - DateTime.UtcNow).TotalSeconds + 1}s.";
            return false;
        }
        var ok = CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(Hash(pw ?? "")), Convert.FromHexString(AdminHash));
        if (ok) { fails = 0; return true; }
        if (++fails >= 5) { fails = 0; lockUntil = DateTime.UtcNow.AddSeconds(30); message = "Locked for 30 seconds."; }
        else message = "Wrong code.";
        return false;
    }

    // A real .jar is a zip file: it must start with "PK" and be under 100 MB.
    public static bool IsValidJar(string path, out string error)
    {
        error = "";
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || !fi.Extension.Equals(".jar", StringComparison.OrdinalIgnoreCase)) { error = "Not a .jar file."; return false; }
            if (fi.Length > 100L * 1024 * 1024) { error = "File is too big (over 100 MB)."; return false; }
            var head = new byte[4];
            using var fs = fi.OpenRead();
            if (fs.Read(head, 0, 4) < 4 || head[0] != 0x50 || head[1] != 0x4B) { error = "Not a valid .jar file."; return false; }
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    public static string Sha256File(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }
}

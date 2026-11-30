using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace WinterClient;

// Installs the Winter panorama resource pack and turns it on, so the Minecraft main menu uses it.
public static class Theme
{
    const string PackFile = "WinterClient.zip";
    const string PackEntry = "file/" + PackFile;

    public static void Install(string gameDir)
    {
        try
        {
            var packs = Path.Combine(gameDir, "resourcepacks");
            Directory.CreateDirectory(packs);
            using var res = typeof(Theme).Assembly.GetManifestResourceStream("winter-pack.zip");
            if (res == null) return;
            using (var fs = File.Create(Path.Combine(packs, PackFile))) res.CopyTo(fs);

            var opt = Path.Combine(gameDir, "options.txt");
            var lines = File.Exists(opt) ? File.ReadAllLines(opt).ToList() : new List<string>();
            var i = lines.FindIndex(l => l.StartsWith("resourcePacks:"));
            if (i < 0) lines.Add("resourcePacks:[\"vanilla\",\"" + PackEntry + "\"]");
            else if (!lines[i].Contains(PackEntry))
            {
                var v = lines[i].Substring("resourcePacks:".Length).Trim().TrimEnd(']');
                lines[i] = "resourcePacks:" + (v.EndsWith("[") ? v : v + ",") + "\"" + PackEntry + "\"]";
            }
            File.WriteAllLines(opt, lines);
        }
        catch { /* the background is optional; never block launching */ }
    }
}

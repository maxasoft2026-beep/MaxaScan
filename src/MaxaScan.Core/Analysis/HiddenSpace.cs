using System.Diagnostics;
using System.Text.RegularExpressions;
using MaxaScan.Core.Cleanup;
using MaxaScan.Core.Index;
using MaxaScan.Core.Model;

namespace MaxaScan.Core.Analysis;

/// <summary>
/// Space that is easy to miss: recycle bins of all users, shadow copies, the Windows Update cache,
/// the previous Windows, hiberfil.sys, pagefile.sys, temporary folders, browser caches. Only measured here – cleaning is in Cleanup.Cleaner.
/// </summary>
public static class HiddenSpace
{
    public static List<HiddenItem> Measure(FileIndex? index, string driveRoot)
    {
        var items = new List<HiddenItem>();
        var drive = driveRoot.TrimEnd('\\') + "\\";

        long SizeOf(string path)
        {
            if (index is not null && path.StartsWith(index.Root, StringComparison.OrdinalIgnoreCase))
            {
                var i = index.Find(path);
                if (i >= 0) return index.Size(i);
            }
            try
            {
                if (File.Exists(path)) return new FileInfo(path).Length;
                if (!Directory.Exists(path)) return 0;
                return new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = 0 })
                    .Sum(f => f.Length);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
        }

        void Add(string kind, string path, string note = "")
        {
            var s = SizeOf(path);
            if (s > 0) items.Add(new HiddenItem { Kind = kind, Path = path, Size = s, Note = note });
        }

        // Temporary files: also how much of it is old enough to be cleaned.
        void AddTemp(string path)
        {
            var i = index?.Find(path) ?? -1;
            if (i < 0) { Add("temp", path); return; }
            if (index!.Size(i) <= (10 << 20)) return;
            var cutoff = (DateTime.UtcNow - Cleaner.TempAge).ToFileTimeUtc();
            long old = 0;
            var stack = new Stack<int>();
            stack.Push(i);
            while (stack.Count > 0)
            {
                var k = stack.Pop();
                if (!index.IsDir(k)) { if (index.ModifiedFileTime(k) < cutoff) old += index.Size(k); }
                else for (var c = index.FirstChild(k); c >= 0; c = index.NextSibling(c)) stack.Push(c);
            }
            items.Add(new HiddenItem { Kind = "temp", Path = path, Size = index.Size(i), Cleanable = old });
        }

        Add("recycle", drive + "$Recycle.Bin");
        // The previous Windows and what an upgrade left behind.
        try
        {
            foreach (var d in new DirectoryInfo(drive).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }))
                if (Advisor.Of(d.FullName) is { Kind: "windowsold" or "winsetup" } a) Add(a.Kind, d.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Add("hiberfil", drive + "hiberfil.sys");
        Add("pagefile", drive + "pagefile.sys");
        Add("swapfile", drive + "swapfile.sys");
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.StartsWith(drive, StringComparison.OrdinalIgnoreCase))
        {
            Add("wucache", Path.Combine(windows, "SoftwareDistribution", "Download"));
            AddTemp(Path.Combine(windows, "Temp"));
            Add("dump", Path.Combine(windows, "MEMORY.DMP"));
            Add("dump", Path.Combine(windows, "LiveKernelReports"));
            Add("dump", Path.Combine(windows, "Panther", "monitor"));
            Add("winsxs", Path.Combine(windows, "WinSxS"));
            Add("installers", Path.Combine(windows, "Installer"), "msi");
        }
        // Temporary folders of every user profile on this drive.
        if (index is not null)
        {
            var users = index.Find(drive + "Users");
            if (users >= 0)
                foreach (var u in index.Children(users))
                {
                    if (!index.IsDir(u)) continue;
                    var home = index.FullPath(u);
                    AddTemp(Path.Combine(home, "AppData", "Local", "Temp"));
                    foreach (var (folder, profiles) in Browsers)
                    {
                        var data = Path.Combine(home, folder);
                        if (index.Find(data) is not (>= 0 and var b)) continue;
                        var caches = index.Children(b).Where(index.IsDir).SelectMany(p => profiles.Select(c => Path.Combine(index.FullPath(p), c)))
                            .Where(c => index.Find(c) >= 0 && Advisor.Of(c).Kind == "browsercache").ToList();
                        var size = caches.Sum(c => index.Size(index.Find(c)));
                        if (size > (10 << 20)) items.Add(new HiddenItem { Kind = "browsercache", Path = data, Size = size, Targets = caches });
                    }
                    var down = index.Find(Path.Combine(home, "Downloads"));
                    if (down >= 0 && index.Size(down) > (100 << 20)) items.Add(new HiddenItem { Kind = "downloads", Path = index.FullPath(down), Size = index.Size(down) });
                }
        }
        var shadow = ShadowStorage(drive.TrimEnd('\\'));
        if (shadow > 0) items.Add(new HiddenItem { Kind = "shadow", Path = drive + "System Volume Information", Size = shadow });
        return items.OrderByDescending(i => i.Size).ToList();
    }

    /// <summary>Where browsers keep their profiles, and the cache folders in each profile (not passwords, bookmarks or history).</summary>
    private static readonly (string Folder, string[] Caches)[] Browsers =
    [
        (@"AppData\Local\Google\Chrome\User Data", ["Cache", "Code Cache", "GPUCache"]),
        (@"AppData\Local\Microsoft\Edge\User Data", ["Cache", "Code Cache", "GPUCache"]),
        (@"AppData\Local\BraveSoftware\Brave-Browser\User Data", ["Cache", "Code Cache", "GPUCache"]),
        (@"AppData\Local\Vivaldi\User Data", ["Cache", "Code Cache", "GPUCache"]),
        (@"AppData\Local\Mozilla\Firefox\Profiles", ["cache2"]),
    ];

    /// <summary>What a cleaning can really free (old servers do not say it themselves).</summary>
    public static long CanFree(IEnumerable<HiddenItem> items) =>
        items.Where(h => h.Kind is "recycle" or "temp" or "wucache" or "windowsold" or "winsetup" or "browsercache" or "dump" or "quarantine").Sum(h => h.Cleanable ?? h.Size);

    /// <summary>Space used by shadow copies (vssadmin, administrators only). 0 if unknown.</summary>
    public static long ShadowStorage(string volume)
    {
        try
        {
            var psi = new ProcessStartInfo("vssadmin", $"list shadowstorage /for={volume}")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return 0;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            // "Used Shadow Copy Storage space: 1.23 GB (1%)" – the line text depends on the language of Windows, the number not.
            var m = Regex.Match(text, @":\s*([\d.,]+)\s*(B|KB|MB|GB|TB)\s*\(", RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            var v = double.Parse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
            return (long)(v * m.Groups[2].Value.ToUpperInvariant() switch
            {
                "KB" => 1L << 10, "MB" => 1L << 20, "GB" => 1L << 30, "TB" => 1L << 40, _ => 1,
            });
        }
        catch { return 0; }
    }
}

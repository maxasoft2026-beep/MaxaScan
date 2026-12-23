using System.Diagnostics;
using System.Text.RegularExpressions;
using MaxaScan.Core.Index;
using MaxaScan.Core.Model;

namespace MaxaScan.Core.Analysis;

/// <summary>
/// Space that is easy to miss: recycle bins of all users, shadow copies, the Windows Update cache,
/// hiberfil.sys, pagefile.sys, temporary folders and old installers. Only measured here – nothing is deleted.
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

        Add("recycle", drive + "$Recycle.Bin");
        Add("hiberfil", drive + "hiberfil.sys");
        Add("pagefile", drive + "pagefile.sys");
        Add("swapfile", drive + "swapfile.sys");
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.StartsWith(drive, StringComparison.OrdinalIgnoreCase))
        {
            Add("wucache", Path.Combine(windows, "SoftwareDistribution", "Download"));
            Add("temp", Path.Combine(windows, "Temp"));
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
                    var temp = Path.Combine(index.FullPath(u), "AppData", "Local", "Temp");
                    var t = index.Find(temp);
                    if (t >= 0 && index.Size(t) > (10 << 20)) items.Add(new HiddenItem { Kind = "temp", Path = temp, Size = index.Size(t) });
                }
        }
        var shadow = ShadowStorage(drive.TrimEnd('\\'));
        if (shadow > 0) items.Add(new HiddenItem { Kind = "shadow", Path = drive + "System Volume Information", Size = shadow });
        return items.OrderByDescending(i => i.Size).ToList();
    }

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

using MaxaScan.Core.Infrastructure;
using Microsoft.Win32;

namespace MaxaScan.Core.Cleanup;

/// <summary>
/// What MaxaScan keeps outside Program Files, for the uninstaller: the folder of the service and the folder of every
/// user. Logs, update files and marks always go. The saved data (scans, history, settings, pairing) go only when the
/// person says so, and the files in quarantine – the person's own files – only after a second yes.
/// </summary>
public sealed class Leftovers(IEnumerable<string> dirs)
{
    private readonly List<string> _dirs = dirs.Where(IsPlainFolder).ToList();

    /// <summary>The service's folder and AppData\Local\MaxaScan of every profile on this computer.</summary>
    public static IEnumerable<string> AllDirs()
    {
        var list = new List<string> { AppPaths.ServiceDir, AppPaths.UserDir };
        try
        {
            using var profiles = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            foreach (var sid in profiles?.GetSubKeyNames() ?? [])
            {
                using var k = profiles!.OpenSubKey(sid);
                if (k?.GetValue("ProfileImagePath") is string home && home.Length > 3) list.Add(Path.Combine(home, "AppData", "Local", "MaxaScan"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return list.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsPlainFolder(string dir)
    {
        try { return Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsTechnical(FileSystemInfo e) =>
        e is DirectoryInfo ? e.Name.Equals("update", StringComparison.OrdinalIgnoreCase)
        : e.Extension.ToLowerInvariant() is ".log" or ".tmp" || e.Name.StartsWith("health-", StringComparison.OrdinalIgnoreCase) && e.Extension == ".ok";

    private static bool IsQuarantineList(FileSystemInfo e) => e.Name is "quarantine.json" or "delete-log.jsonl";

    /// <summary>Is there anything worth a question (more than logs and update files).</summary>
    public bool HasData() => _dirs.Any(d => new DirectoryInfo(d).EnumerateFileSystemInfos().Any(e => !IsTechnical(e)));

    /// <summary>The files still in quarantine and their size.</summary>
    public (int Count, long Size) Quarantined()
    {
        var items = _dirs.SelectMany(d => new Quarantine(d).Items()).Where(i => File.Exists(i.StoredPath) || Directory.Exists(i.StoredPath)).ToList();
        return (items.Count, items.Sum(i => i.Size));
    }

    /// <summary>Cleans up. With quarantined files left in place their list also stays, so a new installation can put them back.</summary>
    public void Remove(bool data, bool quarantine)
    {
        foreach (var d in _dirs)
        {
            var keepList = true;
            if (data)
            {
                var q = new Quarantine(d);
                if (quarantine) q.Purge(DateTime.MaxValue);
                keepList = q.Items().Any(i => File.Exists(i.StoredPath) || Directory.Exists(i.StoredPath));
            }
            foreach (var e in new DirectoryInfo(d).EnumerateFileSystemInfos().ToList())
            {
                if (!IsTechnical(e) && (!data || keepList && IsQuarantineList(e))) continue;
                try
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) { if (e is DirectoryInfo) Directory.Delete(e.FullName, false); else e.Delete(); }
                    else if (e is DirectoryInfo sub) Quarantine.DeleteTree(sub);
                    else { e.Attributes = FileAttributes.Normal; e.Delete(); }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            Quarantine.TryDeleteEmpty(d);
        }
    }
}

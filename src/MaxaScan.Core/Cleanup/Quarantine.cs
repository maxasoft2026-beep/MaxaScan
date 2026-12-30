using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Model;

namespace MaxaScan.Core.Cleanup;

/// <summary>
/// What is deleted through MaxaScan is first moved to a hidden folder on the same drive (instant, no copying)
/// and kept for 30 days; it can be put back with one click. After that it is deleted for good.
/// Every move, return and final delete is written to the delete log (who, when, what).
/// </summary>
public sealed class Quarantine
{
    public const string FolderName = ".MaxaScan-Quarantine";
    /// <summary>After the path of what is never moved or deleted (<see cref="Advisor.MayDelete"/>); the window has a text for it.</summary>
    public const string ProtectedMark = " – protected";
    private readonly string _dataDir;
    private readonly object _lock = new();

    public Quarantine(string dataDir) => _dataDir = dataDir;

    private string ListFile => Path.Combine(_dataDir, "quarantine.json");
    private string LogFile => Path.Combine(_dataDir, "delete-log.jsonl");

    public List<QuarantineItem> Items()
    {
        lock (_lock) return JsonStore.LoadOrNew<List<QuarantineItem>>(ListFile);
    }

    public DeleteResult Delete(IEnumerable<string> paths, string by, int days)
    {
        var result = new DeleteResult();
        lock (_lock)
        {
            var list = JsonStore.LoadOrNew<List<QuarantineItem>>(ListFile);
            foreach (var raw in paths)
            {
                var path = Path.GetFullPath(raw);
                try
                {
                    if (!Advisor.MayDelete(path)) { result.Failed.Add(path + ProtectedMark); continue; }
                    var isDir = Directory.Exists(path);
                    if (!isDir && !File.Exists(path)) { result.Failed.Add(path + " – not found"); continue; }
                    var root = Path.GetPathRoot(path)!;
                    if (string.Equals(path.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || path.Contains(FolderName, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Failed.Add(path + " – not allowed");
                        continue;
                    }
                    var size = isDir ? DirSize(path) : new FileInfo(path).Length;
                    var id = DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
                    var qroot = Path.Combine(root, FolderName);
                    var qdir = Directory.CreateDirectory(Path.Combine(qroot, id));
                    try { File.SetAttributes(qroot, FileAttributes.Hidden | FileAttributes.System | FileAttributes.Directory); } catch { }
                    var target = Path.Combine(qdir.FullName, Path.GetFileName(path.TrimEnd('\\')));
                    if (isDir) Directory.Move(path, target); else File.Move(path, target);
                    var item = new QuarantineItem
                    {
                        Id = id, OriginalPath = path, StoredPath = target, Size = size, IsDir = isDir, By = by,
                        DeletedUtc = DateTime.UtcNow, ExpiresUtc = DateTime.UtcNow.AddDays(days),
                    };
                    list.Add(item);
                    Log("quarantine", path, size, by);
                    result.Done.Add(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    result.Failed.Add(path + " – " + ex.Message);
                }
            }
            JsonStore.Save(ListFile, list);
        }
        return result;
    }

    public string Restore(string id, string by)
    {
        lock (_lock)
        {
            var list = JsonStore.LoadOrNew<List<QuarantineItem>>(ListFile);
            var item = list.FirstOrDefault(i => i.Id == id) ?? throw new InvalidOperationException("Not in quarantine");
            if (_purging.Contains(id)) throw new InvalidOperationException("Not in quarantine");
            var target = item.OriginalPath;
            if (File.Exists(target) || Directory.Exists(target))
            {
                var ext = Path.GetExtension(target);
                target = Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileNameWithoutExtension(target) + " (restored)" + ext);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (item.IsDir) Directory.Move(item.StoredPath, target); else File.Move(item.StoredPath, target);
            TryDeleteEmpty(Path.GetDirectoryName(item.StoredPath)!);
            list.Remove(item);
            JsonStore.Save(ListFile, list);
            Log("restore", target, item.Size, by);
            return target;
        }
    }

    private readonly HashSet<string> _purging = new();

    /// <summary>
    /// Deletes for good what has been in quarantine longer than its time. The files are deleted without holding the
    /// lock (a big folder or a slow network drive must not stop the window). What cannot be deleted now – a drive that
    /// is not connected, a file in use – stays in the list and is tried again the next time.
    /// </summary>
    public int Purge(DateTime? now = null, string by = "MaxaScan")
    {
        var t = now ?? DateTime.UtcNow;
        List<QuarantineItem> expired;
        lock (_lock)
        {
            expired = JsonStore.LoadOrNew<List<QuarantineItem>>(ListFile).Where(i => i.ExpiresUtc <= t && _purging.Add(i.Id)).ToList();
        }
        return DeleteForGood(expired, by, null).Count;
    }

    /// <summary>Deletes for good before the time is up, to free the space now: one item, or everything for an empty id.</summary>
    public (long Freed, int Left) PurgeNow(string id, string by, Action<long>? progress = null)
    {
        List<QuarantineItem> chosen;
        lock (_lock)
        {
            chosen = JsonStore.LoadOrNew<List<QuarantineItem>>(ListFile).Where(i => (id.Length == 0 || i.Id == id) && _purging.Add(i.Id)).ToList();
        }
        var (count, freed) = DeleteForGood(chosen, by, progress);
        return (freed, chosen.Count - count);
    }

    private (int Count, long Freed) DeleteForGood(List<QuarantineItem> expired, string by, Action<long>? progress)
    {
        var purged = 0;
        long freed = 0;
        foreach (var item in expired)
        {
            var gone = false;
            try { gone = DeleteStored(item); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            lock (_lock)
            {
                _purging.Remove(item.Id);
                if (!gone) continue;
                var list = JsonStore.LoadOrNew<List<QuarantineItem>>(ListFile);
                if (list.RemoveAll(i => i.Id == item.Id) == 0) continue;
                JsonStore.Save(ListFile, list);
                Log("purge", item.OriginalPath, item.Size, by);
                purged++;
                freed += item.Size;
            }
            progress?.Invoke(freed);
        }
        return (purged, freed);
    }

    /// <summary>True when the stored file or folder is no longer there.</summary>
    private static bool DeleteStored(QuarantineItem item)
    {
        // Only ever inside a quarantine folder, whatever the list says.
        var path = Path.GetFullPath(item.StoredPath);
        if (!path.Contains("\\" + FolderName + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        // Neither may the quarantine folder nor the folder of this file be a link to somewhere else.
        for (var up = Path.GetDirectoryName(path); up is not null && up.Contains(FolderName, StringComparison.OrdinalIgnoreCase); up = Path.GetDirectoryName(up))
            if (Directory.Exists(up) && (File.GetAttributes(up) & FileAttributes.ReparsePoint) != 0) return false;
        // The drive is not connected now: the file is still there, only out of reach.
        if (Path.GetPathRoot(path) is not { Length: > 0 } root || !Directory.Exists(root)) return false;
        if (Directory.Exists(path))
        {
            // The deleted "folder" may itself be a link.
            var dir = new DirectoryInfo(path);
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) Directory.Delete(path, false); else DeleteTree(dir);
        }
        else if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        if (Directory.Exists(path) || File.Exists(path) || !Directory.Exists(root)) return false;
        var holder = Path.GetDirectoryName(path)!;
        TryDeleteEmpty(holder);
        TryDeleteEmpty(Path.GetDirectoryName(holder)!);
        return true;
    }

    /// <summary>
    /// Deletes a folder with everything in it, read-only files too. A link to another folder is only taken away –
    /// what is behind it is never touched (Directory.Delete stops with an error at such links).
    /// </summary>
    internal static void DeleteTree(DirectoryInfo dir)
    {
        foreach (var e in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            if (e is DirectoryInfo sub && (e.Attributes & FileAttributes.ReparsePoint) == 0) { DeleteTree(sub); continue; }
            if ((e.Attributes & FileAttributes.ReadOnly) != 0) e.Attributes &= ~FileAttributes.ReadOnly;
            if (e is DirectoryInfo) Directory.Delete(e.FullName, false); else e.Delete();
        }
        if ((dir.Attributes & FileAttributes.ReadOnly) != 0) dir.Attributes &= ~FileAttributes.ReadOnly;
        Directory.Delete(dir.FullName, false);
    }

    public List<DeleteLogEntry> LogEntries(int max = 1000)
    {
        lock (_lock)
        {
            if (!File.Exists(LogFile)) return new();
            return File.ReadLines(LogFile).Reverse().Take(max)
                .Select(l => { try { return System.Text.Json.JsonSerializer.Deserialize<DeleteLogEntry>(l, JsonStore.Options); } catch { return null; } })
                .Where(e => e is not null).Select(e => e!).ToList();
        }
    }

    /// <summary>A cleaning (not through the quarantine) in the same log.</summary>
    public void LogClean(string path, long size, string by) { lock (_lock) Log("clean", path, size, by); }

    private void Log(string action, string path, long size, string by) =>
        JsonStore.AppendLine(LogFile, new DeleteLogEntry
        {
            TimeUtc = DateTime.UtcNow, Action = action, Path = path, Size = size, By = by, Machine = Environment.MachineName,
        });

    private static long DirSize(string path)
    {
        try
        {
            return new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = 0 })
                .Sum(f => f.Length);
        }
        catch { return 0; }
    }

    internal static void TryDeleteEmpty(string dir)
    {
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
    }
}

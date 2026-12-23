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

    /// <summary>Deletes for good what has been in quarantine longer than its time.</summary>
    public int Purge(DateTime? now = null, string by = "MaxaScan")
    {
        var t = now ?? DateTime.UtcNow;
        var purged = 0;
        lock (_lock)
        {
            var list = JsonStore.LoadOrNew<List<QuarantineItem>>(ListFile);
            foreach (var item in list.Where(i => i.ExpiresUtc <= t).ToList())
            {
                try
                {
                    if (item.IsDir && Directory.Exists(item.StoredPath)) Directory.Delete(item.StoredPath, true);
                    else if (File.Exists(item.StoredPath)) File.Delete(item.StoredPath);
                    TryDeleteEmpty(Path.GetDirectoryName(item.StoredPath)!);
                    list.Remove(item);
                    Log("purge", item.OriginalPath, item.Size, by);
                    purged++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (purged > 0) JsonStore.Save(ListFile, list);
        }
        return purged;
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

    private static void TryDeleteEmpty(string dir)
    {
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
    }
}

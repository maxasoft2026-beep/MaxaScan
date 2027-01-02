using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using MaxaScan.Core.Index;

namespace MaxaScan.Core.Scanning;

/// <summary>
/// Ordinary scan: walks the folders with several threads. For drives that are not NTFS, network folders
/// and when there are no administrator rights. Links to other folders (junctions) are not followed.
/// </summary>
public static class WalkScanner
{
    private readonly record struct Entry(string Name, bool IsDir, long Size, long Modified, byte Flags);

    public static FileIndex Scan(string root, Action<double>? progress = null, CancellationToken ct = default, bool quiet = false)
    {
        var sw = Stopwatch.StartNew();
        root = Path.GetFullPath(root);
        var index = new FileIndex(root) { Method = "walk" };
        // Folders are listed in parallel; the index is filled by one thread (it is not thread-safe).
        var pending = new BlockingCollection<(int Parent, string Path)>();
        var results = new ConcurrentQueue<(int Parent, string Path, List<Entry> Entries)>();
        var outstanding = 1;
        pending.Add((0, root));
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };
        var workers = Math.Clamp(Environment.ProcessorCount, 2, 8);
        var done = new ManualResetEventSlim(false);
        long listed = 0;

        void Worker()
        {
            foreach (var (parent, path) in pending.GetConsumingEnumerable(ct))
            {
                var list = new List<Entry>();
                try
                {
                    var e = new FileSystemEnumerable<Entry>(path,
                        (ref FileSystemEntry f) => new Entry(f.FileName.ToString(), f.IsDirectory,
                            f.IsDirectory ? 0 : f.Length, f.LastWriteTimeUtc.ToFileTime(),
                            (byte)(((f.Attributes & FileAttributes.Hidden) != 0 ? FileIndex.FlagHidden : 0) |
                                   ((f.Attributes & FileAttributes.System) != 0 ? FileIndex.FlagSystem : 0) |
                                   ((f.Attributes & FileAttributes.ReparsePoint) != 0 ? FileIndex.FlagReparse : 0))),
                        options);
                    list.AddRange(e);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                results.Enqueue((parent, path, list));
                Interlocked.Increment(ref listed);
                done.Set();
            }
        }

        var threads = Enumerable.Range(0, workers).Select(_ => new Thread(() =>
        {
            try { Infrastructure.QuietThread.Run(quiet, Worker); } catch (OperationCanceledException) { }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToArray();
        foreach (var t in threads) t.Start();

        try
        {
            while (outstanding > 0)
            {
                ct.ThrowIfCancellationRequested();
                done.Wait(200, ct);
                done.Reset();
                while (results.TryDequeue(out var r))
                {
                    outstanding--;
                    foreach (var e in r.Entries)
                    {
                        var flags = (byte)(e.Flags | (e.IsDir ? FileIndex.FlagDir : 0));
                        var i = index.Add(e.Name, r.Parent, e.Size, Allocated(e.Size), e.Modified, 0, flags, 0);
                        if (e.IsDir && (e.Flags & FileIndex.FlagReparse) == 0)
                        {
                            outstanding++;
                            pending.Add((i, Path.Combine(r.Path, e.Name)), ct);
                        }
                    }
                    if (progress is not null && listed % 256 == 0) progress(Math.Min(0.95, 1 - 1.0 / (1 + listed / 5000.0)));
                }
            }
        }
        finally
        {
            pending.CompleteAdding();
        }
        foreach (var t in threads) t.Join();
        index.Trim();
        index.Finish();
        index.ScannedUtc = DateTime.UtcNow;
        index.Duration = sw.Elapsed;
        progress?.Invoke(1);
        return index;
    }

    /// <summary>Size on disk without asking the disk: whole 4 KB clusters (most NTFS drives).</summary>
    private static long Allocated(long size) => (size + 4095) / 4096 * 4096;
}

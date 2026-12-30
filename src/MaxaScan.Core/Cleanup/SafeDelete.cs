using System.Runtime.InteropServices;
using System.Text;
using MaxaScan.Core.Scanning;
using Microsoft.Win32.SafeHandles;

namespace MaxaScan.Core.Cleanup;

/// <summary>
/// Deletes inside one folder and never outside it. Every file is opened first and its true place is checked through
/// the open handle, so a link put there by somebody (even in the middle of the work) cannot lead the service, which
/// runs with full rights, to other files. Links are only taken away; what is behind them stays.
/// </summary>
internal sealed class SafeDelete
{
    private readonly string _root;       // the true path, with a backslash at the end
    private readonly CancellationToken _ct;
    private readonly Action<long> _freed;

    public long Freed { get; private set; }
    public int Removed { get; private set; }
    public int Skipped { get; private set; }

    public SafeDelete(string root, Action<long>? freed = null, CancellationToken ct = default)
    {
        _root = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        _freed = freed ?? (_ => { });
        _ct = ct;
    }

    /// <summary>Deletes what is in the folder; with <paramref name="before"/> only what was neither made nor changed since then.</summary>
    /// <param name="keep">Names left in place in this folder.</param>
    public void Contents(DateTime? before = null, params string[] keep) => Walk(new DirectoryInfo(_root), before, keep);

    /// <summary>Deletes one file that lies directly in the folder.</summary>
    public void One(string file) => Remove(file, false, new FileInfo(file).Length);

    /// <summary>Deletes the folder with everything in it.</summary>
    public void All()
    {
        Walk(new DirectoryInfo(_root), null, []);
        if (Skipped == 0) Remove(_root.TrimEnd('\\'), true, 0);
    }

    private void Walk(DirectoryInfo dir, DateTime? before, string[] keep)
    {
        List<FileSystemInfo> entries;
        try { entries = dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Skipped++; return; }
        foreach (var e in entries)
        {
            _ct.ThrowIfCancellationRequested();
            if (keep.Contains(e.Name, StringComparer.OrdinalIgnoreCase)) continue;
            var link = (e.Attributes & FileAttributes.ReparsePoint) != 0;
            var tooNew = before is { } b && (e.LastWriteTimeUtc >= b || e.CreationTimeUtc >= b);
            if (e is DirectoryInfo sub && !link)
            {
                Walk(sub, before, []);
                // A folder with something left in it stays (that is not a failure when only old files are cleaned).
                if (before is null) Remove(sub.FullName, true, 0);
                else if (!tooNew && IsEmpty(sub.FullName)) Remove(sub.FullName, true, 0);
                continue;
            }
            if (tooNew) continue;
            Remove(e.FullName, e is DirectoryInfo, e is FileInfo f && !link ? f.Length : 0);
        }
    }

    private static bool IsEmpty(string dir)
    {
        try { return !Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private const uint DELETE = 0x00010000, FILE_READ_ATTRIBUTES = 0x80;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const int FileDispositionInfoEx = 21;
    private const uint DISPOSITION_DELETE = 1, DISPOSITION_POSIX = 2, DISPOSITION_IGNORE_READONLY = 0x10;

    private void Remove(string path, bool isDir, long size)
    {
        // Backup semantics: opens folders, and with the backup and restore rights also what its old owner kept for himself.
        using var h = Native.CreateFileW(@"\\?\" + path, DELETE | FILE_READ_ATTRIBUTES, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE | Native.FILE_SHARE_DELETE,
            IntPtr.Zero, Native.OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (h.IsInvalid) { Skipped++; return; }
        if (!Inside(h, isDir)) { Skipped++; return; }
        if (size > 0) size = Frees(h, size);
        var flags = DISPOSITION_DELETE | DISPOSITION_POSIX | DISPOSITION_IGNORE_READONLY;
        if (!SetFileInformationByHandle(h, FileDispositionInfoEx, ref flags, 4))
        {
            // Not NTFS or an older Windows: the ordinary way.
            h.Dispose();
            try
            {
                if (isDir) Directory.Delete(path, false);
                else { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Skipped++; return; }
        }
        Removed++;
        Freed += size;
        _freed(Freed);
    }

    /// <summary>
    /// What really becomes free: nothing while the file has another name (hard links – Windows is full of them),
    /// and for a compressed or sparse file what it takes on the disk.
    /// </summary>
    private static long Frees(SafeFileHandle h, long size)
    {
        if (!GetFileInformationByHandleEx(h, 1 /* FileStandardInfo */, out var i, Marshal.SizeOf<FILE_STANDARD_INFO>())) return size;
        if (i.Links > 1) return 0;
        return i.Allocated > 0 ? Math.Min(i.Allocated, size) : size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_STANDARD_INFO { public long Allocated, End; public int Links; public byte DeletePending, Directory; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int kind, out FILE_STANDARD_INFO info, int size);

    private bool Inside(SafeFileHandle h, bool isDir)
    {
        var sb = new StringBuilder(33000);
        var n = GetFinalPathNameByHandleW(h, sb, sb.Capacity, 0);
        if (n == 0 || n >= sb.Capacity) return false;
        var real = sb.ToString();
        if (real.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) real = @"\\" + real[8..];
        else if (real.StartsWith(@"\\?\")) real = real[4..];
        return (isDir ? real.TrimEnd('\\') + "\\" : real).StartsWith(_root, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, int size, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle h, int kind, ref uint info, int size);

    // ---- the backup and restore rights an administrator has but does not use by default ----

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES { public int Count; public long Luid; public int Attributes; }

    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, int size, IntPtr previous, IntPtr needed);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    /// <summary>Needed for Windows.old, whose files belong to Windows itself. Off again when disposed.</summary>
    public static IDisposable BackupRights()
    {
        Set(true);
        return new Off();
    }

    private sealed class Off : IDisposable { public void Dispose() => Set(false); }

    private static void Set(bool on)
    {
        const uint adjust = 0x20, query = 0x8;
        if (!OpenProcessToken(GetCurrentProcess(), adjust | query, out var token)) return;
        try
        {
            foreach (var name in new[] { "SeBackupPrivilege", "SeRestorePrivilege" })
            {
                if (!LookupPrivilegeValueW(null, name, out var luid)) continue;
                var tp = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = on ? 2 : 0 };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
        }
        finally { CloseHandle(token); }
    }
}

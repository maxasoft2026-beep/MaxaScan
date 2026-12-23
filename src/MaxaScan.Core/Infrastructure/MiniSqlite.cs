using System.Runtime.InteropServices;

namespace MaxaScan.Core.Infrastructure;

/// <summary>
/// Reads rows from an SQLite file with the SQLite that comes with Windows (winsqlite3.dll), so no package is needed.
/// The file is copied first (with its -wal part): the program that owns it may keep it locked and half-written.
/// Read only; any problem gives an empty result.
/// </summary>
public static class MiniSqlite
{
    private const string Dll = "winsqlite3.dll";
    private const int SQLITE_ROW = 100;
    private const int SQLITE_OPEN_READONLY = 1;

    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_prepare16_v2(IntPtr db, [MarshalAs(UnmanagedType.LPWStr)] string sql, int bytes, out IntPtr stmt, IntPtr tail);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    private static extern int sqlite3_column_count(IntPtr stmt);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr sqlite3_column_text16(IntPtr stmt, int col);

    /// <summary>The rows of a query, every value as text (null for NULL).</summary>
    public static List<string?[]> Query(string file, string sql)
    {
        var rows = new List<string?[]>();
        if (!File.Exists(file)) return rows;
        var dir = Path.Combine(Path.GetTempPath(), "MaxaScan-db-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var copy = Path.Combine(dir, "copy.db");
            CopyShared(file, copy);
            if (File.Exists(file + "-wal")) CopyShared(file + "-wal", copy + "-wal");
            // Opened for writing only so SQLite can take the -wal part in; it is our own temporary copy.
            if (sqlite3_open_v2(copy, out var db, 2, IntPtr.Zero) != 0) { sqlite3_close_v2(db); return rows; }
            try
            {
                if (sqlite3_prepare16_v2(db, sql, -1, out var stmt, IntPtr.Zero) != 0) return rows;
                try
                {
                    var n = sqlite3_column_count(stmt);
                    while (sqlite3_step(stmt) == SQLITE_ROW)
                    {
                        var row = new string?[n];
                        for (var i = 0; i < n; i++)
                        {
                            var p = sqlite3_column_text16(stmt, i);
                            row[i] = p == IntPtr.Zero ? null : Marshal.PtrToStringUni(p);
                        }
                        rows.Add(row);
                    }
                }
                finally { sqlite3_finalize(stmt); }
            }
            finally { sqlite3_close_v2(db); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException) { }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
        return rows;
    }

    private static void CopyShared(string from, string to)
    {
        using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = new FileStream(to, FileMode.CreateNew, FileAccess.Write);
        src.CopyTo(dst);
    }
}

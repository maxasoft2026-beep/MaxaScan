using System.ComponentModel;
using System.Runtime.InteropServices;
using MaxaScan.Core.Index;

namespace MaxaScan.Core.Scanning;

/// <summary>
/// Keeps a fast-scan index up to date from the Windows change journal (USN Journal): only the files that
/// changed since the last look are read again. If the journal was reset or has lost entries, a full scan is needed.
/// </summary>
public sealed unsafe class UsnUpdater : IDisposable
{
    private readonly MftScanner _mft;
    private ulong _journalId;
    private long _nextUsn;
    private readonly HashSet<ulong> _pending = new();

    /// <summary>Files known to have changed and not put into the index yet.</summary>
    public int Pending => _pending.Count;

    public UsnUpdater(MftScanner mft)
    {
        _mft = mft;
        var j = Query();
        _journalId = j.UsnJournalID;
        _nextUsn = j.NextUsn;
    }

    private Native.USN_JOURNAL_DATA_V0 Query()
    {
        Native.USN_JOURNAL_DATA_V0 j;
        if (!Native.DeviceIoControl(_mft.Volume, Native.FSCTL_QUERY_USN_JOURNAL, null, 0, &j, sizeof(Native.USN_JOURNAL_DATA_V0), out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The change journal is not active on this drive");
        return j;
    }

    /// <summary>
    /// Reads which files have changed since the last look. Needs no index, so it may be on the disk meanwhile.
    /// False: the journal was reset or has lost entries, a full scan is needed.
    /// </summary>
    public bool Collect()
    {
        Native.USN_JOURNAL_DATA_V0 j;
        try { j = Query(); }
        catch (Win32Exception) { return false; }
        if (j.UsnJournalID != _journalId || _nextUsn < j.LowestValidUsn) return false;

        var changed = _pending;
        var buffer = new byte[1 << 16];
        var read = new Native.READ_USN_JOURNAL_DATA_V0
        {
            StartUsn = _nextUsn,
            ReasonMask = 0xFFFFFFFF,
            ReturnOnlyOnClose = 0,
            Timeout = 0,
            BytesToWaitFor = 0,
            UsnJournalID = _journalId,
        };
        fixed (byte* b = buffer)
        {
            while (true)
            {
                if (!Native.DeviceIoControl(_mft.Volume, Native.FSCTL_READ_USN_JOURNAL, &read, sizeof(Native.READ_USN_JOURNAL_DATA_V0), b, buffer.Length, out var got, IntPtr.Zero))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err == Native.ERROR_HANDLE_EOF) break;
                    return false;
                }
                if (got <= 8) { read.StartUsn = *(long*)b; break; }
                var next = *(long*)b;
                var p = 8;
                while (p + 60 <= got)
                {
                    var len = *(int*)(b + p);
                    if (len <= 0) break;
                    var major = *(ushort*)(b + p + 4);
                    if (major == 2)
                    {
                        changed.Add(*(ulong*)(b + p + 8) & 0xFFFFFFFFFFFF);
                        changed.Add(*(ulong*)(b + p + 16) & 0xFFFFFFFFFFFF);
                    }
                    p += len;
                }
                if (next == read.StartUsn) break;
                read.StartUsn = next;
            }
        }
        _nextUsn = read.StartUsn;
        return true;
    }

    /// <summary>Puts the collected changes into the index. Returns the number of changed files.</summary>
    public int ApplyTo(FileIndex index)
    {
        if (_pending.Count == 0) return 0;

        var touched = 0;
        foreach (var rec in _pending)
        {
            if (rec < 16 && rec != 5) continue;
            var i = index.ByFrn(rec);
            var now = _mft.ReadRecord((long)rec);
            if (now is null)
            {
                if (i > 0) { index.MarkDeleted(i); touched++; }
                continue;
            }
            var v = now.Value;
            if (rec == 5) continue;
            var parent = index.ByFrn(v.ParentRef);
            if (v.ParentRef == 5) parent = 0;
            if (parent < 0) parent = 0;
            if (i < 0)
            {
                i = index.Add(v.Name, parent, v.Size, v.Alloc, v.Modified, v.SecurityId, v.Flags, rec);
                index.RegisterFrn(rec, i);
            }
            else
            {
                var size = v.HasList && v.Size < index.Size(i) && !index.IsDir(i) ? index.Size(i) : v.Size;
                var alloc = v.HasList && v.Alloc < index.Alloc(i) && !index.IsDir(i) ? index.Alloc(i) : v.Alloc;
                index.SetName(i, v.Name);
                index.SetParent(i, parent);
                index.SetFile(i, size, alloc, v.Modified, v.SecurityId, v.Flags);
            }
            touched++;
        }
        _pending.Clear();
        _pending.TrimExcess();
        if (touched > 0)
        {
            index.Finish();
            index.ScannedUtc = DateTime.UtcNow;
        }
        return touched;
    }

    public void Dispose() => _mft.Dispose();
}

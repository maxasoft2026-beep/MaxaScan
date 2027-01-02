using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using MaxaScan.Core.Index;

namespace MaxaScan.Core.Scanning;

/// <summary>
/// Fast scan of an NTFS drive: reads the Master File Table ($MFT) straight from the volume in big pieces
/// and takes name, folder, size, date and owner of every file from it. Needs administrator rights.
/// </summary>
public sealed unsafe class MftScanner : IDisposable
{
    private readonly char _letter;
    private readonly SafeFileHandle _volume;
    private readonly int _recordSize;
    private readonly int _clusterSize;
    private readonly long _mftBytes;
    private readonly List<(long Vcn, long Lcn, long Clusters)> _extents = new();

    public MftScanner(char letter)
    {
        _letter = char.ToUpperInvariant(letter);
        _volume = Native.OpenVolume(_letter);
        Native.NTFS_VOLUME_DATA_BUFFER data;
        if (!Native.DeviceIoControl(_volume, Native.FSCTL_GET_NTFS_VOLUME_DATA, null, 0, &data, sizeof(Native.NTFS_VOLUME_DATA_BUFFER), out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Not an NTFS drive");
        _recordSize = data.BytesPerFileRecordSegment;
        _clusterSize = data.BytesPerCluster;
        _mftBytes = data.MftValidDataLength;

        // Record 0 is $MFT itself: its $DATA attribute says where the rest of the table lies on the disk.
        var rec = new byte[_recordSize];
        ReadAt(data.MftStartLcn * _clusterSize, rec);
        fixed (byte* p = rec)
        {
            if (!Fixup(p, _recordSize)) throw new InvalidDataException("$MFT record 0 is damaged");
            int offset = *(ushort*)(p + 0x14);
            var used = Math.Min(*(int*)(p + 0x18), _recordSize);
            while (offset + 16 <= used)
            {
                var a = p + offset;
                var type = *(uint*)a;
                var len = *(int*)(a + 4);
                if (type == 0xFFFFFFFF || len <= 0) break;
                if (type == 0x80 && a[8] != 0 && a[9] == 0) ReadRuns(a, _extents);
                offset += len;
            }
        }
        if (_extents.Count == 0) throw new InvalidDataException("$MFT has no data runs");
    }

    public static bool CanUse(char letter, out string reason)
    {
        reason = "";
        if (!Native.IsElevated()) { reason = "no-admin"; return false; }
        if (!string.Equals(Native.FileSystemOf($"{letter}:\\"), "NTFS", StringComparison.OrdinalIgnoreCase)) { reason = "not-ntfs"; return false; }
        return true;
    }

    public long RecordCount => _mftBytes / _recordSize;

    private void ReadAt(long offset, Span<byte> buffer)
    {
        var done = 0;
        while (done < buffer.Length)
        {
            var n = RandomAccess.Read(_volume, buffer[done..], offset + done);
            if (n <= 0) throw new IOException($"Read of the volume stopped at {offset + done}");
            done += n;
        }
    }

    private static bool Fixup(byte* rec, int size)
    {
        if (*(uint*)rec != 0x454C4946) return false; // "FILE"
        int usaOffset = *(ushort*)(rec + 4), usaCount = *(ushort*)(rec + 6);
        if (usaOffset + usaCount * 2 > size || usaCount == 0) return false;
        var usn = *(ushort*)(rec + usaOffset);
        for (var i = 1; i < usaCount; i++)
        {
            var end = i * 512 - 2;
            if (end + 2 > size) break;
            if (*(ushort*)(rec + end) != usn) return false;
            *(ushort*)(rec + end) = *(ushort*)(rec + usaOffset + i * 2);
        }
        return true;
    }

    private static void ReadRuns(byte* a, List<(long, long, long)> runs)
    {
        var p = a + *(ushort*)(a + 0x20);
        var end = a + *(int*)(a + 4);
        long vcn = *(long*)(a + 0x10), lcn = 0;
        while (p < end && *p != 0)
        {
            int lenSize = *p & 0x0F, offSize = *p >> 4;
            p++;
            long length = 0;
            for (var i = 0; i < lenSize; i++) length |= (long)p[i] << (8 * i);
            p += lenSize;
            if (offSize > 0)
            {
                long delta = 0;
                for (var i = 0; i < offSize; i++) delta |= (long)p[i] << (8 * i);
                if ((p[offSize - 1] & 0x80) != 0) delta |= -1L << (8 * offSize);
                lcn += delta;
                runs.Add((vcn, lcn, length));
            }
            p += offSize;
            vcn += length;
        }
    }

    // What one record says about one file (base and extension records write into the same slot).
    private struct Slot
    {
        public long Size, Alloc, Modified;
        public ulong ParentRef;
        public int SecurityId;
        public uint Attributes;
        public int NameAt;
        public ushort NameLength;
        public byte NameRank; // 0 = no name yet
        public bool InUse, IsDir, HasList;
    }

    /// <param name="progress">0..1</param>
    public FileIndex Scan(Action<double>? progress = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var total = RecordCount;
        var slots = new Slot[total];
        var names = new NamePool();
        var chunk = new byte[Math.Max(_recordSize, (4 << 20) / _recordSize * _recordSize)];
        long recordNo = 0;
        foreach (var (_, lcn, clusters) in _extents)
        {
            var bytes = clusters * _clusterSize;
            long pos = 0;
            while (pos < bytes && recordNo < total)
            {
                ct.ThrowIfCancellationRequested();
                var n = (int)Math.Min(chunk.Length, bytes - pos);
                n -= n % _recordSize;
                if (n <= 0) break;
                ReadAt(lcn * _clusterSize + pos, chunk.AsSpan(0, n));
                fixed (byte* c = chunk)
                {
                    for (var off = 0; off < n && recordNo < total; off += _recordSize, recordNo++)
                        ParseRecord(c + off, recordNo, slots, names);
                }
                pos += n;
                progress?.Invoke(0.9 * recordNo / total);
            }
        }

        var inUse = 0;
        for (long r = 0; r < total; r++) if (slots[r].InUse && slots[r].NameRank > 0) inUse++;
        var index = new FileIndex($"{_letter}:\\", inUse + 1, names) { Method = "MFT" };
        var map = new int[total];
        Array.Fill(map, -1);
        map[5] = 0; // the root folder
        for (long r = 0; r < total; r++)
        {
            if (r == 5 || !slots[r].InUse || slots[r].NameRank == 0) continue;
            ref var s = ref slots[r];
            var flags = FlagsOf(s);
            map[r] = index.Add(s.NameAt, s.NameLength, FileIndex.NoParent, s.IsDir ? 0 : s.Size, s.IsDir ? 0 : s.Alloc, s.Modified, s.SecurityId, flags, (ulong)r);
        }
        for (long r = 0; r < total; r++)
        {
            var i = map[r];
            if (i <= 0) continue;
            var parentRec = (long)(slots[r].ParentRef & 0xFFFFFFFFFFFF);
            index.SetParent(i, parentRec < total && map[parentRec] >= 0 ? map[parentRec] : 0);
        }
        index.Trim();
        index.Finish();
        index.ScannedUtc = DateTime.UtcNow;
        index.Duration = sw.Elapsed;
        progress?.Invoke(1);
        return index;
    }

    private void ParseRecord(byte* rec, long recordNo, Slot[] slots, NamePool names)
    {
        if (!Fixup(rec, _recordSize)) return;
        var flags = *(ushort*)(rec + 0x16);
        if ((flags & 1) == 0) return;
        var baseRef = *(ulong*)(rec + 0x20) & 0xFFFFFFFFFFFF;
        var target = baseRef != 0 ? (long)baseRef : recordNo;
        if (target >= slots.Length) return;
        string? none = null;
        ParseInto(rec, baseRef == 0, flags, ref slots[target], ref none, names);
        // $BadClus (record 8): its $Bad stream is as big as the whole drive, but takes no space.
        if (target == 8) { slots[8].Size = 0; slots[8].Alloc = 0; }
    }

    /// <summary>Takes what one record says into the slot of its file (a base record also marks the file as in use).</summary>
    private void ParseInto(byte* rec, bool isBase, ushort flags, ref Slot t, ref string? name, NamePool? names = null)
    {
        if (isBase)
        {
            t.InUse = true;
            t.IsDir = (flags & 2) != 0;
        }
        int offset = *(ushort*)(rec + 0x14);
        var used = Math.Min(*(int*)(rec + 0x18), _recordSize);
        while (offset + 16 <= used)
        {
            var a = rec + offset;
            var type = *(uint*)a;
            if (type == 0xFFFFFFFF) break;
            var len = *(int*)(a + 4);
            if (len <= 0 || offset + len > used) break;
            offset += len;
            var nonResident = a[8] != 0;
            switch (type)
            {
                case 0x10 when !nonResident: // $STANDARD_INFORMATION
                {
                    var v = a + *(ushort*)(a + 0x14);
                    var vlen = *(int*)(a + 0x10);
                    t.Modified = *(long*)(v + 0x08);
                    t.Attributes = *(uint*)(v + 0x20);
                    if (vlen >= 0x48) t.SecurityId = *(int*)(v + 0x34);
                    break;
                }
                case 0x20: // $ATTRIBUTE_LIST: some attributes are in other records
                    t.HasList = true;
                    break;
                case 0x30 when !nonResident: // $FILE_NAME
                {
                    var v = a + *(ushort*)(a + 0x14);
                    var ns = v[0x41];
                    byte rank = ns switch { 1 or 3 => 3, 0 => 2, _ => 1 };
                    if (rank > t.NameRank)
                    {
                        t.NameRank = rank;
                        t.ParentRef = *(ulong*)v;
                        if (names is null) name = new string((char*)(v + 0x42), 0, v[0x40]);
                        else (t.NameAt, t.NameLength) = names.Add(new ReadOnlySpan<char>((char*)(v + 0x42), v[0x40]));
                    }
                    break;
                }
                case 0x80: // $DATA (every stream counts, the unnamed one and alternate ones)
                    if (nonResident)
                    {
                        if (*(long*)(a + 0x10) == 0)
                        {
                            var dataSize = *(long*)(a + 0x30);
                            var alloc = *(long*)(a + 0x28);
                            var attrFlags = *(ushort*)(a + 0x0C);
                            // Sparse or compressed: the space really used is the "compressed size" (0x40).
                            // Sparse files ($BadClus, the change journal, virtual disks) count only what is really on the disk.
                            if ((attrFlags & 0x8001) != 0 && *(ushort*)(a + 0x20) >= 0x48)
                            {
                                alloc = *(long*)(a + 0x40);
                                if ((attrFlags & 0x8000) != 0) dataSize = Math.Min(dataSize, alloc);
                            }
                            t.Size += dataSize;
                            t.Alloc += alloc;
                        }
                    }
                    else t.Size += *(int*)(a + 0x10);
                    break;
            }
        }
    }

    /// <summary>Reads one MFT record again (for the changes from the USN journal). Null if it is not in use.
    /// HasList: part of the file's data is in other records (a very fragmented file) – its size may be incomplete.</summary>
    internal (string Name, ulong ParentRef, long Size, long Alloc, long Modified, int SecurityId, byte Flags, bool HasList)? ReadRecord(long recordNo)
    {
        // Through NTFS itself: a record that has just changed may not be on the disk yet (it is in the cache).
        var outSize = 12 + _recordSize;
        var outBuf = new byte[outSize];
        long input = recordNo;
        fixed (byte* o = outBuf)
        {
            if (Native.DeviceIoControl(_volume, Native.FSCTL_GET_NTFS_FILE_RECORD, &input, 8, o, outSize, out _, IntPtr.Zero))
            {
                // NTFS gives the nearest record in use at or below the asked one: another number means "not in use".
                if ((*(ulong*)o & 0xFFFFFFFFFFFF) != (ulong)recordNo) return null;
                var len = *(int*)(o + 8);
                var rec = o + 12;
                if (len < 0x30 || *(uint*)rec != 0x454C4946) return null;
                if (!Fixup(rec, Math.Min(len, _recordSize))) { /* already fixed up by NTFS */ }
                var fl = *(ushort*)(rec + 0x16);
                if ((fl & 1) == 0 || (*(ulong*)(rec + 0x20) & 0xFFFFFFFFFFFF) != 0) return null;
                var st = new Slot();
                string? nm = null;
                ParseInto(rec, true, fl, ref st, ref nm);
                if (!st.InUse || nm is null) return null;
                return (nm, st.ParentRef & 0xFFFFFFFFFFFF, st.IsDir ? 0 : st.Size, st.IsDir ? 0 : st.Alloc, st.Modified, st.SecurityId, FlagsOf(st), st.HasList);
            }
        }
        return ReadRecordFromDisk(recordNo);
    }

    private (string Name, ulong ParentRef, long Size, long Alloc, long Modified, int SecurityId, byte Flags, bool HasList)? ReadRecordFromDisk(long recordNo)
    {
        var offset = recordNo * _recordSize;
        long vcnBytes = 0;
        long diskOffset = -1;
        foreach (var (_, lcn, clusters) in _extents)
        {
            var len = clusters * _clusterSize;
            if (offset < vcnBytes + len) { diskOffset = lcn * _clusterSize + (offset - vcnBytes); break; }
            vcnBytes += len;
        }
        if (diskOffset < 0) return null;
        // The volume is read in whole clusters; take the clusters that hold the record.
        var start = diskOffset - diskOffset % _clusterSize;
        var size = (int)((diskOffset - start + _recordSize + _clusterSize - 1) / _clusterSize * _clusterSize);
        var buf = new byte[size];
        ReadAt(start, buf);
        var s = new Slot();
        string? name = null;
        fixed (byte* p = buf)
        {
            var rec = p + (diskOffset - start);
            if (!Fixup(rec, _recordSize)) return null;
            var flags = *(ushort*)(rec + 0x16);
            if ((flags & 1) == 0 || (*(ulong*)(rec + 0x20) & 0xFFFFFFFFFFFF) != 0) return null;
            ParseInto(rec, true, flags, ref s, ref name);
        }
        if (!s.InUse || name is null) return null;
        return (name, s.ParentRef & 0xFFFFFFFFFFFF, s.IsDir ? 0 : s.Size, s.IsDir ? 0 : s.Alloc, s.Modified, s.SecurityId, FlagsOf(s), s.HasList);
    }

    private static byte FlagsOf(in Slot s)
    {
        byte flags = 0;
        if (s.IsDir) flags |= FileIndex.FlagDir;
        if ((s.Attributes & 0x2) != 0) flags |= FileIndex.FlagHidden;
        if ((s.Attributes & 0x4) != 0) flags |= FileIndex.FlagSystem;
        if ((s.Attributes & 0x400) != 0) flags |= FileIndex.FlagReparse;
        return flags;
    }

    internal SafeFileHandle Volume => _volume;

    public void Dispose() => _volume.Dispose();
}

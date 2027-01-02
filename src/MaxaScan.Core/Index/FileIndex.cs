using System.Runtime.InteropServices;
using MaxaScan.Core.Analysis;

namespace MaxaScan.Core.Index;

/// <summary>
/// Everything one scan of a drive found, in flat arrays (millions of entries without millions of objects).
/// Entry 0 is the root of the drive. Folder sizes are the sums of everything under them (after <see cref="Finish"/>).
/// </summary>
public sealed class FileIndex
{
    public const int NoParent = -1;

    public string Root { get; }
    public string Method { get; set; } = "";
    public DateTime ScannedUtc { get; set; } = DateTime.UtcNow;
    public TimeSpan Duration { get; set; }

    private NamePool _names;
    private int[] _nameAt;
    private ushort[] _nameLength;
    private byte[] _category;    // the type of a file, from its extension
    private int[] _parent;
    private long[] _size;
    private long[] _alloc;
    private long[] _modified;    // FILETIME (UTC)
    private int[] _securityId;
    private byte[] _flags;
    private uint[] _frn;         // MFT record number (fast scan), 0 otherwise
    private int[] _firstChild = [];
    private int[] _nextSibling = [];
    private int[] _fileCount = [];
    private int[]? _byFrn;        // entry by MFT record number, 0: none

    public const byte FlagDir = 1, FlagDeleted = 2, FlagHidden = 4, FlagSystem = 8, FlagReparse = 16;

    public FileIndex(string root) : this(root, 1024, new NamePool()) { }

    internal FileIndex(string root, int capacity, NamePool names)
    {
        capacity = Math.Max(capacity, 16);
        _names = names;
        _nameAt = new int[capacity];
        _nameLength = new ushort[capacity];
        _category = new byte[capacity];
        _parent = new int[capacity];
        _size = new long[capacity];
        _alloc = new long[capacity];
        _modified = new long[capacity];
        _securityId = new int[capacity];
        _flags = new byte[capacity];
        _frn = new uint[capacity];
        Root = root.EndsWith('\\') ? root : root + "\\";
        Add(Root.TrimEnd('\\'), NoParent, 0, 0, 0, 0, FlagDir, 0);
    }

    public int Count { get; private set; }

    public int Add(string name, int parent, long size, long alloc, long modified, int securityId, byte flags, ulong frn)
    {
        var (at, length) = _names.Add(name);
        return Add(at, length, parent, size, alloc, modified, securityId, flags, frn);
    }

    /// <summary>The name is in the pool of the index already (fast scan).</summary>
    internal int Add(int nameAt, ushort nameLength, int parent, long size, long alloc, long modified, int securityId, byte flags, ulong frn)
    {
        if (Count == _parent.Length) Resize(Count + Math.Max(1024, Count / 2));
        var i = Count++;
        _nameAt[i] = nameAt;
        _nameLength[i] = nameLength;
        SetCategory(i);
        _parent[i] = parent;
        _size[i] = size;
        _alloc[i] = alloc;
        _modified[i] = modified;
        _securityId[i] = securityId;
        _flags[i] = flags;
        _frn[i] = (uint)frn;
        return i;
    }

    private void SetCategory(int i)
    {
        Span<char> buffer = stackalloc char[_nameLength[i] <= 512 ? 512 : 0];
        _category[i] = (byte)(buffer.Length > 0 || _nameLength[i] >= 0x8000 ? Categories.Of(_names.Read(_nameAt[i], _nameLength[i], buffer), false) : Categories.Of(Name(i), false));
    }

    /// <summary>After a scan: gives back the room that was kept for more entries.</summary>
    public void Trim() { if (_parent.Length > Count) Resize(Count); }

    private void Resize(int n)
    {
        Array.Resize(ref _nameAt, n);
        Array.Resize(ref _nameLength, n);
        Array.Resize(ref _category, n);
        Array.Resize(ref _parent, n);
        Array.Resize(ref _size, n);
        Array.Resize(ref _alloc, n);
        Array.Resize(ref _modified, n);
        Array.Resize(ref _securityId, n);
        Array.Resize(ref _flags, n);
        Array.Resize(ref _frn, n);
    }

    public string Name(int i) => _names.Get(_nameAt[i], _nameLength[i]);
    /// <summary>The type of an entry (see <see cref="Categories"/>).</summary>
    public int Category(int i) => IsDir(i) ? Categories.Folder : _category[i];
    public int Parent(int i) => _parent[i];
    public long Size(int i) => _size[i];
    public long Alloc(int i) => _alloc[i];
    public long ModifiedFileTime(int i) => _modified[i];
    public DateTime ModifiedUtc(int i) => _modified[i] > 0 ? DateTime.FromFileTimeUtc(_modified[i]) : DateTime.MinValue;
    public int SecurityId(int i) => _securityId[i];
    public bool IsDir(int i) => (_flags[i] & FlagDir) != 0;
    public bool IsDeleted(int i) => (_flags[i] & FlagDeleted) != 0;
    public byte Flags(int i) => _flags[i];
    public ulong Frn(int i) => _frn[i];
    public int FirstChild(int i) => _firstChild[i];
    public int NextSibling(int i) => _nextSibling[i];
    /// <summary>Files under a folder (itself 1 for a file).</summary>
    public int FileCount(int i) => _fileCount[i];

    internal void SetParent(int i, int parent) => _parent[i] = parent;
    internal void SetName(int i, string name)
    {
        if (Name(i) == name) return;
        (_nameAt[i], _nameLength[i]) = _names.Add(name);
        SetCategory(i);
    }
    internal void SetFile(int i, long size, long alloc, long modified, int securityId, byte flags)
    {
        _size[i] = size;
        _alloc[i] = alloc;
        _modified[i] = modified;
        _securityId[i] = securityId;
        _flags[i] = flags;
    }
    internal void MarkDeleted(int i) { _flags[i] |= FlagDeleted; _size[i] = 0; _alloc[i] = 0; }

    public int ByFrn(ulong frn)
    {
        if (_byFrn is null)
        {
            uint max = 0;
            for (var i = 1; i < Count; i++) max = Math.Max(max, _frn[i]);
            _byFrn = new int[max + 1];
            for (var i = 1; i < Count; i++) if (_frn[i] != 0) _byFrn[_frn[i]] = i;
        }
        return frn < (ulong)_byFrn.Length && _byFrn[frn] is > 0 and var v ? v : -1;
    }

    internal void RegisterFrn(ulong frn, int i)
    {
        if (_byFrn is null) return;
        if (frn >= (ulong)_byFrn.Length) Array.Resize(ref _byFrn, (int)frn + Math.Max(1024, (int)frn / 8));
        _byFrn[frn] = i;
    }

    /// <summary>Links children to parents and adds up folder sizes. Call after the scan and after every update.</summary>
    public void Finish()
    {
        var n = Count;
        _firstChild = new int[n];
        _nextSibling = new int[n];
        _fileCount = new int[n];
        Array.Fill(_firstChild, -1);
        Array.Fill(_nextSibling, -1);
        // Folder sizes start from their own entries (a folder's own size is 0 on NTFS; small index data is ignored).
        for (var i = 1; i < n; i++)
        {
            if (IsDir(i)) { _size[i] = 0; _alloc[i] = 0; }
        }
        _size[0] = 0; _alloc[0] = 0;
        for (var i = n - 1; i >= 1; i--)
        {
            if (IsDeleted(i)) continue;
            var p = _parent[i];
            if (p < 0 || p >= n || p == i || IsDeleted(p)) { p = 0; _parent[i] = 0; }
            _nextSibling[i] = _firstChild[p];
            _firstChild[p] = i;
        }
        // Sizes: visit in an order where children come before parents (iterative post-order from the root).
        var order = new int[n];
        var stack = new Stack<int>();
        var count = 0;
        stack.Push(0);
        var seen = new bool[n];
        while (stack.Count > 0)
        {
            var i = stack.Pop();
            if (seen[i]) continue;
            seen[i] = true;
            order[count++] = i;
            for (var c = _firstChild[i]; c >= 0; c = _nextSibling[c]) stack.Push(c);
        }
        for (var k = count - 1; k >= 0; k--)
        {
            var i = order[k];
            if (!IsDir(i)) _fileCount[i] = 1;
            if (i == 0) continue;
            var p = _parent[i];
            _size[p] += _size[i];
            _alloc[p] += _alloc[i];
            _fileCount[p] += _fileCount[i];
        }
    }

    public IEnumerable<int> Children(int i)
    {
        for (var c = _firstChild[i]; c >= 0; c = _nextSibling[c]) yield return c;
    }

    public string FullPath(int i)
    {
        if (i == 0) return Root;
        var parts = new List<string>();
        for (var k = i; k > 0; k = _parent[k]) parts.Add(Name(k));
        parts.Reverse();
        return Root + string.Join('\\', parts);
    }

    /// <summary>The entry for a full path or a path relative to the root; -1 if not found.</summary>
    public int Find(string path)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        var rel = path.StartsWith(Root, StringComparison.OrdinalIgnoreCase) ? path[Root.Length..] : path.TrimStart('\\');
        if (string.Equals(path.TrimEnd('\\'), Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return 0;
        var i = 0;
        foreach (var part in rel.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            var found = -1;
            for (var c = _firstChild[i]; c >= 0; c = _nextSibling[c])
                if ((_nameLength[c] & NamePool.MaxLength) == part.Length && string.Equals(Name(c), part, StringComparison.OrdinalIgnoreCase)) { found = c; break; }
            if (found < 0) return -1;
            i = found;
        }
        return i;
    }

    // ---- on the disk while nobody looks at it ----

    private const int FileMark = 0x3149534D;

    public void Save(Stream to)
    {
        // Only the names that are still in use.
        var names = new NamePool();
        var at = new int[Count];
        for (var i = 0; i < Count; i++) at[i] = _names.CopyTo(names, _nameAt[i], _nameLength[i]);
        using (var w = new BinaryWriter(to, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(FileMark);
            w.Write(Root);
            w.Write(Method);
            w.Write(ScannedUtc.Ticks);
            w.Write(Duration.Ticks);
            w.Write(Count);
        }
        void Put<T>(T[] a) where T : struct => to.Write(MemoryMarshal.AsBytes(a.AsSpan(0, Count)));
        Put(at); Put(_nameLength); Put(_category); Put(_parent); Put(_size); Put(_alloc); Put(_modified); Put(_securityId); Put(_flags); Put(_frn);
        Put(_firstChild); Put(_nextSibling); Put(_fileCount);
        names.Save(to);
    }

    public static FileIndex Load(Stream from)
    {
        FileIndex ix;
        int count;
        using (var r = new BinaryReader(from, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            if (r.ReadInt32() != FileMark) throw new InvalidDataException("Not a list of files");
            var root = r.ReadString();
            var method = r.ReadString();
            var scanned = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
            var duration = new TimeSpan(r.ReadInt64());
            count = r.ReadInt32();
            ix = new FileIndex(root, count, new NamePool()) { Method = method, ScannedUtc = scanned, Duration = duration };
        }
        T[] Get<T>() where T : struct
        {
            var a = new T[count];
            from.ReadExactly(MemoryMarshal.AsBytes(a.AsSpan()));
            return a;
        }
        ix._nameAt = Get<int>(); ix._nameLength = Get<ushort>(); ix._category = Get<byte>(); ix._parent = Get<int>(); ix._size = Get<long>(); ix._alloc = Get<long>();
        ix._modified = Get<long>(); ix._securityId = Get<int>(); ix._flags = Get<byte>(); ix._frn = Get<uint>();
        ix._firstChild = Get<int>(); ix._nextSibling = Get<int>(); ix._fileCount = Get<int>();
        ix._names = NamePool.Load(from);
        ix.Count = count;
        return ix;
    }

    public long TotalSize => _size[0];
    public long TotalAlloc => _alloc[0];
}

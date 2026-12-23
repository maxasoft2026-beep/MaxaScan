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

    private string[] _names = new string[1024];
    private int[] _parent = new int[1024];
    private long[] _size = new long[1024];
    private long[] _alloc = new long[1024];
    private long[] _modified = new long[1024];   // FILETIME (UTC)
    private int[] _securityId = new int[1024];
    private byte[] _flags = new byte[1024];
    private ulong[] _frn = new ulong[1024];      // MFT record number (fast scan), 0 otherwise
    private int[] _firstChild = [];
    private int[] _nextSibling = [];
    private int[] _fileCount = [];
    private Dictionary<ulong, int>? _byFrn;

    public const byte FlagDir = 1, FlagDeleted = 2, FlagHidden = 4, FlagSystem = 8, FlagReparse = 16;

    public FileIndex(string root)
    {
        Root = root.EndsWith('\\') ? root : root + "\\";
        Add(Root.TrimEnd('\\'), NoParent, 0, 0, 0, 0, FlagDir, 0);
    }

    public int Count { get; private set; }

    public int Add(string name, int parent, long size, long alloc, long modified, int securityId, byte flags, ulong frn)
    {
        if (Count == _names.Length) Grow();
        var i = Count++;
        _names[i] = name;
        _parent[i] = parent;
        _size[i] = size;
        _alloc[i] = alloc;
        _modified[i] = modified;
        _securityId[i] = securityId;
        _flags[i] = flags;
        _frn[i] = frn;
        return i;
    }

    private void Grow()
    {
        var n = _names.Length * 2;
        Array.Resize(ref _names, n);
        Array.Resize(ref _parent, n);
        Array.Resize(ref _size, n);
        Array.Resize(ref _alloc, n);
        Array.Resize(ref _modified, n);
        Array.Resize(ref _securityId, n);
        Array.Resize(ref _flags, n);
        Array.Resize(ref _frn, n);
    }

    public string Name(int i) => _names[i];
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
    internal void SetName(int i, string name) => _names[i] = name;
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
            _byFrn = new Dictionary<ulong, int>(Count);
            for (var i = 1; i < Count; i++) if (_frn[i] != 0) _byFrn[_frn[i]] = i;
        }
        return _byFrn.TryGetValue(frn, out var v) ? v : -1;
    }

    internal void RegisterFrn(ulong frn, int i) { if (_byFrn is not null) _byFrn[frn] = i; }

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
        for (var k = i; k > 0; k = _parent[k]) parts.Add(_names[k]);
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
                if (string.Equals(_names[c], part, StringComparison.OrdinalIgnoreCase)) { found = c; break; }
            if (found < 0) return -1;
            i = found;
        }
        return i;
    }

    public long TotalSize => _size[0];
    public long TotalAlloc => _alloc[0];
}

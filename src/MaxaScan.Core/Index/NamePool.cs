using System.Runtime.InteropServices;
using System.Text;

namespace MaxaScan.Core.Index;

/// <summary>
/// The names of all entries in pages of bytes instead of millions of strings: one byte a character where all of them
/// fit (Latin-1), two otherwise, so nothing of a name is lost. The place and the length are kept by the index.
/// </summary>
public sealed class NamePool
{
    private const int PageBits = 20, PageSize = 1 << PageBits;
    private const ushort Wide = 0x8000;
    public const int MaxLength = 0x7FFF;

    private readonly List<byte[]> _pages = new();
    private int _used = PageSize;

    public (int At, ushort Length) Add(ReadOnlySpan<char> name)
    {
        if (name.Length > MaxLength) name = name[..MaxLength];
        var wide = false;
        foreach (var c in name) if (c > 0xFF) { wide = true; break; }
        var bytes = wide ? name.Length * 2 : name.Length;
        if (_used + bytes > PageSize)
        {
            _pages.Add(new byte[PageSize]);
            _used = 0;
        }
        var target = _pages[^1].AsSpan(_used, bytes);
        if (wide) MemoryMarshal.AsBytes(name).CopyTo(target);
        else Encoding.Latin1.GetBytes(name, target);
        var at = (_pages.Count - 1 << PageBits) | _used;
        _used += bytes;
        return (at, (ushort)(name.Length | (wide ? Wide : 0)));
    }

    private ReadOnlySpan<byte> Bytes(int at, ushort length)
    {
        var n = length & MaxLength;
        return n == 0 ? default : _pages[at >> PageBits].AsSpan(at & (PageSize - 1), (length & Wide) != 0 ? n * 2 : n);
    }

    public string Get(int at, ushort length)
    {
        var b = Bytes(at, length);
        return b.Length == 0 ? "" : (length & Wide) != 0 ? new string(MemoryMarshal.Cast<byte, char>(b)) : Encoding.Latin1.GetString(b);
    }

    /// <summary>The name in the given buffer, without making a string.</summary>
    public ReadOnlySpan<char> Read(int at, ushort length, Span<char> buffer)
    {
        var b = Bytes(at, length);
        if ((length & Wide) != 0) return MemoryMarshal.Cast<byte, char>(b);
        return buffer[..Encoding.Latin1.GetChars(b, buffer)];
    }

    /// <summary>The same name in another pool (used to leave out the names that are no longer needed).</summary>
    public int CopyTo(NamePool other, int at, ushort length)
    {
        var b = Bytes(at, length);
        if (other._used + b.Length > PageSize)
        {
            other._pages.Add(new byte[PageSize]);
            other._used = 0;
        }
        b.CopyTo(other._pages[^1].AsSpan(other._used));
        var to = (other._pages.Count - 1 << PageBits) | other._used;
        other._used += b.Length;
        return to;
    }

    public void Save(Stream to)
    {
        to.Write(BitConverter.GetBytes(_pages.Count));
        to.Write(BitConverter.GetBytes(_used));
        for (var i = 0; i < _pages.Count; i++) to.Write(_pages[i], 0, i == _pages.Count - 1 ? _used : PageSize);
    }

    public static NamePool Load(Stream from)
    {
        var head = new byte[8];
        from.ReadExactly(head);
        var pool = new NamePool();
        var pages = BitConverter.ToInt32(head, 0);
        pool._used = BitConverter.ToInt32(head, 4);
        for (var i = 0; i < pages; i++)
        {
            var page = new byte[PageSize];
            from.ReadExactly(page, 0, i == pages - 1 ? pool._used : PageSize);
            pool._pages.Add(page);
        }
        return pool;
    }
}

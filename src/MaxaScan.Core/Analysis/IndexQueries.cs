using System.Security.Principal;
using MaxaScan.Core.Index;
using MaxaScan.Core.Model;
using MaxaScan.Core.Scanning;

namespace MaxaScan.Core.Analysis;

/// <summary>Answers about one scanned drive: tiles, search, owners, types.</summary>
public static class IndexQueries
{
    /// <summary>
    /// The folder at <paramref name="path"/> with its children down to <paramref name="depth"/> levels.
    /// Entries smaller than <paramref name="minFraction"/> of the folder are joined into one „other“ tile per level.
    /// </summary>
    public static NodeDto? View(FileIndex index, string path, int depth, double minFraction, int maxChildren = 300)
    {
        var i = index.Find(path);
        if (i < 0) return null;
        var root = index.Size(i);
        return Build(index, i, depth, Math.Max(1, (long)(root * minFraction)), maxChildren);
    }

    private static NodeDto Build(FileIndex index, int i, int depth, long minSize, int maxChildren)
    {
        var dir = index.IsDir(i);
        var node = new NodeDto
        {
            Name = i == 0 ? index.Root : index.Name(i),
            Path = index.FullPath(i),
            Size = index.Size(i),
            IsDir = dir,
            Files = index.FileCount(i),
            Modified = index.ModifiedUtc(i),
            Category = dir ? Dominant(index, i) : Categories.Of(index.Name(i), false),
        };
        if (!dir || depth <= 0) return node;
        var kids = index.Children(i).Where(c => !index.IsDeleted(c)).OrderByDescending(index.Size).ToList();
        node.Children = new List<NodeDto>();
        long otherSize = 0;
        var otherFiles = 0;
        var otherCount = 0;
        foreach (var c in kids)
        {
            if (index.Size(c) >= minSize && node.Children.Count < maxChildren)
                node.Children.Add(Build(index, c, depth - 1, minSize, maxChildren));
            else
            {
                otherSize += index.Size(c);
                otherFiles += index.FileCount(c);
                otherCount++;
            }
        }
        if (otherSize > 0)
            node.Children.Add(new NodeDto
            {
                Name = $"({otherCount})", Path = node.Path, Size = otherSize, Files = otherFiles, IsOther = true, Category = Categories.Other,
            });
        return node;
    }

    /// <summary>The file type that takes most of a folder (its tile gets that colour). Looks at up to 300 000 files.</summary>
    public static int Dominant(FileIndex index, int dir)
    {
        var size = new long[Categories.Folder + 1];
        var stack = new Stack<int>();
        stack.Push(dir);
        var visited = 0;
        while (stack.Count > 0 && visited < 300_000)
        {
            var i = stack.Pop();
            visited++;
            if (index.IsDir(i))
            {
                for (var c = index.FirstChild(i); c >= 0; c = index.NextSibling(c)) stack.Push(c);
                continue;
            }
            size[Categories.Of(index.Name(i), false)] += index.Size(i);
        }
        var best = Categories.Other;
        for (var c = 0; c < Categories.Count; c++) if (size[c] > size[best]) best = c;
        return best;
    }

    public static List<SearchHit> Search(FileIndex index, SearchFilter f, OwnerResolver? owners, CancellationToken ct = default)
    {
        var exts = f.Extensions?.Select(e => "." + e.TrimStart('.').ToLowerInvariant()).ToHashSet();
        var text = string.IsNullOrWhiteSpace(f.Text) ? null : f.Text.Trim();
        // "*.pdf" or "отчет*" in the name box: a simple wildcard.
        System.Text.RegularExpressions.Regex? wildcard = null;
        if (text is not null && (text.Contains('*') || text.Contains('?')))
        {
            wildcard = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(text).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }
        var after = f.ModifiedAfter?.ToUniversalTime().ToFileTimeUtc() ?? long.MinValue;
        var before = f.ModifiedBefore?.ToUniversalTime().ToFileTimeUtc() ?? long.MaxValue;
        HashSet<int>? ownerIds = null;
        if (!string.IsNullOrWhiteSpace(f.Owner) && owners is not null)
            ownerIds = owners.IdsMatching(index, f.Owner!);

        var hits = new List<int>();
        for (var i = 1; i < index.Count; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            if (index.IsDeleted(i)) continue;
            var isDir = index.IsDir(i);
            if (f.Folders == true && !isDir) continue;
            if (f.Folders == false && isDir) continue;
            var size = index.Size(i);
            if (f.MinSize is { } min && size < min) continue;
            if (f.MaxSize is { } max && size > max) continue;
            var m = index.ModifiedFileTime(i);
            if (m < after || m > before) continue;
            var name = index.Name(i);
            if (exts is not null && (isDir || !exts.Contains(System.IO.Path.GetExtension(name).ToLowerInvariant()))) continue;
            if (f.Category is { } cat && Categories.Of(name, isDir) != cat) continue;
            if (wildcard is not null) { if (!wildcard.IsMatch(name)) continue; }
            else if (text is not null && name.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (ownerIds is not null && !ownerIds.Contains(index.SecurityId(i))) continue;
            if (f.PathContains is { Length: > 0 } pc && index.FullPath(i).IndexOf(pc, StringComparison.OrdinalIgnoreCase) < 0) continue;
            hits.Add(i);
        }
        IEnumerable<int> sorted = f.Sort switch
        {
            "date" => hits.OrderByDescending(index.ModifiedFileTime),
            "name" => hits.OrderBy(index.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => hits.OrderByDescending(index.Size),
        };
        return sorted.Take(Math.Clamp(f.Limit, 1, 5000)).Select(i => new SearchHit
        {
            Path = index.FullPath(i),
            Size = index.Size(i),
            Modified = index.ModifiedUtc(i),
            IsDir = index.IsDir(i),
            Owner = owners?.NameOf(index, index.SecurityId(i)),
            Category = Categories.Of(index.Name(i), index.IsDir(i)),
        }).ToList();
    }

    public static List<TypeUsage> Types(FileIndex index, int under = 0)
    {
        var size = new long[Categories.Folder + 1];
        var files = new long[Categories.Folder + 1];
        var stack = new Stack<int>();
        stack.Push(under);
        while (stack.Count > 0)
        {
            var i = stack.Pop();
            if (index.IsDir(i))
            {
                for (var c = index.FirstChild(i); c >= 0; c = index.NextSibling(c)) stack.Push(c);
                continue;
            }
            if (index.IsDeleted(i)) continue;
            var cat = Categories.Of(index.Name(i), false);
            size[cat] += index.Size(i);
            files[cat]++;
        }
        return Enumerable.Range(0, Categories.Count).Where(c => size[c] > 0)
            .Select(c => new TypeUsage { Category = c, Size = size[c], Files = files[c] })
            .OrderByDescending(t => t.Size).ToList();
    }

    public static List<OwnerUsage> Owners(FileIndex index, OwnerResolver owners)
    {
        var bySid = new Dictionary<int, OwnerUsage>();
        for (var i = 1; i < index.Count; i++)
        {
            if (index.IsDir(i) || index.IsDeleted(i)) continue;
            var sid = index.SecurityId(i);
            if (!bySid.TryGetValue(sid, out var u)) bySid[sid] = u = new OwnerUsage();
            u.Size += index.Size(i);
            u.Files++;
            var cat = Categories.Of(index.Name(i), false);
            u.ByCategory[cat] = u.ByCategory.GetValueOrDefault(cat) + index.Size(i);
        }
        // Several security descriptors can have the same owner: join them by name.
        var byName = new Dictionary<string, OwnerUsage>(StringComparer.OrdinalIgnoreCase);
        foreach (var (sid, u) in bySid)
        {
            var name = owners.NameOf(index, sid) ?? "?";
            if (!byName.TryGetValue(name, out var t)) byName[name] = t = new OwnerUsage { Owner = name };
            t.Size += u.Size;
            t.Files += u.Files;
            foreach (var (c, s) in u.ByCategory) t.ByCategory[c] = t.ByCategory.GetValueOrDefault(c) + s;
        }
        return byName.Values.OrderByDescending(u => u.Size).ToList();
    }

    /// <summary>Folder sizes of the first levels, kept once a day to show what grew.</summary>
    public static Dictionary<string, long> Snapshot(FileIndex index, int depth = 3, long minSize = 50L << 20)
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<(int I, int D)>();
        stack.Push((0, 0));
        while (stack.Count > 0)
        {
            var (i, d) = stack.Pop();
            if (!index.IsDir(i) || index.IsDeleted(i)) continue;
            if (i != 0 && index.Size(i) < minSize) continue;
            result[index.FullPath(i)] = index.Size(i);
            if (d >= depth) continue;
            for (var c = index.FirstChild(i); c >= 0; c = index.NextSibling(c)) stack.Push((c, d + 1));
        }
        return result;
    }
}

/// <summary>
/// Turns the owner numbers of a fast scan (NTFS security id) into names such as „FIRMA\maria“:
/// for each number one of its files is asked for its owner. Kept per drive.
/// </summary>
public sealed unsafe class OwnerResolver
{
    private readonly Dictionary<int, string?> _names = new();
    private readonly object _lock = new();

    public string? NameOf(FileIndex index, int securityId)
    {
        lock (_lock)
        {
            if (_names.TryGetValue(securityId, out var n)) return n;
        }
        string? name = null;
        if (securityId != 0 || index.Method == "MFT")
        {
            // Any file with this security id has the same owner.
            for (var i = 1; i < index.Count && name is null; i++)
            {
                if (index.SecurityId(i) != securityId || index.IsDeleted(i)) continue;
                name = OwnerOfPath(index.FullPath(i));
                if (name is null && i > 200000) break;
            }
        }
        lock (_lock) _names[securityId] = name;
        return name;
    }

    public HashSet<int> IdsMatching(FileIndex index, string owner)
    {
        var ids = new HashSet<int>();
        var all = new HashSet<int>();
        for (var i = 1; i < index.Count; i++) all.Add(index.SecurityId(i));
        foreach (var id in all)
        {
            var n = NameOf(index, id);
            if (n is not null && n.Contains(owner, StringComparison.OrdinalIgnoreCase)) ids.Add(id);
        }
        return ids;
    }

    public static string? OwnerOfPath(string path)
    {
        const uint OWNER_SECURITY_INFORMATION = 1;
        Native.GetFileSecurityW(path, OWNER_SECURITY_INFORMATION, null, 0, out var needed);
        if (needed <= 0) return null;
        var buf = new byte[needed];
        fixed (byte* sd = buf)
        {
            if (!Native.GetFileSecurityW(path, OWNER_SECURITY_INFORMATION, sd, needed, out _)) return null;
            if (!Native.GetSecurityDescriptorOwner(sd, out var owner, out _) || owner == IntPtr.Zero) return null;
            var sid = new SecurityIdentifier(owner);
            try { return ((NTAccount)sid.Translate(typeof(NTAccount))).Value; }
            catch (IdentityNotMappedException) { return sid.Value; }
        }
    }
}

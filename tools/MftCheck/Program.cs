// Compares the fast scan ($MFT) with the ordinary scan of a drive. Run as administrator.
using System.Diagnostics;
using MaxaScan.Core.Index;
using MaxaScan.Core.Scanning;

if (args.Length > 0 && args[0] == "--servers")
{
    var l = MaxaScan.Core.Remote.ClientStore.Load();
    Console.WriteLine($"{MaxaScan.Core.Remote.ClientStore.ServersFile}: {l.Servers.Count}");
    foreach (var ks in l.Servers)
    {
        var info = await new MaxaScan.Core.Remote.RemoteSource(ks, MaxaScan.Core.Remote.ClientStore.Certificate).InfoAsync();
        Console.WriteLine($"  {ks.Name} {ks.Host}: server={info.IsServer} {info.Version} volumes={string.Join(",", info.Volumes.Select(v => v.Id + ":" + v.State))}");
        if (args.Length > 1)
        {
            var rs = new MaxaScan.Core.Remote.RemoteSource(ks, MaxaScan.Core.Remote.ClientStore.Certificate);
            var swS = Stopwatch.StartNew();
            var hits = await rs.SearchAsync(new MaxaScan.Core.Model.SearchFilter { Volume = "C:", PathContains = args[1] });
            Console.WriteLine($"  search PathContains={args[1]}: {hits.Count} hits in {swS.Elapsed.TotalSeconds:F1} s");
            foreach (var h in hits.Take(5)) Console.WriteLine($"    {h.Path}  {h.Size:N0}");
        }
    }
    return 0;
}
if (args.Length > 0 && args[0] == "--cloud")
{
    var places = MaxaScan.Core.Cleanup.CloudFolders.GoogleDrivePlaces(args[1], out var here);
    Console.WriteLine($"Google Drive on {args[1]}: {here}");
    foreach (var pl in places) Console.WriteLine($"  {pl.Kind}: {pl.Title} -> {pl.Path}");
    return 0;
}

var drive = (args.Length > 0 ? args[0] : "C:").TrimEnd('\\', ':');
var letter = drive[0];
if (!MftScanner.CanUse(letter, out var why)) { Console.WriteLine("Fast scan not possible: " + why); return 1; }
var sw = Stopwatch.StartNew();
using var mft = new MftScanner(letter);
using var usn = new UsnUpdater(mft);
var a = mft.Scan();
Console.WriteLine($"MFT:  {a.FileCount(0):N0} files, {a.TotalSize:N0} bytes ({a.TotalAlloc:N0} on disk), {sw.Elapsed.TotalSeconds:F1} s");
sw.Restart();
var b = WalkScanner.Scan(letter + ":\\");
var used = new DriveInfo(letter + ":\\").TotalSize - new DriveInfo(letter + ":\\").TotalFreeSpace;
Console.WriteLine($"Used space by Windows: {used:N0} bytes; MFT on disk / used = {(double)a.TotalAlloc / used:F2} (the program accepts 0.5–1.5)");
Console.WriteLine($"Walk: {b.FileCount(0):N0} files, {b.TotalSize:N0} bytes, {sw.Elapsed.TotalSeconds:F1} s");
Console.WriteLine();
Console.WriteLine("Top folders (MFT / walk):");
foreach (var c in a.Children(0).OrderByDescending(a.Size).Take(12))
{
    var path = a.FullPath(c);
    var j = b.Find(path);
    var w = j >= 0 ? b.Size(j) : -1;
    var diff = w > 0 ? Math.Abs(a.Size(c) - w) * 100.0 / w : 100;
    Console.WriteLine($"  {path,-45} {a.Size(c) / 1048576.0,12:N0} MB {w / 1048576.0,12:N0} MB {(diff > 5 ? "  <-- differs" : "")}");
}
// Where the differences come from: follow the child with the largest difference, a few levels down.
Console.WriteLine();
Console.WriteLine("Differences, followed downwards (MFT / walk):");
foreach (var c in a.Children(0).OrderByDescending(a.Size).Take(12))
{
    var j0 = b.Find(a.FullPath(c));
    if (j0 < 0 || Math.Abs(a.Size(c) - b.Size(j0)) < (512L << 20)) continue;
    var cur = c;
    for (var depth = 0; depth < 6; depth++)
    {
        var path = a.FullPath(cur);
        var jw = b.Find(path);
        Console.WriteLine($"  {new string(' ', depth * 2)}{path}  {a.Size(cur) / 1048576.0:N0} / {(jw >= 0 ? b.Size(jw) / 1048576.0 : -1):N0} MB");
        if (!a.IsDir(cur)) break;
        int best = -1; long bestDiff = 0;
        foreach (var kk in a.Children(cur))
        {
            var jk = b.Find(a.FullPath(kk));
            var d = Math.Abs(a.Size(kk) - (jk >= 0 ? b.Size(jk) : 0));
            if (d > bestDiff) { bestDiff = d; best = kk; }
        }
        // Folders the walk has but the MFT index does not (or puts elsewhere).
        if (jw >= 0)
            foreach (var kw in b.Children(jw))
                if (a.Find(b.FullPath(kw)) < 0 && b.Size(kw) > (256L << 20))
                    Console.WriteLine($"  {new string(' ', depth * 2 + 2)}only in walk: {b.FullPath(kw)} {b.Size(kw) / 1048576.0:N0} MB");
        if (best < 0 || bestDiff < (128L << 20)) break;
        cur = best;
    }
}

// Change journal: a new file must appear after Apply.
var probe = Path.Combine(letter + ":\\", "Windows", "Temp", "maxascan-usn-probe.bin");
File.WriteAllBytes(probe, new byte[5_000_000]);
var changed = usn.Collect() ? usn.ApplyTo(a) : -1;
var k = a.Find(probe);
Console.WriteLine();
Console.WriteLine($"Change journal: {changed} changes read, probe file {(k >= 0 && a.Size(k) == 5_000_000 ? "found with the right size – OK" : "NOT found")}");
File.Delete(probe);
return 0;

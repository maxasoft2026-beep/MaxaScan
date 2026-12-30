using System.Net;
using MaxaScan.Core;
using MaxaScan.Core.Analysis;
using MaxaScan.Core.Cleanup;
using MaxaScan.Core.Index;
using MaxaScan.Core.Model;
using MaxaScan.Core.Monitoring;
using MaxaScan.Core.Remote;
using MaxaScan.Core.Scanning;
using MaxaScan.Core.Update;

namespace MaxaScan.Core.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MaxaScanTest-" + Guid.NewGuid().ToString("N")[..8]);
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string rel, int bytes)
    {
        var p = System.IO.Path.Combine(Path, rel);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllBytes(p, new byte[bytes]);
        return p;
    }
    public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
}

public class IndexTests
{
    [Fact]
    public void Finish_sums_folder_sizes_and_counts()
    {
        var ix = new FileIndex(@"X:\");
        var a = ix.Add("a", 0, 0, 0, 0, 0, FileIndex.FlagDir, 0);
        var b = ix.Add("b", a, 0, 0, 0, 0, FileIndex.FlagDir, 0);
        ix.Add("1.pdf", a, 100, 4096, 0, 0, 0, 0);
        ix.Add("2.mp4", b, 1000, 4096, 0, 0, 0, 0);
        ix.Add("3.zip", 0, 10, 4096, 0, 0, 0, 0);
        ix.Finish();
        Assert.Equal(1110, ix.TotalSize);
        Assert.Equal(1100, ix.Size(a));
        Assert.Equal(1000, ix.Size(b));
        Assert.Equal(3, ix.FileCount(0));
        Assert.Equal(@"X:\a\b", ix.FullPath(b));
        Assert.Equal(b, ix.Find(@"X:\a\b"));
    }

    [Fact]
    public void View_and_search_work_on_a_walk_scan()
    {
        using var t = new TempDir();
        t.File(@"docs\big.pdf", 300_000);
        t.File(@"docs\small.txt", 10);
        t.File(@"video\film.mp4", 900_000);
        t.File(@"video\sub\clip.mp4", 50_000);
        var ix = WalkScanner.Scan(t.Path);
        Assert.Equal(4, ix.FileCount(0));
        Assert.Equal(1_250_010, ix.TotalSize);
        var view = IndexQueries.View(ix, t.Path, 2, 0.0001)!;
        Assert.Equal(2, view.Children!.Count);
        Assert.Equal("video", view.Children[0].Name);
        Assert.Equal(Categories.Video, view.Children[0].Category);
        var hits = IndexQueries.Search(ix, new SearchFilter { Extensions = new() { "mp4" }, Folders = false }, null);
        Assert.Equal(2, hits.Count);
        Assert.Equal(900_000, hits[0].Size);
        var big = IndexQueries.Search(ix, new SearchFilter { MinSize = 200_000, Folders = false }, null);
        Assert.Equal(2, big.Count);
        var wild = IndexQueries.Search(ix, new SearchFilter { Text = "*.pdf" }, null);
        Assert.Single(wild);
        var types = IndexQueries.Types(ix);
        Assert.Equal(950_000, types.First(x => x.Category == Categories.Video).Size);
    }

    [Fact]
    public void Mft_scan_matches_the_walk_scan_when_run_as_administrator()
    {
        if (!MftScanner.CanUse('C', out _)) return; // needs administrator rights; checked by hand in an elevated run
        using var t = new TempDir();
        t.File(@"a\1.bin", 123_456);
        t.File(@"a\b\2.bin", 654_321);
        using var mft = new MftScanner('C');
        var ix = mft.Scan();
        var i = ix.Find(t.Path);
        Assert.True(i > 0);
        Assert.Equal(777_777, ix.Size(i));
        Assert.Equal(2, ix.FileCount(i));
    }
}

public class MonitorTests
{
    [Fact]
    public void Forecast_finds_the_day_the_drive_is_full()
    {
        var now = DateTime.UtcNow;
        var samples = Enumerable.Range(0, 8).Select(d => new SpaceMonitor.Sample
        {
            T = now.AddDays(d - 7), Free = 100L * 1024 * 1024 * 1024 - d * 10L * 1024 * 1024 * 1024, Total = 1L << 40,
        }).ToList();
        var f = SpaceMonitor.ForecastOf("D:", samples, samples[^1].Free, 1L << 40);
        Assert.NotNull(f.DaysLeft);
        Assert.InRange(f.DaysLeft!.Value, 2.5, 3.5);
        Assert.InRange(f.GrowthPerDay, 9.9 * (1L << 30), 10.1 * (1L << 30));
    }

    [Fact]
    public void Alert_only_under_the_threshold_and_not_twice()
    {
        using var t = new TempDir();
        var m = new SpaceMonitor(t.Path);
        var drives = new[] { ("D:", 5L << 30, 100L << 30) };
        var first = m.Check(10, DateTime.UtcNow, drives);
        Assert.Single(first);
        var again = m.Check(10, DateTime.UtcNow.AddHours(1), drives);
        Assert.Empty(again);
        var ok = m.Check(10, DateTime.UtcNow.AddHours(13), new[] { ("D:", 50L << 30, 100L << 30) });
        Assert.Empty(ok);
        Assert.Single(m.AlertsSince(0));
    }
}

public class QuarantineTests
{
    [Fact]
    public void Delete_and_restore()
    {
        using var data = new TempDir();
        using var t = new TempDir();
        var file = t.File(@"x\keep.txt", 42);
        var q = new Quarantine(data.Path);
        var r = q.Delete(new[] { file }, "test", 30);
        Assert.Single(r.Done);
        Assert.False(File.Exists(file));
        var item = Assert.Single(q.Items());
        Assert.Equal(42, item.Size);
        var back = q.Restore(item.Id, "test");
        Assert.Equal(file, back);
        Assert.True(File.Exists(file));
        Assert.Empty(q.Items());
        Assert.Equal(2, q.LogEntries().Count);
        // Purge after the 30 days.
        q.Delete(new[] { file }, "test", 30);
        Assert.Equal(1, q.Purge(DateTime.UtcNow.AddDays(31)));
        Assert.Empty(q.Items());
        var qroot = Path.Combine(Path.GetPathRoot(file)!, Quarantine.FolderName);
        try { if (Directory.Exists(qroot) && !Directory.EnumerateFileSystemEntries(qroot).Any()) Directory.Delete(qroot); } catch { }
    }

    [Fact]
    public void Cloud_folders_are_recognised()
    {
        Assert.Equal("Google Drive", CloudFolders.CloudOf(@"E:\Google Drive\Claude\x.txt"));
        Assert.Equal("OneDrive", CloudFolders.CloudOf(@"C:\Users\x\OneDrive\Documents\a.docx"));
        Assert.Null(CloudFolders.CloudOf(@"D:\Data\a.docx"));
    }
}

[Collection("ClientStore")]   // they share ClientStore.Directory: one after the other
public class RemoteTests
{
    [Fact]
    public void Codes_and_proofs()
    {
        var code = Pairing.NewCode();
        Assert.True(Pairing.IsWellFormed(code));
        Assert.False(Pairing.IsWellFormed("ABC"));
        Assert.Equal(4, code.Length);
        Assert.True(code.All(char.IsAsciiDigit));
        Assert.True(Pairing.IsWellFormed(" 48 21 "));
        Assert.False(Pairing.IsWellFormed("48211"));
        var p = Pairing.Proof(code, "client", "AA", "BB");
        Assert.True(Pairing.ProofMatches(p, Pairing.Proof(Pairing.Format(code).ToLowerInvariant(), "client", "AA", "BB")));
        Assert.False(Pairing.ProofMatches(p, Pairing.Proof(code, "server", "AA", "BB")));
        Assert.True(NetworkRules.IsAllowed(IPAddress.Parse("192.168.2.10")));
        Assert.True(NetworkRules.IsAllowed(IPAddress.Loopback));
        Assert.False(NetworkRules.IsAllowed(IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public async Task Laptop_pairs_with_server_and_reads_it()
    {
        using var server = new TempDir();
        using var client = new TempDir();
        using var files = new TempDir();
        files.File(@"big\a.iso", 2_000_000);
        File.WriteAllText(Path.Combine(server.Path, "remote.json"), "{\"Port\": 47931}");
        File.WriteAllText(Path.Combine(server.Path, "settings.json"), $"{{\"ExtraFolders\": [{System.Text.Json.JsonSerializer.Serialize(files.Path)}]}}");
        var host = new ServerHost(server.Path, machineScope: false);
        using var engine = new ScanEngine(server.Path, isServer: true);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var run = new Listener(host, engine, null, IPAddress.Loopback).RunAsync(cts.Token);
        await Task.Delay(300);

        ClientStore.Directory = client.Path;
        var cert = ClientStore.Certificate;
        // Wrong code: refused, nothing saved.
        await Assert.ThrowsAnyAsync<Exception>(() => RemoteSource.PairAsync("127.0.0.1", 47931, "AAAA-BBBB-CCCC", cert));
        var code = host.NewCode();
        var known = await RemoteSource.PairAsync("127.0.0.1", 47931, code, cert);
        Assert.Equal(Environment.MachineName, known.Name);
        Assert.Single(host.Clients());

        var remote = new RemoteSource(known, cert);
        var info = await remote.InfoAsync();
        Assert.Contains(info.Volumes, v => v.Id == files.Path);
        await engine.ScanAsync(files.Path);
        var view = await remote.ViewAsync(files.Path, files.Path, 2, 0.001);
        Assert.Equal(2_000_000, view!.Size);
        var hits = await remote.SearchAsync(new SearchFilter { Text = "*.iso", Volume = files.Path });
        Assert.Single(hits);

        // Cleaning on the server: asked from here, done there; the protected places are refused by the server itself.
        await remote.DeleteAsync([Path.Combine(files.Path, "big", "a.iso")], "test");
        var job = await remote.CleanAsync([new CleanTarget { Kind = "quarantine", Path = "" }], "test");
        for (var i = 0; i < 100 && job.Running; i++) { await Task.Delay(50); job = (await remote.CleanStatusAsync(job.Id))!; }
        Assert.Equal((2_000_000L, null), (job.Freed, job.Error));
        Assert.Null(await remote.CleanStatusAsync("no such job"));
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => remote.CleanAsync([new CleanTarget { Kind = "temp", Path = windows }], "test"));
        Assert.Equal("protected", refused.Message);
        Assert.Single((await remote.DeleteAsync([Path.Combine(windows, "notepad.exe")], "test")).Failed);

        // A laptop that is not paired gets nothing.
        using var other = new TempDir();
        var stranger = Identity.LoadOrCreate(Path.Combine(other.Path, "id.bin"), "stranger", machineScope: false);
        var bad = new RemoteSource(known, stranger);
        await Assert.ThrowsAnyAsync<Exception>(() => bad.InfoAsync());
        cts.Cancel();
        await run;
    }
}

public class UpdateTests
{
    [Fact]
    public void Versions_compare_as_numbers()
    {
        Assert.True(Updater.IsNewer("0.1.10", "0.1.9"));
        Assert.False(Updater.IsNewer("0.1.0", "0.1.0"));
        Assert.False(Updater.IsNewer("garbage", "0.1.0"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Service_says_it_started_well_long_before_the_helper_gives_up(bool scanning)
    {
        var t = TimeSpan.Zero;
        while (t < Updater.HealthyAfter) t += Updater.ServiceStep(healthy: false, scanning);
        Assert.True(t <= TimeSpan.FromMinutes(2) && t < Updater.WaitForHealthy, t.ToString());
    }

    [Fact]
    public void Unsigned_file_is_not_accepted()
    {
        using var t = new TempDir();
        var f = t.File("fake.exe", 1000);
        Assert.False(Updater.SignedByMaxaSoft(f));
    }
}

/// <summary>
/// By hand only: pairs this user's MaxaScan window with a running service.
/// MAXASCAN_LIVE=host:port:code dotnet test --filter Live
/// </summary>
[Collection("ClientStore")]
public class LiveTests
{
    [Fact]
    public async Task Live_pair_with_a_running_service()
    {
        if (Environment.GetEnvironmentVariable("MAXASCAN_LIVE") is not { Length: > 0 } live) return;
        var parts = live.Split(':');
        ClientStore.Directory = Infrastructure.AppPaths.UserDir;
        var known = await RemoteSource.PairAsync(parts[0], int.Parse(parts[1]), parts[2], ClientStore.Certificate);
        var list = ClientStore.Load();
        list.Servers.Add(known);
        ClientStore.Save(list);
        var info = await new RemoteSource(known, ClientStore.Certificate).InfoAsync();
        Assert.True(info.IsServer);
    }
}

public class CloudDriveTests
{
    [Fact]
    public void GoogleDriveMirrorDriveIsRecognised()
    {
        var root = Directory.CreateTempSubdirectory("maxascan-cloud").FullName;
        try
        {
            Assert.Null(MaxaScan.Core.Cleanup.CloudFolders.DescribeDrive(root, ""));
            Directory.CreateDirectory(Path.Combine(root, ".shortcut-targets-by-id"));
            var target = Directory.CreateTempSubdirectory("maxascan-mirror").FullName;
            var t = Type.GetTypeFromProgID("WScript.Shell")!;
            dynamic shell = Activator.CreateInstance(t)!;
            var lnk = shell.CreateShortcut(Path.Combine(root, "Моят диск.lnk"));
            lnk.TargetPath = target;
            lnk.Save();
            var d = MaxaScan.Core.Cleanup.CloudFolders.DescribeDrive(root, "Google Drive");
            Assert.NotNull(d);
            Assert.Equal("Google Drive", d!.Value.Provider);
            Assert.Equal(target.TrimEnd('\\'), d.Value.Local!.TrimEnd('\\'), ignoreCase: true);
            Directory.Delete(target);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void RealDriveGIsRecognisedWhenPresent()
    {
        if (!File.Exists(@"G:\Моят диск.lnk") && !File.Exists(@"G:\My Drive.lnk")) return;
        var d = MaxaScan.Core.Cleanup.CloudFolders.DescribeGoogleDrive("G:", "");
        Assert.NotNull(d);
        Assert.NotEmpty(d!.Value.Places);
        Assert.All(d.Value.Places, p => Assert.True(Directory.Exists(p.Path)));
        // Google Drive's own list on this computer says the mirror is on E: (found without the shortcut too).
        var fromDriveFs = MaxaScan.Core.Cleanup.CloudFolders.GoogleDrivePlaces("G:\\", out var mounted);
        if (fromDriveFs.Count > 0)
        {
            Assert.True(mounted);
            Assert.Contains(fromDriveFs, p => p.Kind == "drive");
        }
    }
}

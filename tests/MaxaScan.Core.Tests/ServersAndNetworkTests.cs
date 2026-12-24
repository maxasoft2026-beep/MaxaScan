using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Model;
using MaxaScan.Core.Remote;
using MaxaScan.Core.Scanning;

namespace MaxaScan.Core.Tests;

/// <summary>The paired servers must not disappear from the window when a file cannot be read for a moment.</summary>
[Collection("ClientStore")]   // they share ClientStore.Directory: one after the other
public class ServerListTests
{
    private static KnownServerList One() => new() { Servers = { new KnownServer { Name = "SRV", Host = "srv", ServerThumbprint = "AA" } } };

    private static void InTempStore(Action body)
    {
        using var t = new TempDir();
        var old = ClientStore.Directory;
        ClientStore.Directory = t.Path;
        try { body(); } finally { ClientStore.Directory = old; }
    }

    [Fact]
    public void Damaged_list_comes_back_from_the_second_copy() => InTempStore(() =>
    {
        ClientStore.Save(One());
        File.WriteAllText(ClientStore.ServersFile, "{ \"Servers\": [");
        Assert.Equal("SRV", Assert.Single(ClientStore.Load().Servers).Name);
    });

    [Fact]
    public void List_held_by_another_program_is_not_taken_for_empty() => InTempStore(() =>
    {
        ClientStore.Save(One());
        using (new FileStream(ClientStore.ServersFile, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Single(ClientStore.Load().Servers);
        File.Delete(ClientStore.BackupFile);
        using (new FileStream(ClientStore.ServersFile, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => ClientStore.Load());
        Assert.Single(ClientStore.Load().Servers);
    });

    [Fact]
    public void No_list_yet_is_an_empty_one() => InTempStore(() => Assert.Empty(ClientStore.Load().Servers));

    [Fact]
    public async Task Trouble_with_the_certificate_is_an_error_of_the_server_not_a_missing_server()
    {
        var r = new RemoteSource(One().Servers[0], () => throw new IOException("locked"));
        Assert.Equal("SRV", r.DisplayName);
        await Assert.ThrowsAsync<IOException>(() => r.InfoAsync());
    }

    [Fact]
    public async Task Identity_that_is_held_for_a_moment_is_kept()
    {
        using var t = new TempDir();
        var file = Path.Combine(t.Path, "id.bin");
        var first = Identity.Thumbprint(Identity.LoadOrCreate(file, "test", machineScope: false));
        var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Run(async () => { await Task.Delay(200); hold.Dispose(); });
        Assert.Equal(first, Identity.Thumbprint(Identity.LoadOrCreate(file, "test", machineScope: false)));
        await release;
    }

    [Fact]
    public void Identity_that_cannot_be_read_is_set_aside()
    {
        using var t = new TempDir();
        var file = Path.Combine(t.Path, "id.bin");
        File.WriteAllBytes(file, [1, 2, 3]);
        Identity.LoadOrCreate(file, "test", machineScope: false);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(file + ".unreadable"));
    }
}

public class NetworkDriveTests
{
    [Theory]
    [InlineData(@"\\server\share", "share")]
    [InlineData(@"\\server\share\sub", @"share\sub")]
    public void Name_is_the_share(string share, string name) => Assert.Equal(name, NetworkDrives.NameOf(share));

    [Fact]
    public void Volumes_answers_at_once_even_when_a_network_drive_does_not()
    {
        using var t = new TempDir();
        using var e = new ScanEngine(t.Path, isServer: false);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var v = e.Volumes();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), sw.Elapsed.ToString());
        Assert.Equal(NetworkDrives.List().Select(n => n.Id).Order(), v.Where(x => x.Network is not null).Select(x => x.Id).Order());
        using var server = new ScanEngine(t.Path, isServer: true);
        Assert.DoesNotContain(server.Volumes(), x => x.Network is not null);
    }

    [Fact]
    public void Scan_works_on_a_share_path()
    {
        using var t = new TempDir();
        t.File(@"a\b\1.bin", 5000);
        var unc = @"\\localhost\" + t.Path.Replace(':', '$');
        if (!Directory.Exists(unc)) return;   // needs the administrative share of this computer
        var ix = WalkScanner.Scan(unc);
        Assert.Equal(5000, ix.TotalSize);
        Assert.True(ix.Find(unc + @"\a\b\1.bin") > 0);
    }

    [Fact]
    public async Task Deleting_on_a_share_does_not_add_the_share_as_a_drive()
    {
        using var t = new TempDir();
        using var e = new ScanEngine(t.Path, isServer: false);
        var before = e.Volumes().Count;
        await e.DeleteAsync([@"\\localhost\no-such-share\x.txt"], "test");
        Assert.Equal(before, e.Volumes().Count);
    }
}

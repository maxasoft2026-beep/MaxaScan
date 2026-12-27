using MaxaScan.Core.Cleanup;

namespace MaxaScan.Core.Tests;

public sealed class LeftoversTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "maxascan-left-" + Guid.NewGuid().ToString("N"))).FullName;
    private string Data => Path.Combine(_root, "data");
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private void Technical()
    {
        Directory.CreateDirectory(Path.Combine(Data, "update", "installed"));
        File.WriteAllText(Path.Combine(Data, "update", "installed", "setup.exe"), "x");
        foreach (var f in new[] { "service.log", "health-0.3.0.ok", "window.json.tmp" }) File.WriteAllText(Path.Combine(Data, f), "x");
    }

    /// <summary>A file in quarantine as MaxaScan stores it, without touching the root of a real drive.</summary>
    private string Quarantined()
    {
        var stored = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, Quarantine.FolderName, "1")).FullName, "mine.txt");
        File.WriteAllText(stored, "mine");
        MaxaScan.Core.Infrastructure.JsonStore.Save(Path.Combine(Data, "quarantine.json"), new List<MaxaScan.Core.Model.QuarantineItem>
        {
            new() { Id = "1", OriginalPath = Path.Combine(_root, "mine.txt"), StoredPath = stored, Size = 4, ExpiresUtc = DateTime.UtcNow.AddDays(30) },
        });
        return stored;
    }

    [Fact]
    public void Only_logs_and_update_files_leave_nothing_behind()
    {
        Technical();
        var left = new Leftovers([Data]);
        Assert.False(left.HasData());
        left.Remove(data: false, quarantine: false);
        Assert.False(Directory.Exists(Data));
    }

    [Fact]
    public void Quiet_uninstall_keeps_the_data_and_the_quarantine()
    {
        Technical();
        File.WriteAllText(Path.Combine(Data, "settings.json"), "{}");
        var stored = Quarantined();
        var left = new Leftovers([Data]);
        Assert.True(left.HasData());
        Assert.Equal((1, 4L), left.Quarantined());
        left.Remove(data: false, quarantine: false);
        Assert.Equal(["quarantine.json", "settings.json"], Directory.GetFileSystemEntries(Data).Select(Path.GetFileName).Order());
        Assert.True(File.Exists(stored));
    }

    [Fact]
    public void Yes_to_the_data_and_no_to_the_quarantine_keeps_the_files_and_their_list()
    {
        Technical();
        File.WriteAllText(Path.Combine(Data, "settings.json"), "{}");
        var stored = Quarantined();
        new Leftovers([Data]).Remove(data: true, quarantine: false);
        Assert.Equal(["quarantine.json"], Directory.GetFileSystemEntries(Data).Select(Path.GetFileName));
        Assert.True(File.Exists(stored));
    }

    [Fact]
    public void Yes_to_both_removes_everything()
    {
        Technical();
        File.WriteAllText(Path.Combine(Data, "settings.json"), "{}");
        var stored = Quarantined();
        new Leftovers([Data]).Remove(data: true, quarantine: true);
        Assert.False(Directory.Exists(Data));
        Assert.False(File.Exists(stored));
        Assert.False(Directory.Exists(Path.Combine(_root, Quarantine.FolderName)));
    }

    [Fact]
    public void What_is_behind_a_link_is_never_deleted()
    {
        var other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        File.WriteAllText(Path.Combine(other, "keep.txt"), "x");
        Directory.CreateDirectory(Data);
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(Data, "snapshots")}\" \"{other}\"") { CreateNoWindow = true })!) p.WaitForExit();
        new Leftovers([Data]).Remove(data: true, quarantine: true);
        Assert.False(Directory.Exists(Data));
        Assert.True(File.Exists(Path.Combine(other, "keep.txt")));
    }
}

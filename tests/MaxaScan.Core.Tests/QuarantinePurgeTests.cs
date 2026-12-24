using MaxaScan.Core.Cleanup;
using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Model;

namespace MaxaScan.Core.Tests;

public class QuarantinePurgeTests
{
    private static List<QuarantineItem> Stored(string data) => JsonStore.LoadOrNew<List<QuarantineItem>>(Path.Combine(data, "quarantine.json"));

    [Fact]
    public void Expired_goes_for_good_also_when_read_only_and_the_rest_stays()
    {
        using var data = new TempDir();
        using var t = new TempDir();
        var f = t.File(@"old\sub\a.bin", 100);
        File.SetAttributes(f, FileAttributes.ReadOnly);
        var keep = t.File("new.bin", 50);
        var q = new Quarantine(data.Path);
        Assert.Single(q.Delete([Path.Combine(t.Path, "old")], "test", 30).Done);
        Assert.Single(q.Delete([keep], "test", 60).Done);
        var stored = q.Items().First(i => i.IsDir).StoredPath;
        Assert.Equal(0, q.Purge());
        Assert.Equal(1, q.Purge(DateTime.UtcNow.AddDays(31)));
        Assert.False(Directory.Exists(stored));
        Assert.False(Directory.Exists(Path.GetDirectoryName(stored)));
        var left = Assert.Single(q.Items());
        Assert.True(File.Exists(left.StoredPath));
        Assert.Equal("purge", q.LogEntries().First().Action);
        q.Restore(left.Id, "test");
        Assert.True(File.Exists(keep));
    }

    [Fact]
    public void Drive_that_is_not_connected_is_not_forgotten()
    {
        using var data = new TempDir();
        var letter = "QWUV".First(c => !Directory.Exists(c + @":\"));
        JsonStore.Save(Path.Combine(data.Path, "quarantine.json"), new List<QuarantineItem>
        {
            new() { Id = "1", OriginalPath = letter + @":\a.bin", StoredPath = $@"{letter}:\{Quarantine.FolderName}\1\a.bin", ExpiresUtc = DateTime.UtcNow.AddDays(-1) },
        });
        Assert.Equal(0, new Quarantine(data.Path).Purge());
        Assert.Single(Stored(data.Path));
    }

    [Fact]
    public void File_in_use_is_tried_again_later()
    {
        using var data = new TempDir();
        using var t = new TempDir();
        var q = new Quarantine(data.Path);
        q.Delete([t.File("a.bin", 10)], "test", 30);
        var later = DateTime.UtcNow.AddDays(31);
        using (new FileStream(q.Items()[0].StoredPath, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Equal(0, q.Purge(later));
        Assert.Single(q.Items());
        Assert.Equal(1, q.Purge(later));
        Assert.Empty(q.Items());
    }

    [Fact]
    public void Nothing_outside_a_quarantine_folder_is_ever_deleted()
    {
        using var data = new TempDir();
        using var t = new TempDir();
        var f = t.File("mine.bin", 10);
        JsonStore.Save(Path.Combine(data.Path, "quarantine.json"), new List<QuarantineItem> { new() { Id = "1", OriginalPath = f, StoredPath = f, ExpiresUtc = DateTime.UtcNow.AddDays(-1) } });
        Assert.Equal(0, new Quarantine(data.Path).Purge());
        Assert.True(File.Exists(f));
    }

    [Fact]
    public void Link_inside_a_deleted_folder_does_not_take_its_target_along()
    {
        using var data = new TempDir();
        using var t = new TempDir();
        var outside = t.File(@"outside\keep.bin", 10);
        t.File(@"old\x.bin", 10);
        var link = Path.Combine(t.Path, "old", "link");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.GetDirectoryName(outside)}\"") { CreateNoWindow = true })!.WaitForExit();
        Assert.True(File.Exists(Path.Combine(link, "keep.bin")));
        var q = new Quarantine(data.Path);
        q.Delete([Path.Combine(t.Path, "old")], "test", 30);
        Assert.Equal(1, q.Purge(DateTime.UtcNow.AddDays(31)));
        Assert.True(File.Exists(outside));
    }
}

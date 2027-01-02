using MaxaScan.Core.Analysis;
using MaxaScan.Core.Index;
using MaxaScan.Core.Model;
using MaxaScan.Core.Scanning;
using Xunit;

namespace MaxaScan.Core.Tests;

/// <summary>The list of files: small in the memory, on the disk while nobody looks (0.4.1).</summary>
public class MemoryTests
{
    private static readonly string[] Names = ["report.pdf", "Отчет 2026.docx", "café.JPG", "写真.png", "no extension", ".x", "broken\uD800name.zip", new string('я', 255), new string('a', 600) + ".mp4"];

    private static FileIndex Sample()
    {
        var ix = new FileIndex(@"X:\") { Method = "MFT" };
        var dir = ix.Add("папка", 0, 0, 0, 0, 3, FileIndex.FlagDir, 40);
        for (var i = 0; i < Names.Length; i++) ix.Add(Names[i], i % 2 == 0 ? dir : 0, 100 + i, 4096, 1000 + i, i, 0, (ulong)(50 + i * 1000));
        ix.Trim();
        ix.Finish();
        return ix;
    }

    private static void Same(FileIndex a, FileIndex b)
    {
        Assert.Equal((a.Root, a.Method, a.ScannedUtc, a.Duration, a.Count), (b.Root, b.Method, b.ScannedUtc, b.Duration, b.Count));
        for (var i = 0; i < a.Count; i++)
        {
            Assert.Equal((a.Name(i), a.Parent(i), a.Size(i), a.Alloc(i), a.ModifiedFileTime(i)), (b.Name(i), b.Parent(i), b.Size(i), b.Alloc(i), b.ModifiedFileTime(i)));
            Assert.Equal((a.SecurityId(i), a.Flags(i), a.Frn(i), a.Category(i), a.FileCount(i)), (b.SecurityId(i), b.Flags(i), b.Frn(i), b.Category(i), b.FileCount(i)));
            Assert.Equal((a.FirstChild(i), a.NextSibling(i), a.FullPath(i)), (b.FirstChild(i), b.NextSibling(i), b.FullPath(i)));
        }
    }

    [Fact]
    public void Names_keep_every_character_and_their_type()
    {
        var ix = Sample();
        for (var i = 0; i < Names.Length; i++)
        {
            Assert.Equal(Names[i], ix.Name(i + 2));
            Assert.Equal(Categories.Of(Names[i], false), ix.Category(i + 2));
            Assert.Equal(i + 2, ix.ByFrn((ulong)(50 + i * 1000)));
            Assert.Equal(i + 2, ix.Find(ix.FullPath(i + 2)));
        }
        Assert.Equal(Categories.Folder, ix.Category(1));
        Assert.Equal(-1, ix.ByFrn(51));
        Assert.Equal(-1, ix.ByFrn(99_999_999));
    }

    [Fact]
    public void The_list_comes_back_from_the_disk_the_same()
    {
        var ix = Sample();
        ix.SetName(2, "ново име.avi");
        ix.Finish();
        using var m = new MemoryStream();
        ix.Save(m);
        m.Position = 0;
        var back = FileIndex.Load(m);
        Same(ix, back);
        Assert.Equal(Categories.Video, back.Category(2));
        // It can still grow: new files from the change journal.
        Assert.Equal(1, back.ByFrn(40));
        var n = back.Add("new.txt", 1, 7, 8, 9, 0, 0, 2_000_000);
        back.RegisterFrn(2_000_000, n);
        back.Finish();
        Assert.Equal(n, back.ByFrn(2_000_000));
        Assert.Equal(ix.TotalSize + 7, back.TotalSize);
    }

    [Fact]
    public void Many_names_fill_many_pages()
    {
        var pool = new NamePool();
        var at = Enumerable.Range(0, 200_000).Select(i => pool.Add(i % 3 == 0 ? $"файл {i}.pdf" : $"file {i}.pdf")).ToList();
        for (var i = 0; i < at.Count; i += 777) Assert.Equal(i % 3 == 0 ? $"файл {i}.pdf" : $"file {i}.pdf", pool.Get(at[i].At, at[i].Length));
    }

    private sealed class Temp : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("maxascan-mem-").FullName;
        public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_idle_list_goes_to_the_disk_and_comes_back_when_asked(bool server)
    {
        using var data = new Temp();
        using var tree = new Temp();
        Directory.CreateDirectory(Path.Combine(tree.Path, "a", "b"));
        File.WriteAllBytes(Path.Combine(tree.Path, "a", "b", "big.iso"), new byte[300_000]);
        File.WriteAllBytes(Path.Combine(tree.Path, "small.txt"), new byte[10]);
        string file;
        using (var e = new ScanEngine(data.Path, server))
        {
            await e.ScanAsync(tree.Path);
            var before = await e.ViewAsync(tree.Path, tree.Path, 3, 0.0005);
            Assert.Equal(0, e.ParkIdle(ScanEngine.ParkAfter));   // just used
            Assert.Equal(1, e.ParkIdle(TimeSpan.Zero));
            file = Assert.Single(Directory.GetFiles(data.Path, "index-*.tmp"));
            Assert.Throws<IOException>(() => File.OpenRead(file));
            Assert.Equal("ready", e.Volumes().Single(v => v.Id == tree.Path).State);

            var after = await e.ViewAsync(tree.Path, tree.Path, 3, 0.0005);
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(before), System.Text.Json.JsonSerializer.Serialize(after));
            Assert.False(File.Exists(file));

            Assert.Equal(1, e.ParkIdle(TimeSpan.Zero));
            Assert.EndsWith("big.iso", (await e.SearchAsync(new SearchFilter { Text = "*.iso" })).Single().Path);
            Assert.Equal(1, e.ParkIdle(TimeSpan.Zero));
            Assert.Equal(300_010, (await e.TypesAsync(tree.Path, tree.Path)).Sum(t => t.Size));

            // Deleted while it is on the disk, and another question at the same time.
            Assert.Equal(1, e.ParkIdle(TimeSpan.Zero));
            var asked = e.TypesAsync(tree.Path, tree.Path);
            Assert.Single((await e.DeleteAsync([Path.Combine(tree.Path, "small.txt")], "test")).Done);
            await asked.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(300_000, (await e.ViewAsync(tree.Path, tree.Path, 1, 0.0005))!.Size);

            // Scanned again while it is on the disk: the new list replaces it.
            Assert.Equal(1, e.ParkIdle(TimeSpan.Zero));
            File.WriteAllBytes(Path.Combine(tree.Path, "second.txt"), new byte[20]);
            await e.ScanAsync(tree.Path);
            Assert.False(File.Exists(file));
            Assert.Equal(300_020, (await e.ViewAsync(tree.Path, tree.Path, 1, 0.0005))!.Size);
            Assert.Equal(1, e.ParkIdle(TimeSpan.Zero));
            Assert.True(File.Exists(file));
        }
        Assert.False(File.Exists(file));   // nothing stays behind when MaxaScan ends
    }

    [Theory]
    [InlineData("2027-01-02 08:00", "2027-01-02 13:59", false)]
    [InlineData("2027-01-02 08:00", "2027-01-02 14:00", true)]
    [InlineData("2027-01-02 20:00", "2027-01-02 23:34", false)]
    [InlineData("2027-01-02 20:00", "2027-01-02 23:36", true)]
    [InlineData("2027-01-02 23:36", "2027-01-02 23:56", false)]
    [InlineData("2027-01-02 23:36", "2027-01-03 00:06", false)]
    public void The_sizes_of_the_day_are_kept_also_when_nobody_looks(string last, string now, bool due) =>
        Assert.Equal(due, ScanEngine.SnapshotDue(DateTime.Parse(last, System.Globalization.CultureInfo.InvariantCulture), DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));
}

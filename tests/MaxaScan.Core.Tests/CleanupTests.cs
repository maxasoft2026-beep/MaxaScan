using System.Diagnostics;
using MaxaScan.Core.Analysis;
using MaxaScan.Core.Cleanup;
using MaxaScan.Core.Model;
using MaxaScan.Core.Scanning;

namespace MaxaScan.Core.Tests;

public class AdvisorTests
{
    [Theory]
    [InlineData(@"C:\Windows")]
    [InlineData(@"c:\windows\System32\drivers\x.sys")]
    [InlineData(@"C:\Windows\.")]
    [InlineData(@"C:\Windows \")]
    [InlineData(@"C:\Temp\..\Windows\System32")]
    [InlineData(@"C:/Windows/System32")]
    [InlineData(@"\\?\C:\Windows\System32")]
    [InlineData(@"\\server\C$\Windows\System32")]
    [InlineData(@"D:\Windows")]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\Ana")]
    [InlineData(@"C:\Users\Ana\NTUSER.DAT")]
    [InlineData(@"C:\Users\Ana\AppData")]
    [InlineData(@"C:\Users\Ana\AppData\Local")]
    [InlineData(@"C:\Users\Ana\AppData\Local\Microsoft\Outlook\a.ost")]
    [InlineData(@"C:\Users\Ana\AppData\Local\Temp")]
    [InlineData(@"C:\Users\Ana\Documents")]
    [InlineData(@"C:\Users\Ana\Downloads")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files (x86)\Common Files\x")]
    [InlineData(@"C:\Program Files\WindowsApps\x")]
    [InlineData(@"C:\ProgramData")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows\x")]
    [InlineData(@"C:\ProgramData\Package Cache\{1}\a.msi")]
    [InlineData(@"C:\Windows\Installer\a.msi")]
    [InlineData(@"C:\Windows\WinSxS\x")]
    [InlineData(@"C:\pagefile.sys")]
    [InlineData(@"C:\hiberfil.sys")]
    [InlineData(@"C:\bootmgr")]
    [InlineData(@"C:\Recovery\x")]
    [InlineData(@"C:\System Volume Information\x")]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21\$R1.txt")]
    [InlineData(@"C:\Windows.old\Users\Ana\a.txt")]
    [InlineData(@"C:\.MaxaScan-Quarantine\1\a")]
    public void Never_to_the_quarantine(string path) => Assert.False(Advisor.Of(path).CanDelete);

    [Theory]
    [InlineData(@"C:\Windows2\a.txt", "other", Risk.Unknown)]
    [InlineData(@"C:\Work\Windows\a.txt", "other", Risk.Unknown)]
    [InlineData(@"D:\Users2", "other", Risk.Unknown)]
    [InlineData(@"C:\Users\Ana\Documents\a.docx", "other", Risk.Unknown)]
    [InlineData(@"C:\Users\Ana\AppData\Local\Temp\x\a.tmp", "temp", Risk.Safe)]
    [InlineData(@"C:\Windows\Temp\a.tmp", "temp", Risk.Safe)]
    [InlineData(@"C:\Windows\MEMORY.DMP", "dump", Risk.Safe)]
    [InlineData(@"D:\proj\node_modules\x\y.js", "devcache", Risk.Safe)]
    [InlineData(@"C:\Users\Ana\Downloads\setup.exe", "installer", Risk.Care)]
    [InlineData(@"C:\Program Files\SomeApp", "program", Risk.Danger)]
    [InlineData(@"D:\Games\steamapps\common\Game", "program", Risk.Care)]
    [InlineData(@"C:\Users\Ana\AppData\Roaming\App\x", "appdata", Risk.Danger)]
    [InlineData(@"D:\VM\disk.vhdx", "vm", Risk.Danger)]
    [InlineData(@"D:\Mail\archive.pst", "mail", Risk.Danger)]
    [InlineData(@"D:\Data\base.dbf", "db", Risk.Danger)]
    [InlineData(@"D:\Backup\full.tibx", "backup", Risk.Danger)]
    public void Can_be_deleted_and_the_risk_is_named(string path, string kind, Risk risk)
    {
        var a = Advisor.Of(path);
        Assert.Equal((kind, risk, true), (a.Kind, a.Risk, a.CanDelete));
    }

    [Theory]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21\$R1.txt", "recycle", @"C:\$Recycle.Bin", false)]
    [InlineData(@"C:\Windows.old\Windows\x", "windowsold", @"C:\Windows.old", true)]
    [InlineData(@"C:\Windows.old(1)", "windowsold", @"C:\Windows.old(1)", true)]
    [InlineData(@"C:\Windows\SoftwareDistribution\Download\a", "wucache", @"C:\Windows\SoftwareDistribution\Download", true)]
    [InlineData(@"C:\Users\Ana\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_1", "browsercache", @"C:\Users\Ana\AppData\Local\Google\Chrome\User Data\Default\Cache", false)]
    [InlineData(@"C:\hiberfil.sys", "hiberfil", @"C:\hiberfil.sys", true)]
    public void A_file_deep_inside_leads_to_the_place_that_is_cleaned(string path, string kind, string anchor, bool admin)
    {
        var a = Advisor.Of(path);
        Assert.Equal((kind, anchor, true, admin), (a.Kind, a.Anchor, a.CanClean, a.NeedsAdmin));
    }

    [Fact]
    public void Passwords_and_bookmarks_of_a_browser_are_not_its_cache()
    {
        var a = Advisor.Of(@"C:\Users\Ana\AppData\Local\Google\Chrome\User Data\Default\Login Data");
        Assert.Equal(("appdata", Risk.Danger, false), (a.Kind, a.Risk, a.CanClean));
    }

    [Fact]
    public void Real_folders_of_this_computer_are_kept()
    {
        foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.MyDocuments })
            Assert.False(Advisor.MayDelete(Environment.GetFolderPath(f)), f.ToString());
        Assert.False(Advisor.MayDelete(AppContext.BaseDirectory));
        // The folder that holds this program is not free to go either.
        Assert.False(Advisor.MayDelete(Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd('\\'))!));
    }

    [Fact]
    public void A_link_does_not_lead_around_the_rules()
    {
        using var t = new TempDir();
        var link = Path.Combine(t.Path, "win");
        Junction(link, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        try
        {
            Assert.Equal("temp", Advisor.Of(Path.Combine(link, "System32")).Kind);
            Assert.False(Advisor.MayDelete(Path.Combine(link, "System32")));
            // The link itself may go: only the link is moved.
            Assert.True(Advisor.MayDelete(link));
        }
        finally { Directory.Delete(link); }
    }

    internal static void Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }
}

public class CleanerTests
{
    [Fact]
    public async Task Precious_files_in_a_folder_are_found_before_it_is_deleted()
    {
        Assert.All(Advisor.PreciousTypes, x => Assert.Equal(Risk.Danger, Advisor.Of(@"D:\VM\one." + x).Risk));
        using var data = new TempDir();
        using var t = new TempDir();
        t.File(@"VM\deep\disk.vhdx", 2_000_000);
        t.File(@"VM2\film.mp4", 2_000_000);
        File.WriteAllText(Path.Combine(data.Path, "settings.json"), $"{{\"ExtraFolders\": [{System.Text.Json.JsonSerializer.Serialize(t.Path)}]}}");
        using var e = new ScanEngine(data.Path, false);
        await e.ScanAsync(t.Path);
        Task<List<SearchHit>> In(string dir) => e.SearchAsync(new SearchFilter { PathContains = Path.Combine(t.Path, dir) + "\\", Extensions = [.. Advisor.PreciousTypes], Folders = false, Volume = t.Path, MinSize = 1 << 20 });
        Assert.Single(await In("VM"));
        Assert.Empty(await In("VM2"));
    }

    private static string Old(string file)
    {
        var d = DateTime.UtcNow.AddDays(-30);
        File.SetCreationTimeUtc(file, d);
        File.SetLastWriteTimeUtc(file, d);
        return file;
    }

    [Fact]
    public void Quarantine_refuses_what_is_protected()
    {
        using var data = new TempDir();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var r = new Quarantine(data.Path).Delete([Path.Combine(windows, "notepad.exe"), windows], "test", 30);
        Assert.Empty(r.Done);
        Assert.All(r.Failed, f => Assert.EndsWith(Quarantine.ProtectedMark, f));
        Assert.True(File.Exists(Path.Combine(windows, "notepad.exe")));
    }

    [Fact]
    public void Old_files_go_new_files_files_in_use_and_what_is_behind_a_link_stay()
    {
        using var t = new TempDir();
        using var other = new TempDir();
        var outside = Old(other.File("outside.txt", 10));
        var gone = Old(t.File(@"a\old.tmp", 1000));
        File.SetAttributes(gone, FileAttributes.ReadOnly);
        var fresh = t.File(@"b\new.tmp", 10);
        var open = Old(t.File("open.tmp", 10));
        var link = Path.Combine(t.Path, "link");
        AdvisorTests.Junction(link, other.Path);
        using (new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var d = new SafeDelete(t.Path);
            d.Contents(DateTime.UtcNow.AddDays(-7));
            Assert.Equal(1000, d.Freed);
            Assert.Equal(1, d.Skipped);
        }
        Assert.False(File.Exists(gone));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(open));
        Assert.True(File.Exists(outside));
        Assert.True(Directory.Exists(link));
        var all = new SafeDelete(t.Path);
        all.All();
        Assert.False(Directory.Exists(t.Path));
        Assert.True(File.Exists(outside));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool CreateHardLinkW(string link, string file, IntPtr security);

    [Fact]
    public void Freed_space_of_a_file_with_two_names_is_counted_once_and_only_when_it_is_gone()
    {
        using var t = new TempDir();
        using var other = new TempDir();
        var a = t.File("a.bin", 50_000);
        Assert.True(CreateHardLinkW(Path.Combine(t.Path, "b.bin"), a, IntPtr.Zero));
        var outside = other.File("c.bin", 70_000);
        Assert.True(CreateHardLinkW(Path.Combine(t.Path, "c.bin"), outside, IntPtr.Zero));
        var d = new SafeDelete(t.Path);
        d.Contents();
        Assert.Equal(3, d.Removed);
        Assert.Equal(50_000, d.Freed);
        Assert.Equal(70_000, new FileInfo(outside).Length);
    }

    [Fact]
    public void A_folder_that_became_a_link_does_not_lead_outside()
    {
        using var t = new TempDir();
        using var other = new TempDir();
        var outside = other.File("x.txt", 10);
        var link = Path.Combine(t.Path, "bin");
        AdvisorTests.Junction(link, other.Path);
        // The place to clean itself turned into a link: nothing under it has its true path there.
        var d = new SafeDelete(link);
        d.Contents();
        Assert.True(File.Exists(outside));
        Assert.Equal(0, d.Removed);
        Directory.Delete(link);
    }

    [Theory]
    [InlineData("temp", @"C:\Windows\System32")]
    [InlineData("temp", @"C:\Windows\Temp\sub")]
    [InlineData("windowsold", @"C:\Windows")]
    [InlineData("recycle", @"C:\Users")]
    [InlineData("windows", @"C:\Windows")]
    public void Only_the_named_places_are_cleaned(string kind, string path) =>
        Assert.Equal("protected", Assert.Throws<CleanException>(() => Cleaner.Check(new CleanTarget { Kind = kind, Path = path })).Message);

    [Fact]
    public void Browser_that_is_running_is_noticed()
    {
        using var t = new TempDir();
        var cache = Path.Combine(t.Path, "User Data", "Default", "Cache");
        Directory.CreateDirectory(cache);
        Assert.False(Cleaner.BrowserInUse(cache));
        var f = t.File(@"User Data\lockfile", 0);
        using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) Assert.True(Cleaner.BrowserInUse(cache));
        Assert.False(Cleaner.BrowserInUse(cache));
    }

    [Fact]
    public async Task Quarantine_is_emptied_now_through_a_job()
    {
        using var data = new TempDir();
        using var t = new TempDir();
        using var e = new ScanEngine(data.Path, false);
        await e.DeleteAsync([t.File("a.bin", 500), t.File("b.bin", 300)], "test");
        var first = e.Quarantine.Items().First(i => i.Size == 500);
        async Task<CleanJob> Clean(string id)
        {
            var job = await e.CleanAsync([new CleanTarget { Kind = "quarantine", Path = id }], "test");
            for (var i = 0; i < 100 && job.Running; i++) { await Task.Delay(50); job = (await e.CleanStatusAsync(job.Id))!; }
            return job;
        }
        var one = await Clean(first.Id);
        Assert.Equal((500L, null), (one.Freed, one.Error));
        Assert.Single(e.Quarantine.Items());
        Assert.Equal(300, (await Clean("")).Freed);
        Assert.Empty(e.Quarantine.Items());
        Assert.Contains(e.Quarantine.LogEntries(), l => l.Action == "clean" && l.Size == 500);
        await Assert.ThrowsAsync<CleanException>(() => e.CleanAsync([new CleanTarget { Kind = "temp", Path = @"C:\Windows" }], "test"));
    }
}

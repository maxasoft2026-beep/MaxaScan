using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using MaxaScan.Core.Scanning;

namespace MaxaScan.Core.Cleanup;

/// <summary>How dangerous it is to remove something. Fixed rules, never an AI's opinion; what is not known is Unknown, not Safe.</summary>
public enum Risk { Unknown, Safe, Care, Danger, Blocked }

/// <param name="Kind">What it is: the key of its texts in the window ("Hid_…" the name, "Tip_…" the explanation).</param>
/// <param name="Anchor">The file or folder the rule is about (a file deep in the recycle bin → the recycle bin).</param>
/// <param name="CanDelete">May it be moved to the quarantine.</param>
/// <param name="CanClean">There is a cleaning of its own for the anchor (<see cref="Cleaner"/>).</param>
/// <param name="NeedsAdmin">That cleaning needs administrator rights.</param>
public sealed record Advice(string Kind, Risk Risk, string Anchor, bool CanDelete, bool CanClean = false, bool NeedsAdmin = false);

/// <summary>
/// Knows the files and folders of Windows and of common programs by their place: what they are, how risky it is to
/// remove them and what the right way is. Works on the path alone, so also for a server's files seen from a laptop.
/// </summary>
public static class Advisor
{
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private sealed record Rule(Regex Pattern, string Kind, Risk Risk, Del Delete, bool Clean = false, bool Admin = false);

    /// <summary>What may go to the quarantine: nothing, only what is inside the anchor, everything.</summary>
    private enum Del { No, Inside, Yes }

    private const string User = @"^[A-Z]:\\Users\\[^\\]+";
    private const string Chromium = @"\\AppData\\Local\\(?:Google\\Chrome(?: Beta| SxS)?|Microsoft\\Edge|BraveSoftware\\Brave-Browser|Vivaldi|Chromium)\\User Data";

    // The first rule that matches decides; the match itself is the anchor. (?=\\|$) ends it at a whole name.
    private static readonly Rule[] Rules =
    [
        R(@"^[A-Z]:\\\$Recycle\.Bin", "recycle", Risk.Care, Del.No, clean: true),
        R(@"^[A-Z]:\\\.MaxaScan-Quarantine", "quarantine", Risk.Care, Del.No),
        R(@"^[A-Z]:\\Windows\.old(?:\(\d+\)|\.\d+)?", "windowsold", Risk.Care, Del.No, clean: true, admin: true),
        R(@"^[A-Z]:\\\$(?:Windows\.~BT|Windows\.~WS|GetCurrent)", "winsetup", Risk.Care, Del.No, clean: true, admin: true),
        R(@"^[A-Z]:\\hiberfil\.sys", "hiberfil", Risk.Care, Del.No, clean: true, admin: true),
        R(@"^[A-Z]:\\pagefile\.sys", "pagefile", Risk.Blocked, Del.No),
        R(@"^[A-Z]:\\swapfile\.sys", "swapfile", Risk.Blocked, Del.No),
        R(@"^[A-Z]:\\System Volume Information", "shadow", Risk.Blocked, Del.No),

        R(@"^[A-Z]:\\Windows\\SoftwareDistribution\\Download", "wucache", Risk.Safe, Del.No, clean: true, admin: true),
        R(@"^[A-Z]:\\Windows\\Temp", "temp", Risk.Safe, Del.Inside, clean: true, admin: true),
        R(@"^[A-Z]:\\Windows\\WinSxS", "winsxs", Risk.Blocked, Del.No, clean: true, admin: true),
        R(@"^[A-Z]:\\Windows\\Installer", "installers", Risk.Blocked, Del.No),
        R(@"^[A-Z]:\\ProgramData\\Package Cache", "installers", Risk.Blocked, Del.No),
        R(@"^[A-Z]:\\Windows\\(?:MEMORY\.DMP|Minidump|LiveKernelReports)", "dump", Risk.Safe, Del.Yes, clean: true, admin: true),
        R(@"^[A-Z]:\\Windows\\Panther\\monitor", "dump", Risk.Safe, Del.Inside, clean: true, admin: true),
        R(@"^[A-Z]:\\(?:Windows|Recovery|Boot|EFI|PerfLogs|Documents and Settings|Config\.Msi|MSOCache|bootmgr|BOOTNXT|BOOTSECT\.BAK|DumpStack\.log(?:\.tmp)?|\$[^\\]*)", "windows", Risk.Blocked, Del.No),

        R(@"^[A-Z]:\\Program Files(?: \(x86\))?\\(?:Common Files|WindowsApps|ModifiableWindowsApps|Windows [^\\]+|Internet Explorer|Microsoft Update Health Tools|dotnet|MaxaScan)", "program", Risk.Blocked, Del.No),
        R(@"^[A-Z]:\\Program Files(?: \(x86\))?\\[^\\]+", "program", Risk.Danger, Del.Yes),
        R(@"^[A-Z]:\\Program Files(?: \(x86\))?", "program", Risk.Blocked, Del.No),
        R(@"^[A-Z]:\\(?:[^\\]+\\)*(?:steamapps\\common|Epic Games|GOG Galaxy\\Games|XboxGames)\\[^\\]+", "program", Risk.Care, Del.Yes),
        R(@"^[A-Z]:\\ProgramData\\(?:Microsoft|Windows[^\\]*|MaxaScan|regid[^\\]*|ssh)", "windows", Risk.Blocked, Del.No),
        R(@"^[A-Z]:\\ProgramData\\[^\\]+", "appdata", Risk.Danger, Del.Yes),
        R(@"^[A-Z]:\\ProgramData", "appdata", Risk.Blocked, Del.No),

        R(User + @"\\AppData\\Local\\Temp", "temp", Risk.Safe, Del.Inside, clean: true),
        R(User + @"\\AppData\\Local\\CrashDumps", "dump", Risk.Safe, Del.Yes, clean: true),
        R(User + Chromium + @"\\[^\\]+\\(?:Cache|Code Cache|GPUCache)", "browsercache", Risk.Safe, Del.No, clean: true),
        R(User + @"\\AppData\\Local\\Mozilla\\Firefox\\Profiles\\[^\\]+\\cache2", "browsercache", Risk.Safe, Del.No, clean: true),
        R(User + @"\\AppData\\Local\\(?:npm-cache|pip\\Cache|NuGet\\(?:v3-cache|plugins-cache)|Yarn\\Cache|D3DSCache|go-build)", "devcache", Risk.Safe, Del.Yes),
        R(User + @"\\(?:\.nuget\\packages|\.gradle\\caches|\.cargo\\registry\\cache)", "devcache", Risk.Safe, Del.Yes),
        R(User + @"\\AppData\\(?:Local|LocalLow|Roaming)\\(?:Microsoft|Packages|MaxaScan)", "appdata", Risk.Blocked, Del.No),
        R(User + @"\\AppData\\(?:Local|LocalLow|Roaming)\\[^\\]+", "appdata", Risk.Danger, Del.Yes),
        R(User + @"\\AppData(?:\\(?:Local|LocalLow|Roaming))?$", "appdata", Risk.Blocked, Del.No),
        R(User + @"\\(?:NTUSER\.[^\\]*|ntuser\.[^\\]*)", "profile", Risk.Blocked, Del.No),
        R(User + @"\\Downloads$", "downloads", Risk.Care, Del.No),
        R(User + @"\\(?:Desktop|Documents|Pictures|Music|Videos|OneDrive[^\\]*|Favorites|Contacts|Links|Saved Games|Searches)$", "personal", Risk.Blocked, Del.No),
        R(@"^[A-Z]:\\Users\\(?:Default|Default User|All Users)", "profile", Risk.Blocked, Del.No),
        R(User + "$", "profile", Risk.Blocked, Del.No),
        R(@"^[A-Z]:\\Users$", "profile", Risk.Blocked, Del.No),

        // By what the file is, wherever it lies.
        R(@"^.*\\node_modules", "devcache", Risk.Safe, Del.Yes),
        R(@"^.*\.(?:vhdx?|avhdx?|vmdk|vdi|qcow2|vmem|vmsn)$", "vm", Risk.Danger, Del.Yes),
        R(@"^.*\.(?:pst|ost|nst|mbox)$", "mail", Risk.Danger, Del.Yes),
        R(@"^.*\.(?:mdf|ldf|ndf|db|sqlite3?|accdb|mdb|ibd|myd|myi|fdb|gdb|dbf|edb)$", "db", Risk.Danger, Del.Yes),
        R(@"^.*\.(?:bak|tibx?|vbk|vib|wim|bkf|mrimg|gho)$", "backup", Risk.Danger, Del.Yes),
        R(@"^.*\.(?:dmp|mdmp|hdmp)$", "dump", Risk.Safe, Del.Yes),
        R(@"^.*\.(?:msi|msix|msixbundle|appx|appxbundle|iso)$", "installer", Risk.Care, Del.Yes),
        R(User + @"\\Downloads\\.*\.exe$", "installer", Risk.Care, Del.Yes),
    ];

    private static Rule R(string pattern, string kind, Risk risk, Del delete, bool clean = false, bool admin = false) =>
        new(new Regex(pattern.EndsWith('$') ? pattern : pattern + @"(?=\\|$)", Opt), kind, risk, delete, clean, admin);

    /// <summary>Types of files whose loss hurts most: a folder with such files in it is dangerous to delete.</summary>
    public static readonly string[] PreciousTypes =
    [
        "vhd", "vhdx", "avhd", "avhdx", "vmdk", "vdi", "qcow2", "pst", "ost", "nst", "mbox", "mdf", "ldf", "ndf", "db", "sqlite", "sqlite3", "accdb", "mdb",
        "ibd", "myd", "myi", "fdb", "gdb", "dbf", "edb", "bak", "tib", "tibx", "vbk", "vib", "wim", "bkf", "mrimg", "gho",
    ];

    /// <summary>What is this and how should it be removed. Only by the path; nothing on the disk is touched.</summary>
    public static Advice Of(string path)
    {
        var p = Clean(path);
        if (p.Length <= 3 && p.Length >= 2 && p[1] == ':') return new Advice("windows", Risk.Blocked, p, false);
        foreach (var r in Rules)
        {
            var m = r.Pattern.Match(p);
            if (!m.Success) continue;
            var inside = m.Length < p.Length;
            return new Advice(r.Kind, r.Risk, m.Value, r.Delete == Del.Yes || r.Delete == Del.Inside && inside, r.Clean, r.Admin);
        }
        return new Advice("other", Risk.Unknown, p, true);
    }

    /// <summary>\\?\C:\x and \\server\C$\x are C:\x; dots, slashes and spaces at the end are taken out.</summary>
    private static string Clean(string path)
    {
        var p = path.Replace('/', '\\');
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p[8..];
        else if (p.StartsWith(@"\\?\") || p.StartsWith(@"\\.\")) p = p[4..];
        try { p = Path.GetFullPath(p); } catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { }
        var admin = Regex.Match(p, @"^\\\\[^\\]+\\([A-Z])\$(?=\\|$)", Opt);
        if (admin.Success) p = admin.Groups[1].Value + ":" + p[admin.Length..];
        // "C:\\Windows \\x": Windows drops spaces and dots at the end of a name; here too, so they cannot hide it.
        if (p.Length > 3) p = p[..3] + string.Join('\\', p[3..].Split('\\').Select(x => x.TrimEnd(' ', '.')).Where(x => x.Length > 0));
        return p.Length > 3 ? p.TrimEnd('\\') : p;
    }

    /// <summary>
    /// The last word before a file is moved or deleted, on the computer that has it: the rules for the path as written
    /// and for the place it really leads to (short names, links to folders), and nothing that holds Windows, the
    /// programs, the profiles or MaxaScan itself, wherever they are on this computer.
    /// </summary>
    public static bool MayDelete(string path)
    {
        if (!Of(path).CanDelete) return false;
        var real = RealPath(path);
        // A path that cannot be resolved although it is there is not judged by its name alone.
        if (real is null) return !File.Exists(path) && !Directory.Exists(path);
        if (!Of(real).CanDelete) return false;
        var dir = real.TrimEnd('\\') + "\\";
        foreach (var keep in Keep.Value)
        {
            var k = keep.TrimEnd('\\') + "\\";
            if (k.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static readonly Lazy<List<string>> Keep = new(() =>
    {
        var list = new List<string> { AppContext.BaseDirectory, Infrastructure.AppPaths.ServiceDir, Infrastructure.AppPaths.UserDir };
        foreach (var f in new[]
                 {
                     Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                     Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Desktop,
                     Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic,
                 })
            if (Environment.GetFolderPath(f) is { Length: > 3 } p) list.Add(p);
        return list;
    });

    /// <summary>
    /// The true path of a file or folder: its folder with every link followed, and its own long name. The entry itself
    /// is not followed – moving a link moves only the link. Null when Windows does not tell.
    /// </summary>
    public static string? RealPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            var parent = Path.GetDirectoryName(full);
            if (parent is null) return full;
            var name = Path.GetFileName(full);
            // C:\PROGRA~1 → "Program Files".
            if (name.Contains('~') && new DirectoryInfo(parent).EnumerateFileSystemInfos(name).FirstOrDefault() is { } e) name = e.Name;
            const uint openExisting = Native.OPEN_EXISTING, backupSemantics = 0x02000000;
            using var h = Native.CreateFileW(parent, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE | Native.FILE_SHARE_DELETE, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
            if (h.IsInvalid) return null;
            var sb = new StringBuilder(1024);
            var n = GetFinalPathNameByHandleW(h, sb, sb.Capacity, 0);
            if (n == 0) return null;
            if (n > sb.Capacity) { sb.EnsureCapacity(n + 1); if (GetFinalPathNameByHandleW(h, sb, sb.Capacity, 0) == 0) return null; }
            return Path.Combine(Clean(sb.ToString()), name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle h, StringBuilder path, int size, uint flags);
}

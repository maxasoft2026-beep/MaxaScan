using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using MaxaScan.Core.Model;

namespace MaxaScan.Core.Cleanup;

/// <summary>A cleaning that was not done, with a key the window has a text for („Err_…“).</summary>
public sealed class CleanException(string key) : Exception(key);

/// <summary>
/// Cleans the places that have a right way of their own: recycle bins, temporary files, the cache of Windows Update,
/// the previous Windows, hibernation, the component store, browser caches. Unlike the quarantine this is for good.
/// What to clean is always checked again here against <see cref="Advisor"/>, on the computer that does it.
/// </summary>
public static class Cleaner
{
    /// <summary>Temporary files younger than this may still be needed by a program or by a restart that is waiting.</summary>
    public static readonly TimeSpan TempAge = TimeSpan.FromDays(7);

    public static bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>The true path of a target when it is what it says it is; otherwise an error.</summary>
    public static string Check(CleanTarget t)
    {
        var a = Advisor.Of(t.Path);
        if (!a.CanClean || a.Kind != t.Kind || !Same(a.Anchor, t.Path)) throw new CleanException("protected");
        var real = Advisor.RealPath(t.Path) ?? throw new CleanException("clean-failed");
        var r = Advisor.Of(real);
        if (r.Kind != t.Kind || !Same(r.Anchor, real)) throw new CleanException("protected");
        var info = new DirectoryInfo(real);
        if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0) throw new CleanException("protected");
        return real;
    }

    private static bool Same(string a, string b) => string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Cleans one place. <paramref name="allUsers"/>: the service empties the recycle bins of everybody, a window only its user's.</summary>
    /// <returns>Bytes freed and entries left because they are in use.</returns>
    public static (long Freed, int Skipped) Run(CleanTarget t, bool allUsers, Action<long> progress, CancellationToken ct)
    {
        var path = Check(t);
        switch (t.Kind)
        {
            case "recycle": return allUsers ? AllRecycleBins(path, progress, ct) : OwnRecycleBin(path);
            case "temp": return Contents(path, DateTime.UtcNow - TempAge, progress, ct);
            case "dump":
                if (Directory.Exists(path)) return Contents(path, null, progress, ct);
                var file = new SafeDelete(Path.GetDirectoryName(path)!, progress, ct);
                if (File.Exists(path)) file.One(path);
                return (file.Freed, file.Skipped);
            case "browsercache":
                if (BrowserInUse(path)) throw new CleanException("browser-open");
                return Contents(path, null, progress, ct);
            case "wucache":
                RequireThisWindows(path);
                using (new StoppedServices("wuauserv", "bits")) return Contents(path, null, progress, ct);
            case "windowsold": return Tree(path, progress, ct);
            case "winsetup":
                // Windows may be in the middle of an upgrade.
                if (Directory.Exists(path) && DateTime.UtcNow - LastChange(path) < TimeSpan.FromDays(2)) throw new CleanException("setup-running");
                return Tree(path, progress, ct);
            case "hiberfil": RequireThisWindows(path); return Tool(path, "powercfg.exe", "/hibernate off", TimeSpan.FromMinutes(1), ct, () => !File.Exists(path));
            case "winsxs": RequireThisWindows(path); return Tool(path, "Dism.exe", "/Online /Cleanup-Image /StartComponentCleanup /Quiet /NoRestart", TimeSpan.FromHours(2), ct);
            default: throw new CleanException("protected");
        }
    }

    private static (long, int) Contents(string path, DateTime? before, Action<long> progress, CancellationToken ct)
    {
        if (!Directory.Exists(path)) return (0, 0);
        var d = new SafeDelete(path, progress, ct);
        d.Contents(before);
        return (d.Freed, d.Skipped);
    }

    private static (long, int) Tree(string path, Action<long> progress, CancellationToken ct)
    {
        if (!Directory.Exists(path)) return (0, 0);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.StartsWith(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) throw new CleanException("protected");
        using var rights = SafeDelete.BackupRights();
        var d = new SafeDelete(path, progress, ct);
        d.All();
        return (d.Freed, d.Skipped);
    }

    private static (long, int) AllRecycleBins(string path, Action<long> progress, CancellationToken ct)
    {
        long freed = 0;
        var skipped = 0;
        foreach (var bin in new DirectoryInfo(path).EnumerateDirectories("S-1-*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }).ToList())
        {
            var before = freed;
            var d = new SafeDelete(bin.FullName, f => progress(before + f), ct);
            d.Contents(null, "desktop.ini");
            freed += d.Freed;
            skipped += d.Skipped;
        }
        return (freed, skipped);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO { public int Size; public long Bytes; public long Items; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBinW(string root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBinW(IntPtr window, string root, uint flags);

    private static (long, int) OwnRecycleBin(string path)
    {
        var root = Path.GetPathRoot(path)!;
        (long Bytes, long Items) Now()
        {
            var i = new SHQUERYRBINFO { Size = Marshal.SizeOf<SHQUERYRBINFO>() };
            return SHQueryRecycleBinW(root, ref i) == 0 ? (i.Bytes, i.Items) : (0, 0);
        }
        var before = Now();
        if (before.Items == 0) return (0, 0);
        // No question, no window, no sound: MaxaScan has asked already. The shell wants a thread of its own kind.
        var hr = 0;
        var thread = new Thread(() => hr = SHEmptyRecycleBinW(IntPtr.Zero, root, 7));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        var after = Now();
        if (hr != 0 && after.Items >= before.Items) throw new CleanException("clean-failed");
        return (before.Bytes - after.Bytes, (int)after.Items);
    }

    /// <summary>Chromium keeps "lockfile" in its data folder while it runs, Firefox "parent.lock" in the profile.</summary>
    public static bool BrowserInUse(string cache)
    {
        var i = cache.IndexOf(@"\User Data\", StringComparison.OrdinalIgnoreCase);
        var file = i > 0 ? Path.Combine(cache[..i], "User Data", "lockfile") : Path.Combine(Path.GetDirectoryName(cache)!, "parent.lock");
        try
        {
            if (!File.Exists(file)) return false;
            using var s = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    private static DateTime LastChange(string dir)
    {
        var last = Directory.GetLastWriteTimeUtc(dir);
        try
        {
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = true, MaxRecursionDepth = 2 }))
                if (e.LastWriteTimeUtc > last) last = e.LastWriteTimeUtc;
        }
        catch (IOException) { }
        return last;
    }

    private static void RequireThisWindows(string path)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(windows), StringComparison.OrdinalIgnoreCase)) throw new CleanException("protected");
    }

    /// <summary>The tools of Windows do not say how much they freed: the free space before and after does.</summary>
    private static (long, int) Tool(string path, string exe, string arguments, TimeSpan limit, CancellationToken ct, Func<bool>? done = null)
    {
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        var before = drive.AvailableFreeSpace;
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), arguments) { UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi) ?? throw new CleanException("clean-failed");
        // Not killed when the program ends: DISM must not be stopped half way.
        if (!p.WaitForExitAsync(ct).Wait(limit)) throw new CleanException("clean-failed");
        const int restartNeeded = 3010;
        if (p.ExitCode is not (0 or restartNeeded) || done?.Invoke() == false) throw new CleanException("clean-failed");
        return (Math.Max(0, drive.AvailableFreeSpace - before), 0);
    }

    /// <summary>Stops services for a while; those that were running are started again whatever happens.</summary>
    private sealed class StoppedServices : IDisposable
    {
        private readonly List<string> _start = new();

        public StoppedServices(params string[] names)
        {
            try
            {
                foreach (var n in names)
                {
                    using var s = new ServiceController(n);
                    if (s.Status == ServiceControllerStatus.Stopped) continue;
                    _start.Add(n);
                    if (s.Status != ServiceControllerStatus.StopPending) s.Stop();
                    s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(45));
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException or System.ComponentModel.Win32Exception)
            {
                Dispose();
                throw new CleanException("update-running");
            }
        }

        public void Dispose()
        {
            foreach (var n in _start)
                try
                {
                    using var s = new ServiceController(n);
                    if (s.Status == ServiceControllerStatus.StopPending) s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    if (s.Status == ServiceControllerStatus.Stopped) s.Start();
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException or System.ComponentModel.Win32Exception) { }
            _start.Clear();
        }
    }

    // ---- the window has no administrator rights: the part that needs them runs in MaxaScan.Service.exe after Windows has asked ----

    private static readonly string[] Codes = ["", "clean-failed", "protected", "browser-open", "setup-running", "update-running", "cancelled"];

    public static string HelperExe => Path.Combine(AppContext.BaseDirectory, "MaxaScan.Service.exe");

    /// <summary>"--clean-now kind path [kind path …]": 0 – done, otherwise the number of the first error.</summary>
    public static int HelperMain(string[] pairs)
    {
        var code = 0;
        for (var i = 0; i + 1 < pairs.Length; i += 2)
        {
            try { Run(new CleanTarget { Kind = pairs[i], Path = pairs[i + 1] }, false, _ => { }, default); }
            catch (CleanException ex) { if (code == 0) code = Math.Max(1, Array.IndexOf(Codes, ex.Message)); }
            catch (Exception) { if (code == 0) code = 1; }
        }
        return code;
    }

    /// <summary>Runs the targets with administrator rights (Windows asks once). Returns the freed space.</summary>
    public static long RunElevated(List<CleanTarget> targets, CancellationToken ct)
    {
        foreach (var t in targets) if (!Advisor.Of(t.Path).CanClean) throw new CleanException("protected");
        if (!File.Exists(HelperExe)) throw new CleanException("clean-failed");
        var drives = targets.Select(t => Path.GetPathRoot(t.Path)!).Distinct(StringComparer.OrdinalIgnoreCase).Select(r => new DriveInfo(r)).ToList();
        var before = drives.Sum(d => d.AvailableFreeSpace);
        var psi = new ProcessStartInfo(HelperExe) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        psi.ArgumentList.Add("--clean-now");
        foreach (var t in targets) { psi.ArgumentList.Add(t.Kind); psi.ArgumentList.Add(t.Path); }
        Process? p;
        try { p = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception) { throw new CleanException("cancelled"); }
        if (p is null) throw new CleanException("clean-failed");
        using (p)
        {
            p.WaitForExitAsync(ct).GetAwaiter().GetResult();
            var freed = Math.Max(0, drives.Sum(d => d.AvailableFreeSpace) - before);
            if (p.ExitCode != 0 && freed == 0) throw new CleanException(p.ExitCode > 0 && p.ExitCode < Codes.Length ? Codes[p.ExitCode] : "clean-failed");
            return freed;
        }
    }
}

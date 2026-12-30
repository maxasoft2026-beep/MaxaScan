using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using MaxaScan.Core;
using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Remote;
using MaxaScan.Core.Update;

// MaxaScan service (server mode): scans the drives quietly at low priority, keeps them up to date from the
// change journal, watches the free space and answers paired laptops over the network.
//
//   MaxaScan.Service.exe --new-code [file]     a pairing code for one laptop (valid 3 days); with a file: written there too
//   MaxaScan.Service.exe --clients             the paired laptops
//   MaxaScan.Service.exe --remove-client <sha> forget a laptop
//   MaxaScan.Service.exe --install / --uninstall   register / remove the Windows service and the firewall rule
//   MaxaScan.Service.exe --data-info <file>    for the uninstaller: is there saved data, what is in quarantine
//   MaxaScan.Service.exe --clean [data] [quarantine]   for the uninstaller: logs and update files; also the data
//   MaxaScan.Service.exe --clean-now <kind> <path> …   the window's cleaning that needs administrator rights
//   MaxaScan.Service.exe --test-data <dir> [port]  run in a console with its own data folder (developer use)

var testIndex = Array.IndexOf(args, "--test-data");
var dataDir = AppPaths.ServiceDir;
IPAddress? bind = null;
int? port = null;
if (testIndex >= 0 && testIndex + 1 < args.Length)
{
    dataDir = Path.GetFullPath(args[testIndex + 1]);
    bind = IPAddress.Loopback;
    if (testIndex + 2 < args.Length && int.TryParse(args[testIndex + 2], out var p)) port = p;
}

if (args.Contains("--new-code"))
{
    var host = new ServerHost(dataDir, testIndex < 0);
    var code = host.NewCode();
    var i = Array.IndexOf(args, "--new-code");
    var text = $"{code}\r\n{string.Join(", ", ServerHost.LocalAddresses())}\r\n{host.Port}";
    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) File.WriteAllText(args[i + 1], text);
    Console.WriteLine(text);
    return 0;
}
if (args.Contains("--clients"))
{
    foreach (var c in new ServerHost(dataDir, testIndex < 0).Clients()) Console.WriteLine($"{c.Name}\t{c.Thumbprint}\t{c.PairedUtc:u}\t{c.LastSeenUtc:u}");
    return 0;
}
if (args.Contains("--remove-client"))
{
    var i = Array.IndexOf(args, "--remove-client");
    return i + 1 < args.Length && new ServerHost(dataDir, testIndex < 0).RemoveClient(args[i + 1]) ? 0 : 1;
}
if (Array.IndexOf(args, "--install") is var ii and >= 0) return ServiceSetup.Install(ii + 1 < args.Length ? args[ii + 1] : "server");
if (args.Contains("--uninstall")) return ServiceSetup.Uninstall();
if (args.Contains("--data-info"))
{
    // For the uninstaller: is there saved data (1/0), files in quarantine, their size in MB.
    var i = Array.IndexOf(args, "--data-info");
    var left = new MaxaScan.Core.Cleanup.Leftovers(MaxaScan.Core.Cleanup.Leftovers.AllDirs());
    var (count, size) = left.Quarantined();
    File.WriteAllText(args[i + 1], $"{(left.HasData() ? 1 : 0)}\r\n{count}\r\n{(size + (1 << 20) - 1) >> 20}\r\n");
    return 0;
}
if (args.Contains("--clean"))
{
    new MaxaScan.Core.Cleanup.Leftovers(MaxaScan.Core.Cleanup.Leftovers.AllDirs()).Remove(args.Contains("data"), args.Contains("quarantine"));
    return 0;
}

if (Array.IndexOf(args, "--clean-now") is var cn and >= 0) return MaxaScan.Core.Cleanup.Cleaner.HelperMain(args[(cn + 1)..]);

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "MaxaScan");
builder.Services.AddSingleton(new Options(dataDir, bind, port));
builder.Services.AddHostedService<Worker>();
builder.Build().Run();
return 0;

sealed record Options(string DataDir, IPAddress? Bind, int? Port);

sealed class ModeFile
{
    public string Mode { get; set; } = "server";
}

sealed class Worker(Options options, ILogger<Worker> logger) : BackgroundService
{
    [DllImport("kernel32.dll")] private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);
    private const uint PROCESS_MODE_BACKGROUND_BEGIN = 0x00100000;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Quiet: low CPU and disk priority for the whole service.
        try
        {
            using var me = Process.GetCurrentProcess();
            me.PriorityClass = ProcessPriorityClass.BelowNormal;
            SetPriorityClass(me.Handle, PROCESS_MODE_BACKGROUND_BEGIN);
        }
        catch { }
        Directory.CreateDirectory(options.DataDir);
        void Log(string m)
        {
            logger.LogInformation("{m}", m);
            try { File.AppendAllText(Path.Combine(options.DataDir, "service.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {m}\r\n"); } catch { }
        }
        // Mode from the installer: "normal" (window only – the service just keeps MaxaScan up to date),
        // "server" or "both" (scanning, warnings and answers to paired laptops).
        var mode = JsonStore.LoadOrNew<ModeFile>(Path.Combine(AppContext.BaseDirectory, "install.json")).Mode;
        var serving = mode != "normal";
        Log($"MaxaScan service {AppPaths.Version} started, mode {mode}");
        using var engine = new ScanEngine(options.DataDir, isServer: true, Log);
        var host = new ServerHost(options.DataDir, options.Bind is null);
        if (options.Port is { } p) SetPort(options.DataDir, p);
        var listen = serving ? new Listener(host, engine, Log, options.Bind).RunAsync(ct) : Task.CompletedTask;
        var started = DateTime.UtcNow;
        var healthy = false;
        var updater = new Updater(options.DataDir, "MaxaScan", Log);
        // The service updates only while no scan runs and no window is open; the installer restarts it within seconds.
        var updates = UpdateLoop(updater, () => Updater.WindowOpen() || engine.Cleaning || serving && engine.Volumes().Any(v => v.State == "scanning"), ct);
        while (!ct.IsCancellationRequested)
        {
            if (serving) try
            {
                var alerts = engine.Tick();
                foreach (var a in alerts) Log($"Low space on {a.Volume}: {a.Free / (1L << 30)} GB free");
            }
            catch (Exception ex) { Log("tick: " + ex.Message); }
            // The new version started well: the update helper waits for this mark before it gives up the old one.
            if (!healthy && DateTime.UtcNow - started >= Updater.HealthyAfter)
            {
                healthy = true;
                Updater.MarkHealthy(options.DataDir);
            }
            try { await Task.Delay(Updater.ServiceStep(healthy, serving && engine.Volumes().Any(v => v.State == "scanning")), ct); }
            catch (OperationCanceledException) { }
        }
        await listen;
        await updates;
        Log("MaxaScan service stopped");
    }

    /// <summary>
    /// Two minutes after the start and then once a day (about 24 hours) one check on the network, or when the window
    /// asks for it. A downloaded version waits; every minute it is looked at, on this computer only, whether it may go in.
    /// </summary>
    private static async Task UpdateLoop(Updater updater, Func<bool> inUse, CancellationToken ct)
    {
        using var checkNow = CreateCheckNowEvent();
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), ct);
            while (!ct.IsCancellationRequested)
            {
                await updater.CheckAndApplyAsync(inUse, ct);
                var next = DateTime.UtcNow + Updater.NextCheck();
                var ticks = 0;
                while (DateTime.UtcNow < next)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    if (checkNow?.WaitOne(0) == true) break;
                    if (++ticks % 12 == 0) await updater.ApplyReadyAsync(inUse, ct);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>The window runs without administrator rights: signed-in users may only set this event, nothing more.</summary>
    private static EventWaitHandle? CreateCheckNowEvent()
    {
        try
        {
            var security = new System.Security.AccessControl.EventWaitHandleSecurity();
            void Allow(System.Security.Principal.WellKnownSidType who, System.Security.AccessControl.EventWaitHandleRights rights) =>
                security.AddAccessRule(new System.Security.AccessControl.EventWaitHandleAccessRule(
                    new System.Security.Principal.SecurityIdentifier(who, null), rights, System.Security.AccessControl.AccessControlType.Allow));
            Allow(System.Security.Principal.WellKnownSidType.LocalSystemSid, System.Security.AccessControl.EventWaitHandleRights.FullControl);
            Allow(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, System.Security.AccessControl.EventWaitHandleRights.FullControl);
            Allow(System.Security.Principal.WellKnownSidType.AuthenticatedUserSid,
                System.Security.AccessControl.EventWaitHandleRights.Modify | System.Security.AccessControl.EventWaitHandleRights.Synchronize);
            return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, Updater.CheckNowEvent, out _, security);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { return null; }
    }

    private static void SetPort(string dir, int port)
    {
        var file = Path.Combine(dir, "remote.json");
        var c = JsonStore.LoadOrNew<RemoteConfig>(file);
        c.Port = port;
        JsonStore.Save(file, c);
    }
}

static class ServiceSetup
{
    private static int Run(string exe, string arguments)
    {
        var psi = new ProcessStartInfo(exe, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        Console.Write(p.StandardOutput.ReadToEnd());
        p.WaitForExit();
        return p.ExitCode;
    }

    public static int Install(string mode)
    {
        var exe = Environment.ProcessPath!;
        Run("sc.exe", "stop MaxaScan");
        Run("sc.exe", "delete MaxaScan");
        var rc = Run("sc.exe", $"create MaxaScan binPath= \"\\\"{exe}\\\"\" start= delayed-auto DisplayName= \"MaxaScan\"");
        Run("sc.exe", "description MaxaScan \"MaxaScan – disk space scan and warnings (server mode)\"");
        Run("sc.exe", "failure MaxaScan reset= 86400 actions= restart/60000/restart/60000/restart/300000");
        Run("netsh", "advfirewall firewall delete rule name=\"MaxaScan\"");
        // The network door is opened only on a server (local network and VPN addresses only).
        if (mode != "normal") Run("netsh", $"advfirewall firewall add rule name=\"MaxaScan\" dir=in action=allow protocol=TCP localport={AppPaths.DefaultPort} remoteip={NetworkRules.FirewallRemoteIps} program=\"{exe}\"");
        Run("sc.exe", "start MaxaScan");
        return rc;
    }

    public static int Uninstall()
    {
        Run("sc.exe", "stop MaxaScan");
        WaitStopped();
        var rc = Run("sc.exe", "delete MaxaScan");
        Run("netsh", "advfirewall firewall delete rule name=\"MaxaScan\"");
        // The service's name in the Windows event log (made by .NET at the first start).
        foreach (var source in new[] { "MaxaScan", "MaxaScan.Service" })
            try { Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(@"SYSTEM\CurrentControlSet\Services\EventLog\Application\" + source, false); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        return rc;
    }

    /// <summary>The service may be in the middle of a scan: up to 20 seconds to stop by itself, then by force (only this copy).</summary>
    private static void WaitStopped()
    {
        var me = Environment.ProcessId;
        for (var i = 0; i <= 40; i++)
        {
            var running = Process.GetProcessesByName("MaxaScan.Service").Where(p =>
            {
                try { return p.Id != me && string.Equals(p.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
            }).ToList();
            if (running.Count == 0) return;
            if (i == 40) foreach (var p in running) try { p.Kill(); p.WaitForExit(5000); } catch { }
            else Thread.Sleep(500);
        }
    }
}

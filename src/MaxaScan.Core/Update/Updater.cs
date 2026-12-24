using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using MaxaScan.Core.Infrastructure;

namespace MaxaScan.Core.Update;

/// <summary>
/// Quiet automatic update (rule of 21.12.2026): at its start and once a day the service reads the common file with the
/// versions of all Maxa Soft programs on maxasoft.app. A newer MaxaScan is downloaded, checked (SHA-256 and the
/// Certum signature of Maxa Soft) and installed without any window while the program is not in use. A helper
/// script waits for the new version to report that it started well; if it does not, it installs the previous one again.
/// </summary>
public sealed class Updater
{
    public static string VersionsUrl => Environment.GetEnvironmentVariable("MAXASCAN_VERSIONS_URL") is { Length: > 0 } u ? u : "https://maxasoft.app/versions.json";
    /// <summary>Who must have signed the installer (Certum Open Source certificate of Maxa Soft).</summary>
    public const string SignerSubject = "OGNYAN GEORGIEV ZDRAVKOV";
    public const string WindowOpenMutex = @"Global\MaxaScan.WindowOpen";
    /// <summary>Set by the window ("Check for updates"): the service looks for a new version now.</summary>
    public const string CheckNowEvent = @"Global\MaxaScan.CheckNow";

    /// <summary>A service that has run this long started well and says so.</summary>
    public static readonly TimeSpan HealthyAfter = TimeSpan.FromSeconds(60);
    /// <summary>How long the update helper waits for that word before it installs the previous version again.</summary>
    public static readonly TimeSpan WaitForHealthy = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Pause between two steps of the service. Short until it has said that it started well: until 0.2.2 a computer in
    /// Normal mode slept 10 minutes first, and the helper took back every update after 3.
    /// </summary>
    public static TimeSpan ServiceStep(bool healthy, bool scanning) =>
        !healthy ? TimeSpan.FromSeconds(20) : TimeSpan.FromMinutes(scanning ? 1 : 10);

    private readonly string _dataDir;
    private readonly string _app;
    private readonly Action<string>? _log;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    public Updater(string dataDir, string app, Action<string>? log = null)
    {
        _dataDir = dataDir;
        _app = app;
        _log = log;
    }

    private string UpdateDir => Path.Combine(_dataDir, "update");

    public sealed class Entry
    {
        public string Version { get; set; } = "";
        public string Url { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public long Size { get; set; }
    }

    /// <summary>
    /// Reads the versions file: {"apps": {"MaxaScan": {"version": "0.1.1", "url": "...", "sha256": "...", "size": 123}}}.
    /// Null when there is no newer version or the file cannot be read (then nothing happens, quietly).
    /// </summary>
    public async Task<Entry?> CheckAsync(CancellationToken ct = default) => (await ReadAsync(ct)).Entry;

    /// <summary>By hand from the window: was the site read, and is there a newer version. Downloads nothing.</summary>
    public Task<(bool Ok, Entry? Entry)> LookAsync(CancellationToken ct = default) => ReadAsync(ct);

    public static Entry? Parse(JsonDocument doc, string app, string current)
    {
        if (!doc.RootElement.TryGetProperty("apps", out var apps) || !apps.TryGetProperty(app, out var e)) return null;
        var entry = e.Deserialize<Entry>(JsonStore.Options);
        if (entry is null || !IsNewer(entry.Version, current)) return null;
        return entry.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? entry : null;
    }

    /// <summary>What is kept between two checks: the last answer of the site and the version tried last.</summary>
    public sealed class State
    {
        public string Url { get; set; } = "";
        public string ETag { get; set; } = "";
        public string Body { get; set; } = "";
        public string TriedVersion { get; set; } = "";
        public DateTime TriedUtc { get; set; }
    }

    private string StateFile => Path.Combine(UpdateDir, "check.json");

    private State LoadState()
    {
        try { return JsonStore.LoadOrNew<State>(StateFile); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new State(); }
    }

    /// <summary>
    /// One small request: only the name and the version of the program are sent, and the file comes back only
    /// when it has changed since the last time. Ok is false when the site could not be read.
    /// </summary>
    private async Task<(bool Ok, Entry? Entry)> ReadAsync(CancellationToken ct)
    {
        try
        {
            var state = LoadState();
            var known = state.Url == VersionsUrl && state.Body.Length > 0 && state.ETag.Length > 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, VersionsUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", $"{_app}/{AppPaths.Version}");
            if (known) request.Headers.TryAddWithoutValidation("If-None-Match", state.ETag);
            using var response = await Http.SendAsync(request, ct);
            string body;
            if (known && response.StatusCode == System.Net.HttpStatusCode.NotModified) body = state.Body;
            else
            {
                response.EnsureSuccessStatusCode();
                body = await response.Content.ReadAsStringAsync(ct);
            }
            using var doc = JsonDocument.Parse(body);
            var entry = Parse(doc, _app, AppPaths.Version);
            if (body != state.Body || state.Url != VersionsUrl)
            {
                state.Url = VersionsUrl;
                state.ETag = response.Headers.TryGetValues("ETag", out var tags) ? tags.FirstOrDefault() ?? "" : "";
                state.Body = body;
                JsonStore.Save(StateFile, state);
            }
            return (true, entry);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or IOException or UnauthorizedAccessException
                                   || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log?.Invoke("update check: " + ex.Message);
            return (false, null);
        }
    }

    /// <summary>Time to the next check: a day, a little earlier or later, so that computers do not ask all at once.</summary>
    public static TimeSpan NextCheck() => TimeSpan.FromHours(24) + TimeSpan.FromMinutes(Random.Shared.Next(-120, 121));

    /// <summary>
    /// A version that was installed but is not the one running did not start well and was taken back.
    /// It is not tried again by itself for a week (otherwise: install, go back, install… without end).
    /// </summary>
    public static bool TriedRecently(State state, string version, DateTime nowUtc) =>
        state.TriedVersion == version && nowUtc - state.TriedUtc < TimeSpan.FromDays(7);

    private (string File, Entry Entry)? _ready;

    /// <summary>Installs a downloaded version that waited until MaxaScan is not in use. Asks nothing on the network.</summary>
    public async Task<bool> ApplyReadyAsync(Func<bool> inUse, CancellationToken ct = default)
    {
        if (_ready is null || inUse() || !await _one.WaitAsync(0, ct)) return false;
        try
        {
            if (_ready is not { } ready) return false;
            _ready = null;
            if (!Accepted(ready.File, ready.Entry)) return false;
            Apply(ready.File, ready.Entry.Version);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log?.Invoke("update: " + ex.Message); return false; }
        finally { _one.Release(); }
    }

    public static bool IsNewer(string candidate, string current) =>
        Version.TryParse(candidate, out var a) && Version.TryParse(current, out var b) && a > b;

    /// <summary>Is the window open on this computer (someone uses MaxaScan now)?</summary>
    public static bool WindowOpen()
    {
        try { if (Mutex.TryOpenExisting(WindowOpenMutex, out var m)) { m.Dispose(); return true; } }
        catch (UnauthorizedAccessException) { return true; }
        return false;
    }

    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>One check on the network; installs at once when <paramref name="inUse"/> says nobody uses MaxaScan.</summary>
    public async Task CheckAndApplyAsync(Func<bool> inUse, CancellationToken ct = default)
    {
        if (!await _one.WaitAsync(0, ct)) return;
        try
        {
            var (_, entry) = await ReadAsync(ct);
            if (entry is null) return;
            if (TriedRecently(LoadState(), entry.Version, DateTime.UtcNow))
            {
                _log?.Invoke($"Update {entry.Version} did not start well before – not tried again by itself for now");
                return;
            }
            var setup = await DownloadAsync(entry, ct);
            if (setup is null) return;
            if (inUse()) { _log?.Invoke($"Update {entry.Version} is ready, waits until MaxaScan is not in use"); _ready = (setup, entry); return; }
            _ready = null;
            Apply(setup, entry.Version);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log?.Invoke("update: " + ex.Message); }
        finally { _one.Release(); }
    }

    private async Task<string?> DownloadAsync(Entry entry, CancellationToken ct)
    {
        Directory.CreateDirectory(UpdateDir);
        var file = Path.Combine(UpdateDir, $"{_app}-Setup-{entry.Version}.exe");
        if (!File.Exists(file) || !Complete(file, entry))
        {
            var tmp = file + ".part";
            await using (var s = await Http.GetStreamAsync(entry.Url, ct))
            await using (var f = File.Create(tmp)) await s.CopyToAsync(f, ct);
            // Only a complete file gets the final name: an empty or cut one is never started.
            if (!Complete(tmp, entry)) { _log?.Invoke($"Update {entry.Version}: empty, cut or changed download – not installed"); File.Delete(tmp); return null; }
            File.Move(tmp, file, true);
            _log?.Invoke($"Update {entry.Version} downloaded and checked");
        }
        return Accepted(file, entry) ? file : null;
    }

    /// <summary>Not empty, the size and the SHA-256 of the versions file.</summary>
    public static bool Complete(string file, Entry entry)
    {
        var info = new FileInfo(file);
        return info.Exists && info.Length > 0 && (entry.Size <= 0 || info.Length == entry.Size) && HashMatches(file, entry.Sha256);
    }

    /// <summary>The last look right before the installer starts (an antivirus may have emptied the file meanwhile).</summary>
    private bool Accepted(string file, Entry entry)
    {
        var why = !File.Exists(file) ? "the file is gone" : !Complete(file, entry) ? "empty or changed file" : !SignedByMaxaSoft(file) ? "not signed by Maxa Soft" : null;
        if (why is null) return true;
        _log?.Invoke($"Update {entry.Version}: {why} – not installed");
        try { File.Delete(file); } catch (IOException) { }
        return false;
    }

    public static bool HashMatches(string file, string sha256)
    {
        using var s = File.OpenRead(file);
        return string.Equals(Convert.ToHexString(SHA256.HashData(s)), sha256.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Valid Authenticode signature (Windows checks it) by the Maxa Soft Certum certificate.</summary>
    public static bool SignedByMaxaSoft(string file)
    {
        if (!VerifyTrust(file)) return false;
        try
        {
#pragma warning disable SYSLIB0057
            var cert = X509Certificate.CreateFromSignedFile(file);
#pragma warning restore SYSLIB0057
            return cert.Subject.Contains(SignerSubject, StringComparison.OrdinalIgnoreCase);
        }
        catch (CryptographicException) { return false; }
    }

    /// <summary>
    /// Runs the installer quietly through a helper script that outlives this process. The script installs,
    /// waits up to 5 minutes for health-&lt;version&gt;.ok and otherwise installs the previous version again.
    /// </summary>
    public void Apply(string setup, string version)
    {
        var state = LoadState();
        state.TriedVersion = version;
        state.TriedUtc = DateTime.UtcNow;
        JsonStore.Save(StateFile, state);
        var previous = Directory.Exists(Path.Combine(UpdateDir, "installed"))
            ? Directory.GetFiles(Path.Combine(UpdateDir, "installed"), $"{_app}-Setup-*.exe").OrderByDescending(f => f).FirstOrDefault()
            : null;
        // The new setup replaces the kept copy, so the previous one is set aside first for a way back.
        if (previous is not null)
        {
            var keep = Path.Combine(UpdateDir, "rollback-setup.exe");
            File.Copy(previous, keep, true);
            previous = keep;
        }
        var mark = Path.Combine(_dataDir, $"health-{version}.ok");
        var log = Path.Combine(_dataDir, "update.log");
        var script = new StringBuilder();
        script.AppendLine("$ErrorActionPreference = 'Continue'");
        script.AppendLine($"$log = '{log.Replace("'", "''")}'");
        script.AppendLine("function L($m) { Add-Content -Path $log -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $m) }");
        script.AppendLine($"L 'Installing {version}'");
        script.AppendLine($"Remove-Item -LiteralPath '{mark.Replace("'", "''")}' -ErrorAction SilentlyContinue");
        script.AppendLine($"$p = Start-Process -FilePath '{setup.Replace("'", "''")}' -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOCANCEL','/UPDATE=1' -Wait -PassThru");
        script.AppendLine("L ('Installer exit code ' + $p.ExitCode)");
        script.AppendLine("$ok = $false");
        script.AppendLine($"for ($i = 0; $i -lt {(int)WaitForHealthy.TotalSeconds / 5}; $i++) {{ if (Test-Path -LiteralPath '{mark.Replace("'", "''")}') {{ $ok = $true; break }}; Start-Sleep -Seconds 5 }}");
        script.AppendLine($"if ($ok) {{ L 'Version {version} started well' }}");
        if (previous is not null)
        {
            script.AppendLine("else {");
            script.AppendLine($"  L 'Version {version} did not start - going back to the previous version'");
            script.AppendLine($"  Start-Process -FilePath '{previous.Replace("'", "''")}' -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOCANCEL','/UPDATE=1' -Wait");
            script.AppendLine("  L 'Previous version installed again'");
            script.AppendLine("}");
        }
        else script.AppendLine("else { L 'Version did not start and there is no previous installer to go back to' }");
        var ps1 = Path.Combine(UpdateDir, "apply-update.ps1");
        File.WriteAllText(ps1, script.ToString(), new UTF8Encoding(true));
        _log?.Invoke($"Installing update {version} quietly");
        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{ps1}\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
        });
    }

    public static void MarkHealthy(string dataDir)
    {
        try { File.WriteAllText(Path.Combine(dataDir, $"health-{AppPaths.Version}.ok"), DateTime.UtcNow.ToString("o")); } catch { }
    }

    // ---- WinVerifyTrust ----
    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public int cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile, pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public int cbStruct;
        public IntPtr pPolicyCallbackData, pSIPClientData;
        public int dwUIChoice, fdwRevocationChecks, dwUnionChoice;
        public IntPtr pFile;
        public int dwStateAction;
        public IntPtr hWVTStateData, pwszURLReference;
        public int dwProvFlags, dwUIContext;
        public IntPtr pSignatureSettings;
    }

    private static bool VerifyTrust(string file)
    {
        var fileInfo = new WINTRUST_FILE_INFO { cbStruct = Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = file };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,          // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1,       // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,
                dwProvFlags = 0x80,      // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data) == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(pFile);
        }
    }
}

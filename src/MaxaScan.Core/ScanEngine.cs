using System.Diagnostics;
using MaxaScan.Core.Analysis;
using MaxaScan.Core.Cleanup;
using MaxaScan.Core.Index;
using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Model;
using MaxaScan.Core.Monitoring;
using MaxaScan.Core.Scanning;
using Timer = System.Threading.Timer;

namespace MaxaScan.Core;

/// <summary>
/// Scans the drives of this computer and answers about them. Runs inside the window ("This computer")
/// and inside the service (server mode). Fast scan through $MFT when it can, otherwise an ordinary scan;
/// afterwards only the changes are read (USN journal).
/// </summary>
public sealed class ScanEngine : IScanSource, IDisposable
{
    private sealed class VolumeState
    {
        public VolumeInfo Info = new();
        public FileIndex? Index;
        /// <summary>The list of files while nobody looks at it: on the disk instead of in the memory.</summary>
        public FileStream? Parked;
        public DateTime UsedUtc = DateTime.MinValue;
        public DateTime SnapshotAt = DateTime.MinValue;
        public bool HasIndex => Index is not null || Parked is not null;
        public UsnUpdater? Updater;
        public OwnerResolver Owners = new();
        public Task? Running;
        public readonly object Lock = new();
        public int Probing;
        public DateTime ProbedUtc = DateTime.MinValue;
    }

    private readonly Dictionary<string, VolumeState> _volumes = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _dataDir;
    private readonly bool _isServer;
    private readonly Action<string>? _log;

    /// <summary>A list nobody has asked for this long goes to the disk.</summary>
    public static readonly TimeSpan ParkAfter = TimeSpan.FromMinutes(10);
    private readonly Timer _parking;
    private int _parkingNow;

    public SpaceMonitor Monitor { get; }
    public Quarantine Quarantine { get; }

    public ScanEngine(string dataDir, bool isServer, Action<string>? log = null)
    {
        _dataDir = dataDir;
        _isServer = isServer;
        _log = log;
        Directory.CreateDirectory(dataDir);
        Monitor = new SpaceMonitor(dataDir);
        Quarantine = new Quarantine(dataDir);
        _parking = new Timer(_ => ParkIdle(ParkAfter), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public string DisplayName => Environment.MachineName;
    public bool IsRemote => false;

    private string SettingsFile => Path.Combine(_dataDir, "settings.json");

    public ServerSettings Settings
    {
        get => JsonStore.LoadOrNew<ServerSettings>(SettingsFile);
        set => JsonStore.Save(SettingsFile, value);
    }

    private VolumeState StateOf(string id)
    {
        lock (_volumes)
        {
            if (!_volumes.TryGetValue(id, out var s))
            {
                _volumes[id] = s = new VolumeState();
                s.Info.Id = id;
                s.Info.Root = id.Length == 2 && id[1] == ':' ? id + "\\" : id;
            }
            return s;
        }
    }

    public List<VolumeInfo> Volumes()
    {
        var ids = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady) ids.Add(d.Name.TrimEnd('\\')); }
            catch (IOException) { }
        }
        ids.AddRange(Settings.ExtraFolders);
        // Mapped network drives belong to the signed-in user, so only the window has them (not the service).
        var network = _isServer ? [] : NetworkDrives.List();
        foreach (var (id, share) in network)
        {
            MarkNetwork(StateOf(id), share);
            ids.Add(id);
        }
        // The ones scanned before stay in the list; a network drive only while it is mapped.
        lock (_volumes) ids.AddRange(_volumes.Where(kv => kv.Value.Info.Network is null && !ids.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)).Select(kv => kv.Key));
        var result = new List<VolumeInfo>();
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var s = StateOf(id);
            var info = s.Info;
            if (info.Network is not null)
            {
                // A server that is off answers after many seconds: asked in the background, the last answer is shown.
                StartProbe(s);
                result.Add(Clone(info));
                continue;
            }
            try
            {
                if (Native.GetDiskFreeSpaceExW(info.Root, out var freeToCaller, out var total, out _))
                {
                    info.Total = (long)total;
                    info.Free = (long)freeToCaller;
                }
                if (info.FileSystem.Length == 0) info.FileSystem = Native.FileSystemOf(info.Root);
                if (info.Label.Length == 0)
                {
                    info.Label = Native.LabelOf(info.Root);
                    if (Cleanup.CloudFolders.DescribeGoogleDrive(info.Root.TrimEnd('\\'), info.Label) is { } cloud)
                    {
                        info.Cloud = cloud.Provider;
                        info.CloudPlaces = cloud.Places;
                        info.CloudLocal = cloud.Places.FirstOrDefault(p => p.Kind == "drive")?.Path;
                    }
                }
            }
            catch { }
            result.Add(Clone(info));
        }
        return result;
    }

    private static void MarkNetwork(VolumeState s, string share)
    {
        lock (s.Lock)
        {
            if (string.Equals(s.Info.Network, share, StringComparison.OrdinalIgnoreCase)) return;
            // New here, or the letter points to another share now: what was known about the old one no longer holds.
            var id = s.Info.Id;
            s.Info = new VolumeInfo { Id = id, Root = id + "\\", Network = share, Label = share.Length > 0 ? NetworkDrives.NameOf(share) : "", Checking = true };
            s.Index = null;
            s.Parked?.Dispose();
            s.Parked = null;
            s.Updater?.Dispose();
            s.Updater = null;
            s.ProbedUtc = DateTime.MinValue;
        }
    }

    /// <summary>Asks a network drive for its space, at most every 25 seconds and never on the caller's thread.</summary>
    private void StartProbe(VolumeState s)
    {
        if (DateTime.UtcNow - s.ProbedUtc < TimeSpan.FromSeconds(25) || Interlocked.Exchange(ref s.Probing, 1) == 1) return;
        var info = s.Info;
        _ = Task.Factory.StartNew(() =>
        {
            try
            {
                // The letter first; a window running as administrator does not see it and uses the share itself.
                var roots = new List<string> { info.Id + "\\" };
                if (info.Network is { Length: > 0 } share) roots.Add(share + "\\");
                var online = false;
                foreach (var root in roots)
                {
                    if (!Native.GetDiskFreeSpaceExW(root, out var free, out var total, out _)) continue;
                    online = true;
                    info.Total = (long)total;
                    info.Free = (long)free;
                    lock (s.Lock) if (!s.HasIndex && s.Running is not { IsCompleted: false }) info.Root = root;
                    if (info.FileSystem.Length == 0) info.FileSystem = Native.FileSystemOf(root);
                    break;
                }
                info.Offline = !online;
            }
            catch (Exception ex) { _log?.Invoke($"{info.Id}: {ex.Message}"); }
            finally
            {
                info.Checking = false;
                s.ProbedUtc = DateTime.UtcNow;
                Interlocked.Exchange(ref s.Probing, 0);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private static VolumeInfo Clone(VolumeInfo v) => (VolumeInfo)typeof(VolumeInfo).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(v, null)!;

    public Task<SourceInfo> InfoAsync(CancellationToken ct = default) =>
        Task.FromResult(new SourceInfo { Version = AppPaths.Version, IsServer = _isServer, Volumes = Volumes() });

    /// <summary>Starts a scan (or returns the one that runs). Fast scan where possible.</summary>
    public Task ScanAsync(string volume, CancellationToken ct = default)
    {
        StateOf(volume).UsedUtc = DateTime.UtcNow;
        return StartScan(volume, ct);
    }

    private Task StartScan(string volume, CancellationToken ct = default)
    {
        var s = StateOf(volume);
        lock (s.Lock)
        {
            if (s.Running is { IsCompleted: false }) return s.Running;
            s.Info.State = "scanning";
            s.Info.Progress = 0;
            s.Info.Error = null;
            s.Running = Task.Factory.StartNew(() => QuietThread.Run(_isServer, () => DoScan(s, ct)), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return s.Running;
        }
    }

    private void DoScan(VolumeState s, CancellationToken ct)
    {
        var old = Thread.CurrentThread.Priority;
        Thread.CurrentThread.Priority = _isServer ? ThreadPriority.Lowest : ThreadPriority.BelowNormal;
        try
        {
            var root = s.Info.Root;
            FileIndex index;
            UsnUpdater? updater = null;
            var network = s.Info.Network is not null;
            if (network && !Directory.Exists(root)) throw new IOException("network-offline");
            var letter = !network && root.Length >= 2 && root[1] == ':' ? root[0] : '\0';
            if (letter != '\0' && MftScanner.CanUse(letter, out _))
            {
                try
                {
                    var mft = new MftScanner(letter);
                    try { updater = new UsnUpdater(mft); } catch (Exception ex) { _log?.Invoke($"{root}: no change journal ({ex.Message})"); }
                    index = mft.Scan(p => s.Info.Progress = p, ct);
                    if (updater is null) mft.Dispose();
                    // Safety net: the fast scan must roughly match the used space Windows reports; otherwise the ordinary scan.
                    if (Native.GetDiskFreeSpaceExW(root, out _, out var total, out var totalFree))
                    {
                        var used = (long)(total - totalFree);
                        if (used > (1L << 30) && (index.TotalAlloc < used * 0.5 || index.TotalAlloc > used * 1.5))
                            throw new InvalidDataException($"MFT total {index.TotalAlloc:N0} does not match used space {used:N0}");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log?.Invoke($"{root}: fast scan failed ({ex.Message}), ordinary scan");
                    updater?.Dispose();
                    updater = null;
                    index = WalkScanner.Scan(root, p => s.Info.Progress = p, ct, _isServer);
                }
            }
            else index = WalkScanner.Scan(root, p => s.Info.Progress = p, ct, _isServer);
            // The connection was lost on the way: half a scan must not look like a smaller drive.
            if (network && !Directory.Exists(root)) throw new IOException("network-offline");

            lock (s.Lock)
            {
                s.Updater?.Dispose();
                s.Parked?.Dispose();
                s.Parked = null;
                s.Index = index;
                s.Updater = updater;
                s.Owners = new OwnerResolver();
                s.Info.State = "ready";
                s.Info.Progress = 1;
                s.Info.Method = index.Method;
                s.Info.ScannedUtc = index.ScannedUtc;
                s.Info.Files = index.FileCount(0);
                s.Info.ScanSeconds = index.Duration.TotalSeconds;
            }
            _log?.Invoke($"{root}: {index.Method} scan, {index.Count:N0} entries in {index.Duration.TotalSeconds:F1} s");
            SaveSnapshot(s);
        }
        catch (OperationCanceledException)
        {
            s.Info.State = s.HasIndex ? "ready" : "none";
        }
        catch (Exception ex)
        {
            s.Info.State = "error";
            s.Info.Error = ex.Message;
            _log?.Invoke($"{s.Info.Root}: scan failed: {ex}");
        }
        finally
        {
            Thread.CurrentThread.Priority = old;
            MemoryRelease.AfterWork();
        }
    }

    /// <summary>Reads the changes since the last look (fast-scan drives); a full scan if the journal cannot tell.</summary>
    public void Refresh(string volume)
    {
        // Only for drives known already (the root of a share is not a drive of its own).
        VolumeState? s;
        lock (_volumes) if (!_volumes.TryGetValue(volume, out s)) return;
        if (s.Running is { IsCompleted: false }) return;
        int changed;
        lock (s.Lock)
        {
            if (!s.HasIndex || s.Updater is null) return;
            // On the disk: only what has changed is written down; it goes into the list when the list is needed.
            if (s.Index is null && !SnapshotDue(s.SnapshotAt, DateTime.Now))
            {
                var before = s.Updater.Pending;
                changed = Collect(s) ? 0 : -1;
                if (s.Updater.Pending > before) s.Info.ScannedUtc = DateTime.UtcNow;
            }
            else
            {
                changed = Loaded(s, used: false) is { } ix ? Catch(s, ix) : 0;
                if (changed == 0) s.SnapshotAt = DateTime.Now;   // nothing new: the last sizes still hold
            }
        }
        if (changed < 0) _ = StartScan(volume);
        else if (changed > 0) SaveSnapshot(s);
    }

    private bool Collect(VolumeState s)
    {
        try { return s.Updater!.Collect(); }
        catch (Exception ex) { _log?.Invoke($"{s.Info.Id}: change journal: {ex.Message}"); return false; }
    }

    /// <summary>Brings the list up to date from the journal. Number of changed files, -1: a full scan is needed.</summary>
    private int Catch(VolumeState s, FileIndex ix)
    {
        if (!Collect(s)) return -1;
        int changed;
        try { changed = s.Updater!.ApplyTo(ix); }
        catch (Exception ex) { _log?.Invoke($"{s.Info.Id}: change journal: {ex.Message}"); return -1; }
        s.Info.ScannedUtc = ix.ScannedUtc;
        s.Info.Files = ix.FileCount(0);
        return changed;
    }

    /// <summary>
    /// "Grew since yesterday" needs the folder sizes of every day, also when nobody looks: the list is taken from the disk
    /// for it every 6 hours and once more just before midnight.
    /// </summary>
    internal static bool SnapshotDue(DateTime last, DateTime now)
    {
        var late = now.Date.AddHours(23).AddMinutes(35);
        return now - last >= TimeSpan.FromHours(6) || now >= late && last < late;
    }

    // ---- the list of files: in the memory while it is used, otherwise on the disk ----

    private string ParkFile(VolumeState s) => Path.Combine(_dataDir, $"index-{SafeId(s.Info.Id)}.tmp");

    /// <summary>The list of a drive, read back from the disk if it is there. Call with the lock of the drive held.</summary>
    private FileIndex? Loaded(VolumeState s, bool used = true)
    {
        if (used) s.UsedUtc = DateTime.UtcNow;
        if (s.Index is not null || s.Parked is not { } file) return s.Index;
        try
        {
            file.Position = 0;
            s.Index = FileIndex.Load(file);
            // What changed while it was on the disk (the window shows the state of its last scan, as before).
            if (_isServer && used && s.Updater is not null && Catch(s, s.Index) < 0) _ = StartScan(s.Info.Id);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Lost: the drive is scanned again.
            _log?.Invoke($"{s.Info.Id}: the list could not be read back ({ex.Message})");
            s.Index = null;
            s.Info.State = "none";
            s.Info.ScannedUtc = null;
        }
        file.Dispose();
        s.Parked = null;
        return s.Index;
    }

    /// <summary>Puts the lists that nobody has asked for lately on the disk and gives their memory back to Windows.</summary>
    internal int ParkIdle(TimeSpan idle)
    {
        if (Interlocked.Exchange(ref _parkingNow, 1) == 1) return 0;
        var parked = 0;
        try
        {
            List<VolumeState> all;
            lock (_volumes) all = _volumes.Values.ToList();
            foreach (var s in all)
            {
                if (!System.Threading.Monitor.TryEnter(s.Lock)) continue;
                try
                {
                    if (s.Index is null || s.Running is { IsCompleted: false } || DateTime.UtcNow - s.UsedUtc < idle) continue;
                    if (Park(s)) parked++;
                }
                finally { System.Threading.Monitor.Exit(s.Lock); }
            }
        }
        finally { Interlocked.Exchange(ref _parkingNow, 0); }
        if (parked > 0) MemoryRelease.AfterWork();
        return parked;
    }

    private bool Park(VolumeState s)
    {
        FileStream? file = null;
        try
        {
            // Not on a drive that is nearly full: then the list stays in the memory.
            if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_dataDir))!).AvailableFreeSpace < 2L << 30) return false;
            // The names of everybody's files: nobody else can open it, and Windows deletes it as soon as MaxaScan ends.
            var security = new System.Security.AccessControl.FileSecurity();
            security.SetAccessRuleProtection(true, false);
            using (var me = System.Security.Principal.WindowsIdentity.GetCurrent())
                foreach (var who in new[] { me.User!, new(System.Security.Principal.WellKnownSidType.LocalSystemSid, null), new(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null) })
                    security.AddAccessRule(new(who, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            var path = ParkFile(s);
            File.Delete(path);
            file = new FileInfo(path).Create(FileMode.CreateNew, System.Security.AccessControl.FileSystemRights.FullControl, FileShare.None, 1 << 16, FileOptions.DeleteOnClose, security);
            s.Index!.Save(file);
            file.Flush();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _log?.Invoke($"{s.Info.Id}: the list stays in the memory ({ex.Message})");
            file?.Dispose();
            s.UsedUtc = DateTime.UtcNow + TimeSpan.FromHours(1);
            return false;
        }
        s.Parked = file;
        s.Index = null;
        return true;
    }

    private T WithIndex<T>(string volume, Func<VolumeState, FileIndex, T> f, T empty)
    {
        var s = StateOf(volume);
        lock (s.Lock) return Loaded(s) is { } ix ? f(s, ix) : empty;
    }

    public Task<NodeDto?> ViewAsync(string volume, string path, int depth, double minFraction, CancellationToken ct = default) =>
        Task.Run(() => WithIndex(volume, (_, ix) => IndexQueries.View(ix, path, Math.Clamp(depth, 1, 6), Math.Clamp(minFraction, 0.0005, 0.2)), null), ct);

    public Task<List<SearchHit>> SearchAsync(SearchFilter filter, CancellationToken ct = default) => Task.Run(() =>
    {
        var vols = filter.Volume is { Length: > 0 } v ? new[] { v } : _volumes.Keys.ToArray();
        var all = new List<SearchHit>();
        foreach (var vol in vols)
            all.AddRange(WithIndex(vol, (s, ix) => IndexQueries.Search(ix, filter, ix.Method == "MFT" ? s.Owners : null, ct), new List<SearchHit>()));
        return (filter.Sort switch
        {
            "date" => all.OrderByDescending(h => h.Modified),
            "name" => all.OrderBy(h => h.Path),
            _ => all.OrderByDescending(h => h.Size),
        }).Take(filter.Limit).ToList();
    }, ct);

    public Task<List<OwnerUsage>> OwnersAsync(string volume, CancellationToken ct = default) =>
        Task.Run(() => WithIndex(volume, (s, ix) => ix.Method == "MFT" ? IndexQueries.Owners(ix, s.Owners) : new List<OwnerUsage>(), new List<OwnerUsage>()), ct);

    public Task<List<TypeUsage>> TypesAsync(string volume, string path, CancellationToken ct = default) =>
        Task.Run(() => WithIndex(volume, (_, ix) =>
        {
            var i = ix.Find(path);
            return i < 0 ? new List<TypeUsage>() : IndexQueries.Types(ix, i);
        }, new List<TypeUsage>()), ct);

    public Task<List<HiddenItem>> HiddenAsync(string volume, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var s = StateOf(volume);
            // Recycle bins, shadow copies and Windows' own files are on the server's side and cannot be seen from here.
            if (s.Info.Network is not null) return new List<HiddenItem>();
            List<HiddenItem> items;
            lock (s.Lock) items = HiddenSpace.Measure(Loaded(s), s.Info.Root);
            // Only what this list knows of: the window and the service each have their own quarantine.
            var root = s.Info.Root;
            var mine = Quarantine.Items().Where(q => string.Equals(Path.GetPathRoot(q.StoredPath), root, StringComparison.OrdinalIgnoreCase)).ToList();
            if (mine.Count > 0)
                items.Add(new HiddenItem { Kind = "quarantine", Path = Path.Combine(root, Quarantine.FolderName), Size = mine.Sum(q => q.Size), Targets = mine.Select(q => q.Id).ToList() });
            return items.OrderByDescending(i => i.Size).ToList();
        }, ct);

    public Task<Forecast> ForecastAsync(string volume, CancellationToken ct = default) => Task.FromResult(Monitor.Forecast(volume));

    public Task<List<AlertDto>> AlertsAsync(long sinceId, CancellationToken ct = default) => Task.FromResult(Monitor.AlertsSince(sinceId));

    public Task<DeleteResult> DeleteAsync(List<string> paths, string by, CancellationToken ct = default) => Task.Run(() =>
    {
        var warnings = paths.Select(p => (p, cloud: CloudFolders.CloudOf(p))).Where(x => x.cloud is not null).Select(x => $"{x.p} ({x.cloud})").ToList();
        var r = Quarantine.Delete(paths, by, Settings.QuarantineDays);
        r.CloudWarnings = warnings;
        foreach (var done in r.Done) RemoveFromIndex(done);
        foreach (var v in paths.Select(p => Path.GetPathRoot(p)?.TrimEnd('\\') ?? "").Distinct()) if (v.Length > 0) Refresh(v);
        return r;
    }, ct);

    // ---- cleaning ----

    private readonly Dictionary<string, CleanJob> _jobs = new();

    /// <summary>A cleaning runs now (the service does not update itself in the middle of it).</summary>
    public bool Cleaning { get { lock (_jobs) return _jobs.Values.Any(j => j.Running); } }

    public Task<CleanJob?> CleanStatusAsync(string id, CancellationToken ct = default)
    {
        lock (_jobs) return Task.FromResult(_jobs.GetValueOrDefault(id));
    }

    public Task<CleanJob> CleanAsync(List<CleanTarget> targets, string by, CancellationToken ct = default)
    {
        // Refused at once: what is not a place with a cleaning of its own. The rest is checked again before each step.
        if (targets.Count == 0 || targets.Any(t => t.Kind != "quarantine" && !Advisor.Of(t.Path).CanClean)) throw new CleanException("protected");
        var job = new CleanJob { Id = Guid.NewGuid().ToString("N") };
        lock (_jobs)
        {
            if (_jobs.Values.Any(j => j.Running)) throw new CleanException("clean-busy");
            foreach (var old in _jobs.Keys.SkipLast(20).ToList()) _jobs.Remove(old);
            _jobs[job.Id] = job;
        }
        _ = Task.Factory.StartNew(() => DoClean(job, targets, by), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return Task.FromResult(job);
    }

    private void DoClean(CleanJob job, List<CleanTarget> targets, string by)
    {
        void Try(string what, Func<(long Freed, int Skipped)> work)
        {
            var before = job.Freed;
            try
            {
                var (freed, skipped) = work();
                job.Freed = before + freed;
                job.Skipped += skipped;
                Quarantine.LogClean(what, freed, by);
                _log?.Invoke($"cleaned {what}: {freed:N0} bytes, {skipped} left, by {by}");
            }
            catch (Exception ex)
            {
                job.Error ??= ex is CleanException ? ex.Message : "clean-failed";
                _log?.Invoke($"cleaning {what}: {ex.Message}");
            }
        }
        try
        {
            var elevate = !Cleaner.IsElevated;
            var admin = new List<CleanTarget>();
            foreach (var t in targets)
            {
                job.Kind = t.Kind;
                var start = job.Freed;
                if (t.Kind == "quarantine") Try("quarantine " + t.Path, () => Quarantine.PurgeNow(t.Path, by, f => job.Freed = start + f));
                else if (elevate && Advisor.Of(t.Path).NeedsAdmin) admin.Add(t);
                else Try(t.Path, () => Cleaner.Run(t, _isServer, f => job.Freed = start + f, CancellationToken.None));
            }
            if (admin.Count > 0)
            {
                job.Kind = admin[0].Kind;
                Try(string.Join(", ", admin.Select(t => t.Path)), () => (Cleaner.RunElevated(admin, CancellationToken.None), 0));
            }
        }
        finally { job.Running = false; }
        // The tiles must show the freed space: from the journal, or with a new scan where there is none.
        foreach (var v in targets.Where(t => t.Path.Length > 2).Select(t => Path.GetPathRoot(t.Path)?.TrimEnd('\\') ?? "").Where(v => v.Length == 2).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            VolumeState? s;
            lock (_volumes) if (!_volumes.TryGetValue(v, out s) || !s.HasIndex) continue;
            if (s.Updater is not null) Refresh(v); else _ = ScanAsync(v);
        }
    }

    /// <summary>Takes a deleted file or folder (with everything in it) out of the index at once, without a new scan.</summary>
    private void RemoveFromIndex(string path)
    {
        // Not inside the lock of the list of drives: a list may have to be read from the disk first.
        List<VolumeState> all;
        lock (_volumes) all = _volumes.Values.ToList();
        foreach (var s in all)
            lock (s.Lock)
            {
                if (!path.StartsWith(s.Info.Root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || Loaded(s) is not { } ix) continue;
                var i = ix.Find(path);
                if (i <= 0) continue;
                var stack = new Stack<int>();
                stack.Push(i);
                while (stack.Count > 0)
                {
                    var k = stack.Pop();
                    for (var c = ix.FirstChild(k); c >= 0; c = ix.NextSibling(c)) stack.Push(c);
                    ix.MarkDeleted(k);
                }
                ix.Finish();
            }
    }

    public Task<List<QuarantineItem>> QuarantineAsync(CancellationToken ct = default) => Task.FromResult(Quarantine.Items());

    public Task<string> RestoreAsync(string id, string by, CancellationToken ct = default) => Task.Run(() =>
    {
        var target = Quarantine.Restore(id, by);
        Refresh(Path.GetPathRoot(target)!.TrimEnd('\\'));
        return target;
    }, ct);

    public Task<List<DeleteLogEntry>> DeleteLogAsync(CancellationToken ct = default) => Task.FromResult(Quarantine.LogEntries());

    public Task<ServerSettings> GetSettingsAsync(CancellationToken ct = default) => Task.FromResult(Settings);

    public Task SetSettingsAsync(ServerSettings settings, CancellationToken ct = default)
    {
        settings.ThresholdPercent = Math.Clamp(settings.ThresholdPercent, 1, 90);
        settings.QuarantineDays = Math.Clamp(settings.QuarantineDays, 1, 365);
        Settings = settings;
        return Task.CompletedTask;
    }

    // ---- "Grew since yesterday": folder sizes are kept once a day ----

    private string SnapshotDir => Path.Combine(_dataDir, "snapshots");

    private static string SafeId(string id) => string.Concat(id.Select(c => char.IsLetterOrDigit(c) ? c : '_'));

    private void SaveSnapshot(VolumeState s)
    {
        try
        {
            Dictionary<string, long> snap;
            lock (s.Lock)
            {
                if (s.Index is null) return;
                snap = IndexQueries.Snapshot(s.Index);
                s.SnapshotAt = DateTime.Now;
            }
            var file = Path.Combine(SnapshotDir, $"{SafeId(s.Info.Id)}-{DateTime.Now:yyyyMMdd}.json");
            JsonStore.Save(file, snap);
            // Keep 35 days.
            foreach (var f in Directory.GetFiles(SnapshotDir, SafeId(s.Info.Id) + "-*.json"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-35)) File.Delete(f);
        }
        catch (Exception ex) { _log?.Invoke("snapshot: " + ex.Message); }
    }

    public Task<GrowthReport> GrowthAsync(string volume, CancellationToken ct = default) => Task.Run(() =>
    {
        var report = new GrowthReport();
        var s = StateOf(volume);
        Dictionary<string, long> now;
        lock (s.Lock)
        {
            if (Loaded(s) is not { } ix) return report;
            now = IndexQueries.Snapshot(ix);
        }
        if (!Directory.Exists(SnapshotDir)) return report;
        var today = DateTime.Now.ToString("yyyyMMdd");
        var older = Directory.GetFiles(SnapshotDir, SafeId(volume) + "-*.json")
            .Where(f => !f.EndsWith(today + ".json", StringComparison.Ordinal)).OrderByDescending(f => f).FirstOrDefault();
        if (older is null) return report;
        var before = JsonStore.Load<Dictionary<string, long>>(older);
        if (before is null) return report;
        before = new Dictionary<string, long>(before, StringComparer.OrdinalIgnoreCase);
        report.SinceUtc = File.GetLastWriteTimeUtc(older);
        var root = s.Info.Root;
        report.TotalDelta = now.GetValueOrDefault(root) - before.GetValueOrDefault(root);
        var deltas = now.Select(kv => new GrowthItem { Path = kv.Key, Size = kv.Value, Delta = kv.Value - before.GetValueOrDefault(kv.Key) })
            .Where(g => g.Delta > (16L << 20) && !string.Equals(g.Path, root, StringComparison.OrdinalIgnoreCase)).ToList();
        // A folder is not listed when one of its subfolders explains most of its growth.
        var shown = deltas.Where(g => !deltas.Any(c => c.Path.Length > g.Path.Length
                && c.Path.StartsWith(g.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) && c.Delta >= g.Delta * 0.8))
            .OrderByDescending(g => g.Delta).Take(12).ToList();
        report.Items = shown;
        return report;
    }, ct);

    /// <summary>Service loop step: changes, daily rescan, space check, quarantine clean-up.</summary>
    public List<AlertDto> Tick()
    {
        // One scan at a time, so the server stays quiet; the others wait for the next step.
        var volumes = Volumes();
        var busy = volumes.Any(v => v.State == "scanning");
        foreach (var v in volumes)
        {
            // Cloud drives are not scanned by themselves (their files are in the cloud or mirrored on another drive).
            var exists = v.Cloud is null && (v.FileSystem.Length > 0 || Directory.Exists(v.Root));
            if (v.State is "none" or "error" && exists && !busy)
            {
                if (v.State == "error" && v.ScannedUtc is { } failed && DateTime.UtcNow - failed < TimeSpan.FromHours(1)) continue;
                _ = StartScan(v.Id);
                busy = true;
            }
            else if (v.State == "ready")
            {
                if (v.ScannedUtc is { } t && DateTime.UtcNow - t > TimeSpan.FromHours(24) && StateOf(v.Id).Updater is null)
                {
                    if (!busy) { _ = StartScan(v.Id); busy = true; }
                }
                else Refresh(v.Id);
            }
        }
        Quarantine.Purge();
        return Monitor.Check(Settings.ThresholdPercent);
    }

    public void Dispose()
    {
        _parking.Dispose();
        lock (_volumes)
            foreach (var s in _volumes.Values)
            {
                s.Updater?.Dispose();
                s.Parked?.Dispose();
            }
    }
}

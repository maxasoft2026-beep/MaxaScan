using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Model;

namespace MaxaScan.Core.Monitoring;

/// <summary>
/// Remembers the free space of every drive (one sample an hour, 60 days), forecasts when it will be full
/// and keeps a queue of warnings. The queue stays on disk, so a laptop that was switched off still gets
/// every warning later, with its date and time.
/// </summary>
public sealed class SpaceMonitor
{
    private readonly string _dir;
    private readonly object _lock = new();

    public SpaceMonitor(string dataDir) => _dir = dataDir;

    private DateTime _lastHistorySave = DateTime.MinValue;
    private string HistoryFile => Path.Combine(_dir, "space-history.json");
    private string AlertsFile => Path.Combine(_dir, "alerts.json");

    public sealed class Sample
    {
        public DateTime T { get; set; }
        public long Free { get; set; }
        public long Total { get; set; }
    }

    public sealed class History
    {
        public Dictionary<string, List<Sample>> Volumes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class AlertStore
    {
        public long NextId { get; set; } = 1;
        public List<AlertDto> Alerts { get; set; } = new();
        public Dictionary<string, DateTime> LastAlert { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, long> LastAlertFree { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Takes a sample of every fixed drive; raises a warning when the free space is under the threshold.</summary>
    public List<AlertDto> Check(int thresholdPercent, DateTime? now = null, IEnumerable<(string Id, long Free, long Total)>? drives = null)
    {
        var t = now ?? DateTime.UtcNow;
        var list = drives?.ToList() ?? FixedDrives();
        var raised = new List<AlertDto>();
        lock (_lock)
        {
            var h = JsonStore.LoadOrNew<History>(HistoryFile);
            var a = JsonStore.LoadOrNew<AlertStore>(AlertsFile);
            var historyChanged = false;
            foreach (var (id, free, total) in list)
            {
                if (!h.Volumes.TryGetValue(id, out var samples)) h.Volumes[id] = samples = new();
                if (samples.Count == 0 || t - samples[^1].T >= TimeSpan.FromMinutes(55)) { samples.Add(new Sample { T = t, Free = free, Total = total }); historyChanged = true; }
                else samples[^1] = new Sample { T = samples[^1].T, Free = free, Total = total };
                samples.RemoveAll(s => t - s.T > TimeSpan.FromDays(60));

                if (total <= 0 || free * 100.0 / total >= thresholdPercent) continue;
                // Once in 12 hours per drive, or sooner if it lost another 5% of its size since the last warning.
                var last = a.LastAlert.GetValueOrDefault(id, DateTime.MinValue);
                var lastFree = a.LastAlertFree.GetValueOrDefault(id, long.MaxValue);
                if (t - last < TimeSpan.FromHours(12) && lastFree - free < total / 20) continue;
                var f = ForecastOf(id, samples, free, total);
                var alert = new AlertDto
                {
                    Id = a.NextId++, TimeUtc = t, Machine = Environment.MachineName, Volume = id, Kind = "lowspace",
                    Free = free, Total = total, DaysLeft = f.DaysLeft, GrowthPerDay = f.GrowthPerDay, ThresholdPercent = thresholdPercent,
                };
                a.Alerts.Add(alert);
                a.LastAlert[id] = t;
                a.LastAlertFree[id] = free;
                raised.Add(alert);
            }
            if (a.Alerts.Count > 500) a.Alerts.RemoveRange(0, a.Alerts.Count - 500);
            // Written only when something changed (a new hourly sample, a warning), at most every 10 min otherwise:
            // writing every few seconds filled Windows' setup monitor log on the server (WinSetupMon, 18.12.2026).
            if (historyChanged || t - _lastHistorySave >= TimeSpan.FromMinutes(10))
            {
                JsonStore.Save(HistoryFile, h);
                _lastHistorySave = t;
            }
            if (raised.Count > 0) JsonStore.Save(AlertsFile, a);
        }
        return raised;
    }

    public List<AlertDto> AlertsSince(long id)
    {
        lock (_lock) return JsonStore.LoadOrNew<AlertStore>(AlertsFile).Alerts.Where(x => x.Id > id).ToList();
    }

    public Forecast Forecast(string volume)
    {
        lock (_lock)
        {
            var h = JsonStore.LoadOrNew<History>(HistoryFile);
            var samples = h.Volumes.GetValueOrDefault(volume) ?? new();
            var last = samples.LastOrDefault();
            return ForecastOf(volume, samples, last?.Free ?? 0, last?.Total ?? 0);
        }
    }

    /// <summary>
    /// Straight line through the free space of the last 7 days (least squares). Needs at least 6 hours of samples.
    /// </summary>
    public static Forecast ForecastOf(string volume, List<Sample> samples, long free, long total)
    {
        var f = new Forecast { Volume = volume, Free = free, Total = total };
        if (samples.Count < 3) return f;
        var end = samples[^1].T;
        var use = samples.Where(s => end - s.T <= TimeSpan.FromDays(7)).ToList();
        f.Samples = use.Count;
        if (use.Count < 3 || end - use[0].T < TimeSpan.FromHours(6)) return f;
        double n = use.Count, sx = 0, sy = 0, sxx = 0, sxy = 0;
        foreach (var s in use)
        {
            var x = (s.T - use[0].T).TotalDays;
            sx += x; sy += s.Free; sxx += x * x; sxy += x * s.Free;
        }
        var den = n * sxx - sx * sx;
        if (Math.Abs(den) < 1e-9) return f;
        var slope = (n * sxy - sx * sy) / den;     // free bytes per day (negative when filling up)
        f.GrowthPerDay = -slope;
        if (slope < -1) f.DaysLeft = free / -slope;
        return f;
    }

    public static List<(string Id, long Free, long Total)> FixedDrives()
    {
        var list = new List<(string, long, long)>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType == DriveType.Fixed && d.IsReady) list.Add((d.Name.TrimEnd('\\'), d.AvailableFreeSpace, d.TotalSize));
            }
            catch (IOException) { }
        }
        return list;
    }
}

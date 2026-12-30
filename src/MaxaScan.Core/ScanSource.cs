using MaxaScan.Core.Model;

namespace MaxaScan.Core;

/// <summary>A computer the window shows: this one (scanned in the window) or a server (over the network).</summary>
public interface IScanSource
{
    string DisplayName { get; }
    bool IsRemote { get; }
    Task<SourceInfo> InfoAsync(CancellationToken ct = default);
    Task ScanAsync(string volume, CancellationToken ct = default);
    Task<NodeDto?> ViewAsync(string volume, string path, int depth, double minFraction, CancellationToken ct = default);
    Task<List<SearchHit>> SearchAsync(SearchFilter filter, CancellationToken ct = default);
    Task<List<OwnerUsage>> OwnersAsync(string volume, CancellationToken ct = default);
    Task<List<TypeUsage>> TypesAsync(string volume, string path, CancellationToken ct = default);
    Task<GrowthReport> GrowthAsync(string volume, CancellationToken ct = default);
    Task<List<HiddenItem>> HiddenAsync(string volume, CancellationToken ct = default);
    Task<Forecast> ForecastAsync(string volume, CancellationToken ct = default);
    Task<List<AlertDto>> AlertsAsync(long sinceId, CancellationToken ct = default);
    Task<DeleteResult> DeleteAsync(List<string> paths, string by, CancellationToken ct = default);
    /// <summary>Starts a cleaning (for good, not through the quarantine); the answer comes at once, the work goes on.</summary>
    Task<CleanJob> CleanAsync(List<CleanTarget> targets, string by, CancellationToken ct = default);
    /// <summary>How a cleaning is going; null when it is not known (any more).</summary>
    Task<CleanJob?> CleanStatusAsync(string id, CancellationToken ct = default);
    Task<List<QuarantineItem>> QuarantineAsync(CancellationToken ct = default);
    Task<string> RestoreAsync(string id, string by, CancellationToken ct = default);
    Task<List<DeleteLogEntry>> DeleteLogAsync(CancellationToken ct = default);
    Task<ServerSettings> GetSettingsAsync(CancellationToken ct = default);
    Task SetSettingsAsync(ServerSettings settings, CancellationToken ct = default);
}

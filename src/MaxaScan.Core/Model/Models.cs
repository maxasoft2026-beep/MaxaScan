namespace MaxaScan.Core.Model;

// What the window sees of a computer – the same for this computer and for a server over the network.

public sealed class SourceInfo
{
    public string Machine { get; set; } = Environment.MachineName;
    public string Version { get; set; } = "";
    public bool IsServer { get; set; }
    public List<VolumeInfo> Volumes { get; set; } = new();
}

public sealed class VolumeInfo
{
    public string Id { get; set; } = "";          // "C:" or a folder path for network folders
    public string Root { get; set; } = "";
    public string Label { get; set; } = "";
    public string FileSystem { get; set; } = "";
    public long Total { get; set; }
    public long Free { get; set; }
    public DateTime? ScannedUtc { get; set; }
    public string Method { get; set; } = "";       // "MFT", "walk" or ""
    public long Files { get; set; }
    public string State { get; set; } = "none";    // none, scanning, ready, error
    public double Progress { get; set; }
    public string? Error { get; set; }
    /// <summary>A cloud drive (e.g. "Google Drive"): its files are in the cloud or mirrored elsewhere, not on this drive.</summary>
    public string? Cloud { get; set; }
    /// <summary>Where a mirrored cloud drive keeps the real files on this computer (e.g. E:\Google Drive).</summary>
    public string? CloudLocal { get; set; }
    /// <summary>Every place on this computer the cloud keeps in sync (its own folder and folders from elsewhere).</summary>
    public List<CloudPlace>? CloudPlaces { get; set; }
    public double ScanSeconds { get; set; }
    /// <summary>A mapped network drive: its share (\\server\share). Null for the computer's own drives.</summary>
    public string? Network { get; set; }
    /// <summary>The network drive did not answer the last time it was asked.</summary>
    public bool Offline { get; set; }
    /// <summary>The network drive has not answered yet (asked for the first time).</summary>
    public bool Checking { get; set; }
}

/// <summary>A folder on this computer that a cloud service keeps in sync.</summary>
public sealed class CloudPlace
{
    public string Title { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>"drive": the cloud's own folder (My Drive, mirrored); "folder": a folder from elsewhere on the computer.</summary>
    public string Kind { get; set; } = "folder";
}

public sealed class NodeDto
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public bool IsDir { get; set; }
    public int Files { get; set; }
    public DateTime Modified { get; set; }
    public int Category { get; set; }
    /// <summary>Several small entries shown as one tile.</summary>
    public bool IsOther { get; set; }
    public List<NodeDto>? Children { get; set; }
}

public sealed class SearchFilter
{
    public string? Text { get; set; }
    public List<string>? Extensions { get; set; }
    public long? MinSize { get; set; }
    public long? MaxSize { get; set; }
    public DateTime? ModifiedAfter { get; set; }
    public DateTime? ModifiedBefore { get; set; }
    public string? PathContains { get; set; }
    public string? Owner { get; set; }
    public int? Category { get; set; }
    public bool? Folders { get; set; }   // null: both, true: only folders, false: only files
    public string? Volume { get; set; }
    public int Limit { get; set; } = 500;
    /// <summary>"size" (default), "date", "name".</summary>
    public string? Sort { get; set; }
}

public sealed class SearchHit
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public DateTime Modified { get; set; }
    public bool IsDir { get; set; }
    public string? Owner { get; set; }
    public int Category { get; set; }
}

public sealed class OwnerUsage
{
    public string Owner { get; set; } = "";
    public long Size { get; set; }
    public long Files { get; set; }
    public Dictionary<int, long> ByCategory { get; set; } = new();
}

public sealed class TypeUsage
{
    public int Category { get; set; }
    public long Size { get; set; }
    public long Files { get; set; }
}

public sealed class GrowthItem
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public long Delta { get; set; }
}

public sealed class GrowthReport
{
    public DateTime? SinceUtc { get; set; }
    public long TotalDelta { get; set; }
    public List<GrowthItem> Items { get; set; } = new();
}

public sealed class HiddenItem
{
    public string Kind { get; set; } = "";     // a kind of Cleanup.Advisor
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Note { get; set; } = "";
    /// <summary>The places to clean when they are not simply <see cref="Path"/> (the caches of one browser).</summary>
    public List<string>? Targets { get; set; }
    /// <summary>What of the size the cleaning would take (temporary files: only the old ones). Null: all of it.</summary>
    public long? Cleanable { get; set; }
}

/// <summary>One place to clean: what it is and where. Checked again by the computer that cleans.</summary>
public sealed class CleanTarget
{
    public string Kind { get; set; } = "";
    public string Path { get; set; } = "";
}

/// <summary>A cleaning in progress; it may take minutes, so it is started and then asked about.</summary>
public sealed class CleanJob
{
    public string Id { get; set; } = "";
    public bool Running { get; set; } = true;
    public string Kind { get; set; } = "";
    public long Freed { get; set; }
    public int Skipped { get; set; }
    /// <summary>The first error, a key of the texts of the window („Err_…“).</summary>
    public string? Error { get; set; }
}

public sealed class Forecast
{
    public string Volume { get; set; } = "";
    public long Free { get; set; }
    public long Total { get; set; }
    /// <summary>Bytes per day (positive: the drive fills up).</summary>
    public double GrowthPerDay { get; set; }
    public double? DaysLeft { get; set; }
    public int Samples { get; set; }
}

public sealed class AlertDto
{
    public long Id { get; set; }
    public DateTime TimeUtc { get; set; }
    public string Machine { get; set; } = "";
    public string Volume { get; set; } = "";
    public string Kind { get; set; } = "lowspace";   // lowspace, version
    public long Free { get; set; }
    public long Total { get; set; }
    public double? DaysLeft { get; set; }
    public double GrowthPerDay { get; set; }
    public int ThresholdPercent { get; set; }
}

public sealed class QuarantineItem
{
    public string Id { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public string StoredPath { get; set; } = "";
    public long Size { get; set; }
    public bool IsDir { get; set; }
    public DateTime DeletedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public string By { get; set; } = "";
}

public sealed class DeleteLogEntry
{
    public DateTime TimeUtc { get; set; }
    public string Action { get; set; } = "";   // quarantine, restore, purge, clean
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string By { get; set; } = "";
    public string Machine { get; set; } = "";
}

public sealed class DeleteResult
{
    public List<string> Done { get; set; } = new();
    public List<string> Failed { get; set; } = new();
    public List<string> CloudWarnings { get; set; } = new();
    public string Message { get; set; } = "";
}

public sealed class ServerSettings
{
    public int ThresholdPercent { get; set; } = 10;
    public int QuarantineDays { get; set; } = 30;
    public List<string> ExtraFolders { get; set; } = new();
}

namespace MaxaScan.Core.Cleanup;

/// <summary>
/// Folders synchronised with a cloud (Google Drive, OneDrive, Dropbox): a file deleted there is deleted
/// in the cloud and on every other computer too, so the window warns before it is deleted.
/// </summary>
public static class CloudFolders
{
    public static string? CloudOf(string path)
    {
        var p = path.Replace('/', '\\');
        foreach (var (name, root) in KnownRoots())
            if (root.Length > 3 && p.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return name;
        if (p.Contains("\\Google Drive\\", StringComparison.OrdinalIgnoreCase) || p.Contains("\\Моят диск\\", StringComparison.OrdinalIgnoreCase)
            || p.Contains("\\My Drive\\", StringComparison.OrdinalIgnoreCase)) return "Google Drive";
        if (p.Contains("\\OneDrive", StringComparison.OrdinalIgnoreCase)) return "OneDrive";
        if (p.Contains("\\Dropbox\\", StringComparison.OrdinalIgnoreCase)) return "Dropbox";
        if (p.Contains("\\iCloudDrive\\", StringComparison.OrdinalIgnoreCase)) return "iCloud";
        return null;
    }

    /// <summary>
    /// A drive letter of a cloud service (Google Drive for desktop): (provider, folder with the real files or null).
    /// In mirror mode the drive holds only a shortcut "My Drive.lnk" to the mirrored folder; in stream mode
    /// the files are in the cloud and only a cache is on the disk.
    /// </summary>
    public static (string Provider, string? Local)? DescribeDrive(string root, string label)
    {
        if (DescribeGoogleDrive(root, label) is { } g)
            return (g.Provider, g.Places.FirstOrDefault(p => p.Kind == "drive")?.Path);
        return null;
    }

    /// <summary>
    /// The Google Drive drive letter with every place it keeps in sync on this computer, found by itself:
    /// first from Google Drive's own list (root_preference_sqlite.db of each user's DriveFS – My Drive when it is
    /// mirrored, and the computer's folders it backs up), then from the "My Drive.lnk" shortcut on the drive.
    /// </summary>
    public static (string Provider, List<Model.CloudPlace> Places)? DescribeGoogleDrive(string root, string label)
    {
        try
        {
            var r = root.Length == 2 ? root + "\\" : root;
            var places = GoogleDrivePlaces(r, out var mountedHere);
            if (mountedHere) return ("Google Drive", places);
            var lnk = new[] { "My Drive.lnk", "Моят диск.lnk" }.Select(n => Path.Combine(r, n)).FirstOrDefault(File.Exists);
            var hasDriveFs = Directory.Exists(Path.Combine(r, ".shortcut-targets-by-id"));
            var stream = new[] { "My Drive", "Моят диск" }.Any(n => Directory.Exists(Path.Combine(r, n)));
            if (lnk is null && !hasDriveFs && !label.Contains("Google Drive", StringComparison.OrdinalIgnoreCase)) return null;
            if (!hasDriveFs && lnk is null && !stream) return null;
            if (lnk is not null && ShortcutTarget(lnk) is { } target && !places.Any(p => SamePath(p.Path, target)))
                places.Insert(0, new Model.CloudPlace { Title = "Google Drive", Path = target, Kind = "drive" });
            return ("Google Drive", places);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The places from Google Drive's own settings, for every Windows user whose settings can be read
    /// (the window reads its own user's). mountedHere: Google Drive says this letter is its drive.
    /// </summary>
    public static List<Model.CloudPlace> GoogleDrivePlaces(string driveRoot, out bool mountedHere)
    {
        mountedHere = false;
        var result = new List<Model.CloudPlace>();
        foreach (var fs in DriveFsFolders())
        {
            var db = Path.Combine(fs, "root_preference_sqlite.db");
            if (!File.Exists(db)) continue;
            foreach (var row in Infrastructure.MiniSqlite.Query(db, "select name, last_mount_point from media"))
                if (string.Equals(row[0], "Google Drive", StringComparison.OrdinalIgnoreCase) && SamePath(row[1] ?? "", driveRoot))
                    mountedHere = true;
            // state 2 = in sync; is_my_drive: the mirrored My Drive, otherwise a folder of the computer.
            foreach (var row in Infrastructure.MiniSqlite.Query(db,
                "select title, last_seen_absolute_path, is_my_drive, state from roots order by is_my_drive desc, title"))
            {
                var path = row[1];
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) continue;
                if (result.Any(p => SamePath(p.Path, path))) continue;
                result.Add(new Model.CloudPlace
                {
                    Title = string.IsNullOrWhiteSpace(row[0]) ? Path.GetFileName(path.TrimEnd('\\')) : row[0]!,
                    Path = path,
                    Kind = row[2] == "1" ? "drive" : "folder",
                });
            }
        }
        return result;
    }

    /// <summary>%LOCALAPPDATA%\Google\DriveFS of the current user (Google Drive keeps its settings per user).</summary>
    private static IEnumerable<string> DriveFsFolders()
    {
        var own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "DriveFS");
        if (Directory.Exists(own)) yield return own;
    }

    /// <summary>The target of a .lnk file (through the Windows shell).</summary>
    public static string? ShortcutTarget(string lnk)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t is null) return null;
            dynamic shell = Activator.CreateInstance(t)!;
            var target = (string)shell.CreateShortcut(lnk).TargetPath;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch { return null; }
    }

    private static IEnumerable<(string, string)> KnownRoots()
    {
        foreach (var v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            if (Environment.GetEnvironmentVariable(v) is { Length: > 0 } p) yield return ("OneDrive", p);
        // Google Drive for desktop mounts a drive letter whose root holds "My Drive" / "Моят диск".
        foreach (var d in DriveInfo.GetDrives())
        {
            string? root = null;
            try
            {
                if (!d.IsReady) continue;
                if (Directory.Exists(Path.Combine(d.RootDirectory.FullName, "My Drive"))) root = Path.Combine(d.RootDirectory.FullName, "My Drive");
                else if (Directory.Exists(Path.Combine(d.RootDirectory.FullName, "Моят диск"))) root = Path.Combine(d.RootDirectory.FullName, "Моят диск");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (root is not null) yield return ("Google Drive", root);
        }
    }
}

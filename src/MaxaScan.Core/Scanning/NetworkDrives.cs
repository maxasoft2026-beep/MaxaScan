using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MaxaScan.Core.Scanning;

/// <summary>
/// Mapped network drives of the signed-in user: letter → share (\\server\share). Only the list is read here;
/// nothing touches the network, so a server that is switched off cannot hold the window up.
/// </summary>
public static class NetworkDrives
{
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern unsafe int WNetGetConnectionW(string localName, char* remoteName, ref int length);

    /// <summary>("Z:", "\\server\share"). The share is empty when Windows does not tell it.</summary>
    public static List<(string Id, string Share)> List()
    {
        var found = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Remembered mappings: also the ones without a connection now, and the only ones a window
        // running as administrator can see (Windows does not show it the letters of the ordinary user).
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey("Network");
            foreach (var letter in key?.GetSubKeyNames() ?? [])
            {
                if (letter.Length != 1 || !char.IsAsciiLetter(letter[0])) continue;
                using var sub = key!.OpenSubKey(letter);
                if (sub?.GetValue("RemotePath") is string share && share.StartsWith(@"\\")) found[letter.ToUpperInvariant() + ":"] = share.TrimEnd('\\');
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        foreach (var d in DriveInfo.GetDrives())
        {
            var id = d.Name.TrimEnd('\\').ToUpperInvariant();
            if (d.DriveType == DriveType.Network) found[id] = ShareOf(id) ?? found.GetValueOrDefault(id, "");
            else if (d.DriveType != DriveType.NoRootDirectory) found.Remove(id);   // the letter is a real drive now
        }
        return found.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    private static unsafe string? ShareOf(string id)
    {
        var length = 1024;
        var buffer = stackalloc char[length];
        if (WNetGetConnectionW(id, buffer, ref length) != 0) return null;
        var share = new string(buffer).TrimEnd('\\');
        return share.StartsWith(@"\\") ? share : null;
    }

    /// <summary>"\\server\share\sub" → "share\sub"; what people call the drive.</summary>
    public static string NameOf(string share)
    {
        var parts = share.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 ? string.Join('\\', parts[1..]) : share;
    }
}

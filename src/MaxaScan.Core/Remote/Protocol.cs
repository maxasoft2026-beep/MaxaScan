using System.Text;
using System.Text.Json;
using MaxaScan.Core.Infrastructure;

namespace MaxaScan.Core.Remote;

/// <summary>One JSON line per request and one per answer, over TLS between the laptop and the server.</summary>
public sealed class Request
{
    public string Command { get; set; } = "info";
    public JsonElement? Data { get; set; }
    /// <summary>pair: the laptop's name and its proof that it knows the code.</summary>
    public string? ComputerName { get; set; }
    public string? Proof { get; set; }
    /// <summary>Who asks (user name on the laptop), for the delete log.</summary>
    public string? User { get; set; }
    public string? Version { get; set; }
}

public sealed class Response
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public JsonElement? Data { get; set; }
    public string MachineName { get; set; } = "";
    public string Version { get; set; } = "";
    public string? Proof { get; set; }

    public static Response Of<T>(T value) => new() { Ok = true, Data = JsonSerializer.SerializeToElement(value, JsonStore.CompactOptions) };

    public T Get<T>() => Data is { } d ? d.Deserialize<T>(JsonStore.Options)! : default!;
}

/// <summary>One JSON object per line, with a size limit so a stranger cannot fill the memory.</summary>
public static class LineIO
{
    public const int MaxRequestBytes = 4 * 1024 * 1024;
    public const int MaxUnpairedRequestBytes = 64 * 1024;
    public const int MaxResponseBytes = 256 * 1024 * 1024;

    public static async Task WriteJsonAsync<T>(Stream stream, T value, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, JsonStore.CompactOptions) + "\n");
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    public static async Task<T?> ReadJsonAsync<T>(Stream stream, int maxBytes, CancellationToken ct) where T : class
    {
        var line = await ReadLineAsync(stream, maxBytes, ct);
        return line is null ? null : JsonSerializer.Deserialize<T>(line, JsonStore.Options);
    }

    public static async Task<string?> ReadLineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[65536];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct);
            if (read == 0) return buffer.Length == 0 ? null : throw new IOException("The connection was closed in the middle of a message.");
            var newline = Array.IndexOf(chunk, (byte)'\n', 0, read);
            var take = newline >= 0 ? newline : read;
            if (buffer.Length + take > maxBytes) throw new InvalidDataException("The message is too long.");
            buffer.Write(chunk, 0, take);
            if (newline >= 0) return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
    }
}

/// <summary>The server's pairing state (C:\ProgramData\MaxaScan\remote.json), read again on every use,
/// so the code made by the installer or by "MaxaScan.Service --new-code" is seen by the running service.</summary>
public sealed class RemoteConfig
{
    public int Port { get; set; } = AppPaths.DefaultPort;
    public List<PairedClient> Clients { get; set; } = new();
    public string? ProtectedCode { get; set; }
    public DateTime? CodeExpiresUtc { get; set; }
    public int WrongAttempts { get; set; }
}

public sealed class PairedClient
{
    public string Name { get; set; } = "";
    public string Thumbprint { get; set; } = "";
    public DateTime PairedUtc { get; set; }
    public DateTime? LastSeenUtc { get; set; }
}

/// <summary>A server this laptop watches (per user, %LOCALAPPDATA%\MaxaScan\servers.json).</summary>
public sealed class KnownServer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = AppPaths.DefaultPort;
    public string ServerThumbprint { get; set; } = "";
    public DateTime PairedUtc { get; set; }
    public long LastAlertId { get; set; }
}

public sealed class KnownServerList
{
    public List<KnownServer> Servers { get; set; } = new();
}

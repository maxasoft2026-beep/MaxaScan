using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Model;

namespace MaxaScan.Core.Remote;

/// <summary>A paired server, seen from the laptop: every question goes over TLS to its MaxaScan service.</summary>
public sealed class RemoteSource : IScanSource
{
    private readonly KnownServer _server;
    private readonly Func<X509Certificate2> _cert;

    public RemoteSource(KnownServer server, X509Certificate2 clientCert) : this(server, () => clientCert) { }

    /// <summary>The certificate is taken at the first question: trouble with it shows as an error of the server, which stays in the list.</summary>
    public RemoteSource(KnownServer server, Func<X509Certificate2> clientCert)
    {
        _server = server;
        _cert = clientCert;
    }

    public KnownServer Server => _server;
    public string DisplayName => _server.Name;
    public bool IsRemote => true;
    public string? LastVersion { get; private set; }

    private async Task<T> Call<T>(string command, object? data = null, int timeoutMs = 30000, CancellationToken ct = default)
    {
        var request = new Request
        {
            Command = command,
            Data = data is null ? null : JsonSerializer.SerializeToElement(data, JsonStore.CompactOptions),
            User = Environment.UserName,
            Version = AppPaths.Version,
        };
        var (response, _) = await ExchangeAsync(_server.Host, _server.Port, _cert(), _server.ServerThumbprint, request, timeoutMs, ct);
        LastVersion = response.Version;
        if (!response.Ok) throw new InvalidOperationException(response.Message);
        return response.Get<T>();
    }

    public Task<SourceInfo> InfoAsync(CancellationToken ct = default) => Call<SourceInfo>("info", null, 10000, ct);
    public Task ScanAsync(string volume, CancellationToken ct = default) => Call<bool>("scan", new { volume }, ct: ct);
    public Task<NodeDto?> ViewAsync(string volume, string path, int depth, double minFraction, CancellationToken ct = default) =>
        Call<NodeDto?>("view", new { volume, path, depth, minFraction }, ct: ct);
    public Task<List<SearchHit>> SearchAsync(SearchFilter filter, CancellationToken ct = default) => Call<List<SearchHit>>("search", filter, 60000, ct);
    public Task<List<OwnerUsage>> OwnersAsync(string volume, CancellationToken ct = default) => Call<List<OwnerUsage>>("owners", new { volume }, 120000, ct);
    public Task<List<TypeUsage>> TypesAsync(string volume, string path, CancellationToken ct = default) => Call<List<TypeUsage>>("types", new { volume, path }, ct: ct);
    public Task<GrowthReport> GrowthAsync(string volume, CancellationToken ct = default) => Call<GrowthReport>("growth", new { volume }, ct: ct);
    public Task<List<HiddenItem>> HiddenAsync(string volume, CancellationToken ct = default) => Call<List<HiddenItem>>("hidden", new { volume }, 60000, ct);
    public Task<Forecast> ForecastAsync(string volume, CancellationToken ct = default) => Call<Forecast>("forecast", new { volume }, ct: ct);
    public Task<List<AlertDto>> AlertsAsync(long sinceId, CancellationToken ct = default) => Call<List<AlertDto>>("alerts", new { sinceId }, 10000, ct);
    public Task<DeleteResult> DeleteAsync(List<string> paths, string by, CancellationToken ct = default) => Call<DeleteResult>("delete", new { paths }, 120000, ct);
    public Task<CleanJob> CleanAsync(List<CleanTarget> targets, string by, CancellationToken ct = default) => Call<CleanJob>("clean", new { targets }, 30000, ct);
    public Task<CleanJob?> CleanStatusAsync(string id, CancellationToken ct = default) => Call<CleanJob?>("clean-status", new { id }, 15000, ct);
    public Task<List<QuarantineItem>> QuarantineAsync(CancellationToken ct = default) => Call<List<QuarantineItem>>("quarantine", null, ct: ct);
    public Task<string> RestoreAsync(string id, string by, CancellationToken ct = default) => Call<string>("restore", new { id }, 120000, ct);
    public Task<List<DeleteLogEntry>> DeleteLogAsync(CancellationToken ct = default) => Call<List<DeleteLogEntry>>("deletelog", null, ct: ct);
    public Task<ServerSettings> GetSettingsAsync(CancellationToken ct = default) => Call<ServerSettings>("get-settings", null, ct: ct);
    public Task SetSettingsAsync(ServerSettings settings, CancellationToken ct = default) => Call<bool>("set-settings", settings, ct: ct);

    /// <summary>Pairs with a server that shows a code. Returns the server to remember.</summary>
    public static async Task<KnownServer> PairAsync(string host, int port, string code, X509Certificate2 clientCert, CancellationToken ct = default)
    {
        if (!Pairing.IsWellFormed(code)) throw new ArgumentException("bad-code-format");
        var clientThumb = Identity.Thumbprint(clientCert);
        string? serverThumb = null;
        var (response, seen) = await ExchangeAsync(host, port, clientCert, null, null, 15000, ct, thumb =>
        {
            serverThumb = thumb;
            return new Request { Command = "pair", ComputerName = Environment.MachineName, Proof = Pairing.Proof(code, "client", thumb, clientThumb) };
        });
        if (!response.Ok) throw new InvalidOperationException(response.Message);
        if (serverThumb is null || seen != serverThumb || !Pairing.ProofMatches(Pairing.Proof(code, "server", serverThumb, clientThumb), response.Proof))
            throw new InvalidOperationException("server-proof");
        return new KnownServer
        {
            Name = response.MachineName.Length > 0 ? response.MachineName : host,
            Host = host.Trim(), Port = port, ServerThumbprint = serverThumb, PairedUtc = DateTime.UtcNow,
        };
    }

    private static async Task<(Response, string)> ExchangeAsync(string host, int port, X509Certificate2 clientCert, string? expected,
        Request? request, int timeoutMs, CancellationToken ct, Func<string, Request>? build = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        var tcp = new TcpClient(AddressFamily.InterNetworkV6) { Client = { DualMode = true }, NoDelay = true };
        try
        {
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
            {
                connect.CancelAfter(Math.Min(timeoutMs, 8000));
                await tcp.ConnectAsync(host, port, connect.Token);
            }
            string? seen = null;
            await using var ssl = new SslStream(tcp.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "MaxaScan",
                ClientCertificates = new X509CertificateCollection { clientCert },
                LocalCertificateSelectionCallback = (_, _, _, _, _) => clientCert,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    seen = Identity.Thumbprint(cert);
                    return expected is null || string.Equals(seen, expected, StringComparison.OrdinalIgnoreCase);
                },
            }, timeout.Token);
            var toSend = build is not null ? build(seen!) : request!;
            await LineIO.WriteJsonAsync(ssl, toSend, timeout.Token);
            var response = await LineIO.ReadJsonAsync<Response>(ssl, LineIO.MaxResponseBytes, timeout.Token)
                           ?? throw new IOException("no-answer");
            return (response, seen!);
        }
        catch (AuthenticationException ex)
        {
            throw new IOException(expected is null ? "tls: " + ex.Message : "other-certificate", ex);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"timeout {host}:{port}");
        }
        finally { tcp.Dispose(); }
    }
}

/// <summary>The laptop's certificate and list of servers, per user.</summary>
public static class ClientStore
{
    public static string Directory { get; set; } = AppPaths.UserDir;
    public static string ServersFile => System.IO.Path.Combine(Directory, "servers.json");
    public static string CertificateFile => System.IO.Path.Combine(Directory, "client-identity.bin");

    public static string BackupFile => ServersFile + ".bak";

    private static readonly object CertLock = new();
    private static X509Certificate2? _cert;
    public static X509Certificate2 Certificate
    {
        get { lock (CertLock) return _cert ??= Identity.LoadOrCreate(CertificateFile, $"MaxaScan window {Environment.MachineName}", machineScope: false); }
    }

    /// <summary>
    /// The paired servers. A list that cannot be read is never taken for an empty one: it is tried again, then the
    /// second copy is used; if there is none, this throws (so nothing is saved over the real list).
    /// </summary>
    public static KnownServerList Load()
    {
        Exception? error = null;
        foreach (var file in new[] { ServersFile, BackupFile })
        {
            for (var i = 0; i < 4 && File.Exists(file); i++)
            {
                try
                {
                    using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (JsonSerializer.Deserialize<KnownServerList>(s, JsonStore.Options) is { } list) return list;
                    break;
                }
                catch (JsonException ex) { error = ex; break; }
                catch (FileNotFoundException) { break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex; Thread.Sleep(100); }
            }
        }
        return error is null ? new KnownServerList() : throw new IOException("servers.json: " + error.Message, error);
    }

    public static void Save(KnownServerList list)
    {
        JsonStore.Save(ServersFile, list);
        try { JsonStore.Save(BackupFile, list); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

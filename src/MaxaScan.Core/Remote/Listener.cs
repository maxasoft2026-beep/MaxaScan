using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Model;

namespace MaxaScan.Core.Remote;

/// <summary>
/// The server's network side: TLS connections from the local network and VPN only. An unknown laptop can do
/// nothing but pair; a paired one gets answers from the scan engine.
/// </summary>
public sealed class Listener
{
    private readonly ServerHost _host;
    private readonly ScanEngine _engine;
    private readonly Action<string>? _log;
    private readonly IPAddress? _bind;
    private readonly SemaphoreSlim _connections = new(16);

    public Listener(ServerHost host, ScanEngine engine, Action<string>? log = null, IPAddress? bind = null)
    {
        _host = host;
        _engine = engine;
        _log = log;
        _bind = bind;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpListener? listener = null;
            try
            {
                listener = new TcpListener(_bind ?? IPAddress.IPv6Any, _host.Port);
                if (_bind is null) listener.Server.DualMode = true;
                listener.Start();
                _log?.Invoke($"Listening on port {_host.Port}");
                while (!ct.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(ct);
                    _ = Task.Run(() => ServeAsync(client, ct), ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (SocketException ex)
            {
                _log?.Invoke($"Port {_host.Port}: {ex.Message}");
                try { await Task.Delay(15000, ct); } catch (OperationCanceledException) { }
            }
            finally { listener?.Stop(); }
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
            if (remote is null || !NetworkRules.IsAllowed(remote)) { _log?.Invoke($"Refused {remote}"); return; }
            if (!await _connections.WaitAsync(0, ct)) return;
            try
            {
                client.NoDelay = true;
                await using var ssl = new SslStream(client.GetStream(), false);
                using (var hs = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    hs.CancelAfter(TimeSpan.FromSeconds(10));
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = _host.Certificate,
                        ClientCertificateRequired = true,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                        RemoteCertificateValidationCallback = (_, cert, _, _) => cert is not null,
                    }, hs.Token);
                }
                if (ssl.RemoteCertificate is not { } cert) return;
                var thumb = Identity.Thumbprint(cert);
                var paired = _host.IsPaired(thumb, out var name);
                Request? request;
                using (var read = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    read.CancelAfter(TimeSpan.FromSeconds(paired ? 120 : 15));
                    request = await LineIO.ReadJsonAsync<Request>(ssl, paired ? LineIO.MaxRequestBytes : LineIO.MaxUnpairedRequestBytes, read.Token);
                }
                if (request is null) return;
                Response response;
                if (request.Command == "pair")
                {
                    var (ok, message, proof) = _host.TryPair(thumb, request.ComputerName, request.Proof);
                    response = new Response { Ok = ok, Message = message, Proof = proof };
                    _log?.Invoke($"Pairing from {remote} ({request.ComputerName}): {message}");
                }
                else if (!paired) response = new Response { Message = "not-paired" };
                else
                {
                    _host.Touch(thumb);
                    var who = $"{request.User ?? "?"} @ {name}";
                    try { response = await Dispatcher.HandleAsync(_engine, request, who, ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { response = new Response { Message = ex.Message }; }
                }
                response.MachineName = Environment.MachineName;
                response.Version = AppPaths.Version;
                await LineIO.WriteJsonAsync(ssl, response, ct);
            }
            catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException
                                           or InvalidDataException or JsonException or SocketException)
            {
                _log?.Invoke($"Connection from {remote} ended: {ex.Message}");
            }
            finally { _connections.Release(); }
        }
    }
}

/// <summary>Turns a request into a call of the scan engine (the same calls the window makes on this computer).</summary>
public static class Dispatcher
{
    private sealed class Args
    {
        public string Volume { get; set; } = "";
        public string Path { get; set; } = "";
        public int Depth { get; set; } = 3;
        public double MinFraction { get; set; } = 0.002;
        public long SinceId { get; set; }
        public string Id { get; set; } = "";
        public List<string> Paths { get; set; } = new();
        public List<CleanTarget> Targets { get; set; } = new();
    }

    public static async Task<Response> HandleAsync(ScanEngine e, Request r, string who, CancellationToken ct)
    {
        Args A() => r.Data is { } d ? d.Deserialize<Args>(JsonStore.Options) ?? new Args() : new Args();
        switch (r.Command)
        {
            case "info": return Response.Of(await e.InfoAsync(ct));
            case "scan": _ = e.ScanAsync(A().Volume); return Response.Of(true);
            case "view": { var a = A(); return Response.Of(await e.ViewAsync(a.Volume, a.Path, a.Depth, a.MinFraction, ct)); }
            case "search": return Response.Of(await e.SearchAsync(r.Data?.Deserialize<SearchFilter>(JsonStore.Options) ?? new SearchFilter(), ct));
            case "owners": return Response.Of(await e.OwnersAsync(A().Volume, ct));
            case "types": { var a = A(); return Response.Of(await e.TypesAsync(a.Volume, a.Path, ct)); }
            case "growth": return Response.Of(await e.GrowthAsync(A().Volume, ct));
            case "hidden": return Response.Of(await e.HiddenAsync(A().Volume, ct));
            case "forecast": return Response.Of(await e.ForecastAsync(A().Volume, ct));
            case "alerts": return Response.Of(await e.AlertsAsync(A().SinceId, ct));
            case "delete": return Response.Of(await e.DeleteAsync(A().Paths, who, ct));
            case "clean": return Response.Of(await e.CleanAsync(A().Targets, who, ct));
            case "clean-status": return Response.Of(await e.CleanStatusAsync(A().Id, ct));
            case "quarantine": return Response.Of(await e.QuarantineAsync(ct));
            case "restore": return Response.Of(await e.RestoreAsync(A().Id, who, ct));
            case "deletelog": return Response.Of(await e.DeleteLogAsync(ct));
            case "get-settings": return Response.Of(await e.GetSettingsAsync(ct));
            case "set-settings":
                await e.SetSettingsAsync(r.Data?.Deserialize<ServerSettings>(JsonStore.Options) ?? new ServerSettings(), ct);
                return Response.Of(true);
            default: return new Response { Message = "unknown-command" };
        }
    }
}

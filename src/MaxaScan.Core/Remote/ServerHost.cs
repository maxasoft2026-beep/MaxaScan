using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using MaxaScan.Core.Infrastructure;

namespace MaxaScan.Core.Remote;

/// <summary>
/// The server's side of pairing: its certificate, the open pairing code and the paired laptops.
/// Changed only on the server itself (installer, service command line, window run as administrator).
/// </summary>
public sealed class ServerHost
{
    private readonly object _lock = new();
    private readonly string _configFile;
    private readonly string _identityFile;
    private X509Certificate2? _certificate;

    private readonly bool _machineScope;

    /// <param name="machineScope">The service keeps its key for the computer (needs SYSTEM/administrator); tests and --test-data keep it for the user.</param>
    public ServerHost(string dir, bool machineScope = true)
    {
        _machineScope = machineScope;
        _configFile = Path.Combine(dir, "remote.json");
        _identityFile = Path.Combine(dir, "server-identity.bin");
    }

    public static ServerHost ForThisComputer() => new(AppPaths.ServiceDir);

    public X509Certificate2 Certificate
    {
        get { lock (_lock) return _certificate ??= Identity.LoadOrCreate(_identityFile, $"MaxaScan {Environment.MachineName}", machineScope: _machineScope); }
    }

    private RemoteConfig Load() => JsonStore.LoadOrNew<RemoteConfig>(_configFile);

    public int Port { get { lock (_lock) return Load().Port; } }

    public List<PairedClient> Clients() { lock (_lock) return Load().Clients; }

    /// <summary>A new code, valid 3 days, for one laptop.</summary>
    public string NewCode()
    {
        lock (_lock)
        {
            _ = Certificate;
            var c = Load();
            var code = Pairing.NewCode();
            c.ProtectedCode = Identity.ProtectCode(code, true);
            c.CodeExpiresUtc = DateTime.UtcNow + Pairing.CodeLifetime;
            c.WrongAttempts = 0;
            JsonStore.Save(_configFile, c);
            return code;
        }
    }

    /// <summary>The open code, if there is one (for the window on the server).</summary>
    public (string? Code, DateTime? Expires) OpenCode()
    {
        lock (_lock)
        {
            var c = Load();
            if (c.ProtectedCode is null || c.CodeExpiresUtc < DateTime.UtcNow) return (null, null);
            try { return (Identity.UnprotectCode(c.ProtectedCode, true), c.CodeExpiresUtc); }
            catch { return (null, null); }
        }
    }

    public bool RemoveClient(string thumbprint)
    {
        lock (_lock)
        {
            var c = Load();
            var removed = c.Clients.RemoveAll(x => string.Equals(x.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) JsonStore.Save(_configFile, c);
            return removed;
        }
    }

    public bool IsPaired(string thumbprint, out string name)
    {
        lock (_lock)
        {
            var client = Load().Clients.FirstOrDefault(x => string.Equals(x.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase));
            name = client?.Name ?? "";
            return client is not null;
        }
    }

    public void Touch(string thumbprint)
    {
        lock (_lock)
        {
            var c = Load();
            var client = c.Clients.FirstOrDefault(x => string.Equals(x.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase));
            if (client is null || client.LastSeenUtc is { } last && DateTime.UtcNow - last < TimeSpan.FromMinutes(10)) return;
            client.LastSeenUtc = DateTime.UtcNow;
            JsonStore.Save(_configFile, c);
        }
    }

    public (bool Ok, string Message, string? ServerProof) TryPair(string clientThumbprint, string? computerName, string? proof)
    {
        lock (_lock)
        {
            var c = Load();
            string? code = null;
            if (c.ProtectedCode is not null && c.CodeExpiresUtc > DateTime.UtcNow && c.WrongAttempts < Pairing.MaxWrongAttempts)
            {
                try { code = Identity.UnprotectCode(c.ProtectedCode, true); } catch { }
            }
            if (code is null) return (false, "no-code", null);
            var serverThumb = Identity.Thumbprint(Certificate);
            if (!Pairing.ProofMatches(Pairing.Proof(code, "client", serverThumb, clientThumbprint), proof))
            {
                if (++c.WrongAttempts >= Pairing.MaxWrongAttempts) c.ProtectedCode = null;
                JsonStore.Save(_configFile, c);
                return (false, c.ProtectedCode is null ? "code-closed" : "wrong-code", null);
            }
            c.ProtectedCode = null; // one code, one laptop
            var name = string.IsNullOrWhiteSpace(computerName) ? "?" : computerName.Trim();
            if (name.Length > 64) name = name[..64];
            c.Clients.RemoveAll(x => string.Equals(x.Thumbprint, clientThumbprint, StringComparison.OrdinalIgnoreCase));
            c.Clients.Add(new PairedClient { Name = name, Thumbprint = clientThumbprint.ToUpperInvariant(), PairedUtc = DateTime.UtcNow });
            JsonStore.Save(_configFile, c);
            return (true, "paired", Pairing.Proof(code, "server", serverThumb, clientThumbprint));
        }
    }

    public static List<string> LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && NetworkRules.IsAllowed(a.Address))
                .Select(a => a.Address.ToString()).Distinct().ToList();
        }
        catch (NetworkInformationException) { return new(); }
    }
}

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MaxaScan.Core.Remote;

/// <summary>
/// Pairing with a one-time code. The code is shown on the managed computer and typed on the managing one.
/// It never travels over the network: each side sends an HMAC of both certificates' SHA-256 keyed with the code.
/// So a computer in the middle of the connection (with a certificate of its own) cannot pass the check.
/// 4 digits (Ogi, 18.12.2026: easy to read out and type). Guessing on the server: 5 tries of 10 000, then the code
/// is closed (1 in 2 000). Known limit: a computer that pretends to be the server while the laptop pairs
/// could try all 10 000 codes against the laptop's proof; that needs an active attack on the local network
/// at that very moment.
/// </summary>
public static class Pairing
{
    /// <summary>Digits only (Ogi, 18.12.2026).</summary>
    private const string Alphabet = "0123456789";
    public const int CodeLength = 4;
    // 3 days (Ogi, 08.12.2026): time to install on the other computer. Closed after 5 wrong tries,
    // gone after one pairing, can be closed by hand. Kept over a restart.
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromDays(3);
    public const int MaxWrongAttempts = 5;

    public static string NewCode()
    {
        var chars = new char[CodeLength];
        for (var i = 0; i < chars.Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return Format(new string(chars));
    }

    /// <summary>The code as shown: "4821".</summary>
    public static string Format(string code) => Normalize(code);

    /// <summary>Without dashes and spaces; "O" typed for zero becomes 0.</summary>
    public static string Normalize(string code) =>
        new string(code.ToUpperInvariant().Where(c => !char.IsWhiteSpace(c) && c != '-').Select(c => c == 'O' ? '0' : c).ToArray());

    public static bool IsWellFormed(string code)
    {
        var n = Normalize(code);
        return n.Length == CodeLength && n.All(c => Alphabet.Contains(c));
    }

    /// <param name="role">"client" or "server": the two proofs differ, so one cannot be sent back as the other.</param>
    public static string Proof(string code, string role, string serverThumbprint, string clientThumbprint)
    {
        var key = Encoding.UTF8.GetBytes(Normalize(code));
        var message = Encoding.UTF8.GetBytes($"MaxaScan/pair/v1/{role}/{serverThumbprint.ToUpperInvariant()}/{clientThumbprint.ToUpperInvariant()}");
        return Convert.ToBase64String(HMACSHA256.HashData(key, message));
    }

    public static bool ProofMatches(string expected, string? received)
    {
        if (string.IsNullOrEmpty(received)) return false;
        var a = Encoding.ASCII.GetBytes(expected);
        var b = Encoding.ASCII.GetBytes(received);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}

/// <summary>
/// Which addresses may connect: the local network and the usual VPN ranges, never the open internet.
/// </summary>
public static class NetworkRules
{
    /// <summary>For the Windows firewall rule (the service checks the address again itself).</summary>
    public const string FirewallRemoteIps =
        "LocalSubnet,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,100.64.0.0/10,169.254.0.0/16,fc00::/7,fe80::/10";

    public static bool IsAllowed(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10                                   // 10.0.0.0/8
                   || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) // 172.16.0.0/12
                   || (b[0] == 192 && b[1] == 168)              // 192.168.0.0/16
                   || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) // 100.64.0.0/10 (Tailscale and other VPNs)
                   || (b[0] == 169 && b[1] == 254);             // link-local
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC                     // fc00::/7 unique local
                   || address.IsIPv6LinkLocal;               // fe80::/10
        }
        return false;
    }
}

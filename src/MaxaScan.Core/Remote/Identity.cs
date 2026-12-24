using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MaxaScan.Core.Remote;

/// <summary>
/// Every MaxaScan has its own certificate (made on first use, never leaves the computer).
/// The service shows it to the managing window; the window shows its own to the service.
/// Each side remembers the other's SHA-256 at pairing, so no certificate authority is needed.
/// The file is encrypted with DPAPI: machine scope for the service, user scope for the window.
/// </summary>
public static class Identity
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MaxaScan/identity/v1");

    public static X509Certificate2 LoadOrCreate(string file, string subjectName, bool machineScope)
    {
        if (File.Exists(file))
        {
            // Windows may refuse for a moment (right after sign-in or an update): the pairing hangs on this file,
            // so it is tried again, and a file that really cannot be read is set aside, not written over.
            for (var i = 0; ; i++)
            {
                try { return Load(file, machineScope); }
                catch (Exception ex) when (ex is CryptographicException or IOException && i < 3) { Thread.Sleep(150); }
                catch (CryptographicException) { break; }   // e.g. copied from another computer: make a new one
            }
            File.Copy(file, file + ".unreadable", overwrite: true);
        }
        var pfx = CreatePfx(subjectName);
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(file, Protect(pfx, machineScope));
        return Load(file, machineScope);
    }

    /// <summary>Upper-case hex SHA-256 of the certificate.</summary>
    public static string Thumbprint(X509Certificate cert) => Convert.ToHexString(SHA256.HashData(cert.GetRawCertData()));

    /// <summary>"3F2A 9C01 …" – the first 16 hex characters, for people to compare.</summary>
    public static string Short(string thumbprint) =>
        string.Join(' ', Enumerable.Range(0, Math.Min(4, thumbprint.Length / 4)).Select(i => thumbprint.Substring(i * 4, 4)));

    private static byte[] CreatePfx(string subjectName)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + subjectName.Replace(",", " ").Replace("=", " "), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection
        {
            new Oid("1.3.6.1.5.5.7.3.1"), // server authentication
            new Oid("1.3.6.1.5.5.7.3.2"), // client authentication
        }, false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(30));
        return cert.Export(X509ContentType.Pfx);
    }

    private static X509Certificate2 Load(string file, bool machineScope)
    {
        var pfx = Unprotect(File.ReadAllBytes(file), machineScope);
        // Windows TLS (SChannel) needs a key it can open: not an ephemeral one.
        var flags = machineScope ? X509KeyStorageFlags.MachineKeySet : X509KeyStorageFlags.UserKeySet;
        return X509CertificateLoader.LoadPkcs12(pfx, null, flags);
    }

    private static readonly byte[] CodeEntropy = Encoding.UTF8.GetBytes("MaxaScan/pairing-code/v1");

    /// <summary>The open pairing code as it is kept in the settings file (DPAPI, 0.3.1).</summary>
    internal static string ProtectCode(string code, bool machineScope) =>
        Convert.ToBase64String(OperatingSystem.IsWindows()
            ? ProtectedData.Protect(Encoding.UTF8.GetBytes(code), CodeEntropy, machineScope ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser)
            : Encoding.UTF8.GetBytes(code));

    internal static string UnprotectCode(string stored, bool machineScope) =>
        Encoding.UTF8.GetString(OperatingSystem.IsWindows()
            ? ProtectedData.Unprotect(Convert.FromBase64String(stored), CodeEntropy, machineScope ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser)
            : Convert.FromBase64String(stored));

    private static byte[] Protect(byte[] data, bool machineScope) =>
        OperatingSystem.IsWindows()
            ? ProtectedData.Protect(data, Entropy, machineScope ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser)
            : data;

    private static byte[] Unprotect(byte[] data, bool machineScope) =>
        OperatingSystem.IsWindows()
            ? ProtectedData.Unprotect(data, Entropy, machineScope ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser)
            : data;
}

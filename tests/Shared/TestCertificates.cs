using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SnapFix.TestSupport;

/// <summary>
/// A shop CA and a server certificate in PEM files, as the cert tool installs them (ADR 0016), for tests of the production
/// HTTPS check. Each variation breaks one thing. Linked into the unit and the integration tests.
/// </summary>
public sealed class TestCertificates : IDisposable
{
    public const string HostName = "snapfix.home.arpa";
    public const string LanAddress = "192.168.1.50";

    private TestCertificates(string directory) => Directory = directory;

    public string Directory { get; }

    public string CertificatePath => Path.Combine(Directory, "server.crt");

    public string KeyPath => Path.Combine(Directory, "server.key");

    public string CaCertificatePath => Path.Combine(Directory, "ca.crt");

    /// <summary>The settings ProductionGuard reads, pointing at these files.</summary>
    public Dictionary<string, string?> Settings() => new()
    {
        ["Kestrel:Endpoints:Https:Url"] = "https://+:8443",
        ["Kestrel:Endpoints:Https:Certificate:Path"] = CertificatePath,
        ["Kestrel:Endpoints:Https:Certificate:KeyPath"] = KeyPath,
        ["Tls:HostName"] = HostName,
        ["Tls:LanAddress"] = LanAddress,
        ["Tls:CaCertificatePath"] = CaCertificatePath,
    };

    public static TestCertificates Create(
        DateTimeOffset? notBefore = null,
        DateTimeOffset? notAfter = null,
        string dnsName = HostName,
        string ipAddress = LanAddress,
        bool serverAuthentication = true,
        bool selfSigned = false,
        bool otherCa = false,
        bool otherKey = false,
        bool leafIsCa = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"snapfix-tls-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(directory);
        var result = new TestCertificates(directory);
        var now = DateTimeOffset.UtcNow;

        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var ca = MakeCa(caKey, now);
        using var signerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = otherCa ? MakeCa(signerKey, now) : null;

        using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={dnsName}", serverKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(leafIsCa, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid(serverAuthentication ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2")], false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(dnsName);
        names.AddIpAddress(IPAddress.Parse(ipAddress));
        request.CertificateExtensions.Add(names.Build());

        var from = notBefore ?? now.AddMinutes(-5);
        var to = notAfter ?? now.AddDays(397);
        using var server = selfSigned
            ? request.CreateSelfSigned(from, to)
            : request.Create((signer ?? ca).SubjectName, X509SignatureGenerator.CreateForECDsa(otherCa ? signerKey : caKey), from,
                to, RandomNumberGenerator.GetBytes(16));

        File.WriteAllText(result.CaCertificatePath, ca.ExportCertificatePem());
        File.WriteAllText(result.CertificatePath, server.ExportCertificatePem());
        using var keyInFile = otherKey ? ECDsa.Create(ECCurve.NamedCurves.nistP256) : null;
        File.WriteAllText(result.KeyPath, (keyInFile ?? serverKey).ExportPkcs8PrivateKeyPem());
        return result;
    }

    private static X509Certificate2 MakeCa(ECDsa key, DateTimeOffset now)
    {
        var request = new CertificateRequest("O=SnapFix shop, CN=SnapFix test CA", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(now.AddDays(-1), now.AddYears(5));
    }

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
            // A test's temporary folder; the system cleans it up eventually.
        }
    }
}

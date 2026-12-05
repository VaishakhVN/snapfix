using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SnapFix.Api.Operations;

/// <summary>
/// HTTPS on the shop's network (ADR 0016). In production the API serves HTTPS itself (Kestrel), with a certificate from the
/// shop's own CA for the shop's host name and its fixed private address. It refuses to start unless that certificate is
/// present, readable with its own key, valid now, made for that name and address and for serving, and signed by the CA
/// whose public certificate is configured. Problems name the setting, never a path's contents or a key.
/// </summary>
public static class TlsCertificateCheck
{
    public const string HttpsUrl = "Kestrel:Endpoints:Https:Url";
    public const string CertificatePath = "Kestrel:Endpoints:Https:Certificate:Path";
    public const string KeyPath = "Kestrel:Endpoints:Https:Certificate:KeyPath";
    public const string HostName = "Tls:HostName";
    public const string LanAddress = "Tls:LanAddress";
    public const string CaCertificatePath = "Tls:CaCertificatePath";

    /// <summary>Renewal is due this long before the certificate expires (README "HTTPS on the shop's network").</summary>
    public static readonly TimeSpan RenewalWarning = TimeSpan.FromDays(30);

    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";

    public static IReadOnlyList<string> Check(IConfiguration configuration, DateTimeOffset now)
    {
        var problems = new List<string>();

        if (configuration[HttpsUrl] is not { } url || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"{HttpsUrl} must be an https:// address: the shop's devices sign in over HTTPS only.");
        }

        var host = configuration[HostName]?.Trim() ?? "";
        if (Uri.CheckHostName(host) != UriHostNameType.Dns || !host.Contains('.', StringComparison.Ordinal)
            || !string.Equals(host, host.ToLowerInvariant(), StringComparison.Ordinal))
        {
            problems.Add($"{HostName} must be the shop's lower-case host name, such as snapfix.home.arpa.");
            host = "";
        }

        IPAddress? address = null;
        if (!IPAddress.TryParse(configuration[LanAddress], out address) || !IsPrivateOrLoopback(address))
        {
            problems.Add($"{LanAddress} must be the computer's fixed private IPv4 address (10.x, 172.16-31.x or 192.168.x).");
            address = null;
        }

        // An empty or '*' entry is ProductionGuard's own problem; then this one would only repeat it.
        var allowed = (configuration["AllowedHosts"] ?? "").Split(';', StringSplitOptions.TrimEntries);
        var missing = (host.Length > 0 && !allowed.Contains(host, StringComparer.OrdinalIgnoreCase))
                      || (address is not null && !allowed.Contains(address.ToString(), StringComparer.Ordinal));
        if (missing && !allowed.Any(entry => entry is "" or "*"))
        {
            problems.Add($"AllowedHosts must include {HostName} and {LanAddress}.");
        }

        if (configuration[CertificatePath] is not { Length: > 0 } certificatePath || !File.Exists(certificatePath))
        {
            problems.Add($"{CertificatePath} must name the installed server certificate: it was not found (run the cert tool's issue).");
            return problems;
        }

        if (configuration[KeyPath] is not { Length: > 0 } keyPath || !File.Exists(keyPath))
        {
            problems.Add($"{KeyPath} must name the server certificate's key: it was not found.");
            return problems;
        }

        if (configuration[CaCertificatePath] is not { Length: > 0 } caPath || !File.Exists(caPath))
        {
            problems.Add($"{CaCertificatePath} must name the shop CA's public certificate: it was not found.");
            return problems;
        }

        X509Certificate2 certificate;
        try
        {
            certificate = X509Certificate2.CreateFromPemFile(certificatePath, keyPath);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            // ArgumentException: the key does not match the certificate's public key.
            problems.Add($"{CertificatePath} and {KeyPath} cannot be read, or the key does not belong to the certificate.");
            return problems;
        }

        X509Certificate2 ca;
        try
        {
            ca = X509CertificateLoader.LoadCertificateFromFile(caPath);
        }
        catch (CryptographicException)
        {
            certificate.Dispose();
            problems.Add($"{CaCertificatePath} cannot be read as a certificate.");
            return problems;
        }

        using (certificate)
        using (ca)
        {
            CheckCertificate(certificate, ca, host, address, now, problems);
        }

        return problems;
    }

    /// <summary>When the installed server certificate expires, or null if it cannot be read (Check reports why).</summary>
    public static DateTimeOffset? Expiry(IConfiguration configuration)
    {
        try
        {
            using var certificate = X509CertificateLoader.LoadCertificateFromFile(configuration[CertificatePath] ?? "");
            return new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException
                                              or ArgumentException)
        {
            return null;
        }
    }

    private static void CheckCertificate(
        X509Certificate2 certificate, X509Certificate2 ca, string host, IPAddress? address, DateTimeOffset now,
        List<string> problems)
    {
        if (now.UtcDateTime < certificate.NotBefore.ToUniversalTime())
        {
            problems.Add($"{CertificatePath}: the certificate is not valid yet. Check the computer's clock.");
        }
        else if (now.UtcDateTime > certificate.NotAfter.ToUniversalTime())
        {
            problems.Add($"{CertificatePath}: the certificate has expired. Renew it with the cert tool's issue.");
        }

        if (certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(constraints => constraints.CertificateAuthority))
        {
            problems.Add($"{CertificatePath} is a CA certificate: install the server certificate that the cert tool issues.");
        }

        var usages = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().SingleOrDefault();
        if (usages is null || !usages.EnhancedKeyUsages.Cast<Oid>().Any(usage => usage.Value == ServerAuthentication))
        {
            problems.Add($"{CertificatePath}: the certificate is not made for serving HTTPS (no server authentication usage).");
        }

        var names = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().SingleOrDefault();
        var dnsNames = names?.EnumerateDnsNames().ToList() ?? [];
        var addresses = names?.EnumerateIPAddresses().ToList() ?? [];
        if ((host.Length > 0 && !dnsNames.Contains(host, StringComparer.OrdinalIgnoreCase))
            || (address is not null && !addresses.Contains(address)))
        {
            problems.Add($"{CertificatePath}: the certificate is not made for {HostName} and {LanAddress}. Issue one for them.");
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTime = now.UtcDateTime;
        chain.ChainPolicy.VerificationTimeIgnored = false;
        // Validity is reported above, in its own words; everything else about the chain must hold.
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
        if (!chain.Build(certificate) || chain.ChainElements.Count != 2
            || !chain.ChainElements[^1].Certificate.RawDataMemory.Span.SequenceEqual(ca.RawDataMemory.Span))
        {
            problems.Add($"{CertificatePath}: the certificate is not signed by the CA in {CaCertificatePath}.");
        }
    }

    public static bool IsPrivateOrLoopback(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10
               || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
               || (bytes[0] == 192 && bytes[1] == 168)
               || bytes[0] == 127;
    }
}

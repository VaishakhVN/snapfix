using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml;
using System.Xml.Linq;

namespace SnapFix.Api.Infrastructure.Web;

/// <summary>
/// The Data Protection keys that protect sign-in cookies and antiforgery tokens, encrypted at rest with a certificate of
/// their own (ADR 0023), never the HTTPS one. At startup every key that is not encrypted to this certificate is removed: a
/// key written before encryption, or one encrypted to a certificate that was replaced or lost. Those keys' sign-ins end,
/// and the key ring never keeps a key in plain text.
/// </summary>
public static class SignInKeys
{
    public const string CertificatePathKey = "DataProtection:CertificatePath";

    public const string CertificatePasswordKey = "DataProtection:CertificatePassword";

    private static readonly XNamespace DigitalSignature = "http://www.w3.org/2000/09/xmldsig#";

    /// <summary>
    /// The certificate and its private key, which must be RSA (the key ring's encryption needs it). A failure never names the
    /// password.
    /// </summary>
    public static X509Certificate2 LoadCertificate(string path, string password)
    {
        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"The sign-in key certificate ({CertificatePathKey}) could not be opened: it is missing or unreadable, or its password ({CertificatePasswordKey}) is wrong. See README \"Sign-in keys\".");
        }

        using var rsa = certificate.GetRSAPrivateKey();
        if (rsa is null)
        {
            certificate.Dispose();
            throw new InvalidOperationException(
                $"The sign-in key certificate ({CertificatePathKey}) has no RSA private key. Make it with the cert tool's signin-key command.");
        }

        return certificate;
    }

    /// <summary>
    /// Removes every key file in <paramref name="keysPath"/> that is not encrypted to <paramref name="certificate"/>. Returns
    /// how many were removed. Run before the key ring is first read.
    /// </summary>
    public static int RemoveKeysNotProtectedBy(string keysPath, X509Certificate2 certificate)
    {
        if (!Directory.Exists(keysPath))
        {
            return 0;
        }

        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(keysPath, "key-*.xml"))
        {
            if (!IsProtectedBy(file, certificate))
            {
                File.Delete(file);
                removed++;
            }
        }

        return removed;
    }

    /// <summary>
    /// Whether the key's secret is an encrypted element whose key is encrypted to this certificate, and nothing of the key is
    /// in plain text. A file that cannot be read as such counts as not protected.
    /// </summary>
    internal static bool IsProtectedBy(string file, X509Certificate2 certificate)
    {
        XDocument document;
        try
        {
            document = XDocument.Load(file);
        }
        catch (XmlException)
        {
            return false;
        }

        var encrypted = document.Descendants().Where(e => e.Name.LocalName == "encryptedSecret").ToList();
        if (encrypted.Count != 1 || document.Descendants().Any(e => e.Name.LocalName == "masterKey"))
        {
            return false;
        }

        var recipients = encrypted[0].Descendants(DigitalSignature + "X509Certificate").ToList();
        return recipients.Count > 0 && recipients.All(r => Matches(r.Value, certificate));
    }

    private static bool Matches(string base64, X509Certificate2 certificate)
    {
        try
        {
            return Convert.FromBase64String(base64.Trim()).AsSpan().SequenceEqual(certificate.RawData);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

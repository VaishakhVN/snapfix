using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SnapFix.IntegrationTests.Fixtures;

/// <summary>A sign-in key certificate as the cert tool makes one (ADR 0023): RSA, self-signed, in a password-protected PFX.</summary>
public sealed record SignInKeyCertificate(string Path, string Password)
{
    public static SignInKeyCertificate Create()
    {
        using var rsa = RSA.Create(3072);
        var request = new CertificateRequest("CN=SnapFix sign-in keys (test)", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, critical: true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
        var password = $"Test-{Guid.NewGuid():N}";
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"snapfix-signin-keys-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, password));
        return new SignInKeyCertificate(path, password);
    }

    public byte[] RawData()
    {
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(Path, Password);
        return certificate.RawData;
    }
}

using Microsoft.Extensions.Configuration;
using SnapFix.Api.Operations;
using SnapFix.TestSupport;

namespace SnapFix.UnitTests.Operations;

/// <summary>
/// Production HTTPS (ADR 0016): the API refuses to start unless its certificate is present, readable with its own key, valid
/// now, for the shop's name and address, for serving, and signed by the shop's CA.
/// </summary>
public sealed class TlsCertificateCheckTests
{
    private static IReadOnlyList<string> Check(
        TestCertificates certificates, DateTimeOffset? now = null, params (string Key, string? Value)[] changes)
    {
        var settings = certificates.Settings();
        settings["AllowedHosts"] = $"localhost;{TestCertificates.HostName};{TestCertificates.LanAddress}";
        foreach (var (key, value) in changes)
        {
            settings[key] = value;
        }

        return TlsCertificateCheck.Check(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            now ?? DateTimeOffset.UtcNow);
    }

    private static void AssertRefused(IReadOnlyList<string> problems, string named)
    {
        var problem = Assert.Single(problems);
        Assert.Contains(named, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_certificate_from_the_shop_CA_for_its_name_and_address_passes()
    {
        using var certificates = TestCertificates.Create();

        Assert.Empty(Check(certificates));
    }

    [Theory]
    [InlineData(TlsCertificateCheck.CertificatePath)]
    [InlineData(TlsCertificateCheck.KeyPath)]
    [InlineData(TlsCertificateCheck.CaCertificatePath)]
    public void A_missing_file_is_refused(string setting)
    {
        using var certificates = TestCertificates.Create();

        AssertRefused(Check(certificates, null, (setting, Path.Combine(certificates.Directory, "missing.pem"))), setting);
        AssertRefused(Check(certificates, null, (setting, null)), setting);
    }

    [Fact]
    public void An_expired_certificate_is_refused()
    {
        var now = DateTimeOffset.UtcNow;
        using var certificates = TestCertificates.Create(notBefore: now.AddDays(-400), notAfter: now.AddMinutes(-1));

        AssertRefused(Check(certificates), "has expired");
    }

    [Fact]
    public void A_certificate_that_expires_later_is_refused_once_that_time_comes()
    {
        using var certificates = TestCertificates.Create();

        Assert.Empty(Check(certificates, DateTimeOffset.UtcNow.AddDays(396)));
        AssertRefused(Check(certificates, DateTimeOffset.UtcNow.AddDays(398)), "has expired");
    }

    [Fact]
    public void A_certificate_not_valid_yet_is_refused()
    {
        var now = DateTimeOffset.UtcNow;
        using var certificates = TestCertificates.Create(notBefore: now.AddDays(1), notAfter: now.AddDays(30));

        AssertRefused(Check(certificates), "not valid yet");
    }

    [Theory]
    [InlineData("other.home.arpa", TestCertificates.LanAddress)]
    [InlineData(TestCertificates.HostName, "192.168.1.51")]
    public void A_certificate_for_another_name_or_address_is_refused(string dnsName, string ipAddress)
    {
        using var certificates = TestCertificates.Create(dnsName: dnsName, ipAddress: ipAddress);

        AssertRefused(Check(certificates), "is not made for");
    }

    [Fact]
    public void A_self_signed_certificate_is_refused()
    {
        using var certificates = TestCertificates.Create(selfSigned: true);

        AssertRefused(Check(certificates), "is not signed by the CA");
    }

    [Fact]
    public void A_certificate_from_another_CA_is_refused()
    {
        using var certificates = TestCertificates.Create(otherCa: true);

        AssertRefused(Check(certificates), "is not signed by the CA");
    }

    [Fact]
    public void A_key_that_does_not_belong_to_the_certificate_is_refused()
    {
        using var certificates = TestCertificates.Create(otherKey: true);

        AssertRefused(Check(certificates), "does not belong");
    }

    [Fact]
    public void A_file_that_is_not_a_certificate_is_refused()
    {
        using var certificates = TestCertificates.Create();
        File.WriteAllText(certificates.CertificatePath, "not a certificate");

        AssertRefused(Check(certificates), "cannot be read");
    }

    [Fact]
    public void A_certificate_not_made_for_serving_is_refused()
    {
        using var certificates = TestCertificates.Create(serverAuthentication: false);

        AssertRefused(Check(certificates), "not made for serving");
    }

    [Fact]
    public void A_CA_certificate_installed_as_the_server_certificate_is_refused()
    {
        using var certificates = TestCertificates.Create(leafIsCa: true);

        Assert.Contains(Check(certificates), problem => problem.Contains("is a CA certificate", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(TlsCertificateCheck.HttpsUrl, "http://+:8443")]
    [InlineData(TlsCertificateCheck.HttpsUrl, null)]
    public void HTTPS_must_be_configured(string key, string? value)
    {
        using var certificates = TestCertificates.Create();

        AssertRefused(Check(certificates, null, (key, value)), key);
    }

    [Theory]
    [InlineData("8.8.8.8")] // public: SnapFix is never exposed on the internet
    [InlineData("0.0.0.0")]
    [InlineData("fd00::1")]
    [InlineData("not-an-address")]
    public void The_LAN_address_must_be_a_private_IPv4_address(string address)
    {
        using var certificates = TestCertificates.Create();

        Assert.Contains(Check(certificates, null, (TlsCertificateCheck.LanAddress, address)),
            problem => problem.StartsWith(TlsCertificateCheck.LanAddress, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("localhost")] // one label: not a name a device's DNS or hosts file is given for the shop
    [InlineData("SnapFix.Home.Arpa")]
    [InlineData("")]
    public void The_host_name_must_be_a_lower_case_name_with_a_domain(string host)
    {
        using var certificates = TestCertificates.Create();

        Assert.Contains(Check(certificates, null, (TlsCertificateCheck.HostName, host)),
            problem => problem.StartsWith(TlsCertificateCheck.HostName, StringComparison.Ordinal));
    }

    [Fact]
    public void AllowedHosts_must_include_the_name_and_the_address()
    {
        using var certificates = TestCertificates.Create();

        AssertRefused(Check(certificates, null, ("AllowedHosts", $"localhost;{TestCertificates.HostName}")), "AllowedHosts");
    }

    [Fact]
    public void The_expiry_is_read_for_the_renewal_warning()
    {
        var notAfter = DateTimeOffset.UtcNow.AddDays(10);
        using var certificates = TestCertificates.Create(notAfter: notAfter);

        var expiry = TlsCertificateCheck.Expiry(new ConfigurationBuilder()
            .AddInMemoryCollection(certificates.Settings()).Build());

        Assert.NotNull(expiry);
        Assert.InRange((expiry.Value - notAfter).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }
}

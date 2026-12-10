using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Internal;
using SnapFix.Api.Operations;
using SnapFix.TestSupport;

namespace SnapFix.UnitTests.Operations;

/// <summary>Outside Development and Testing, no development or test setting may be on (M6 Part B).</summary>
public sealed class ProductionGuardTests : IClassFixture<ProductionGuardTests.Certificates>
{
    /// <summary>A valid installed certificate, shared by these tests (TlsCertificateCheckTests breaks it).</summary>
    public sealed class Certificates : IDisposable
    {
        public TestCertificates Files { get; } = TestCertificates.Create();

        public void Dispose() => Files.Dispose();
    }

    private readonly Dictionary<string, string?> _valid;

    public ProductionGuardTests(Certificates certificates)
    {
        _valid = new Dictionary<string, string?>(Valid);
        foreach (var (key, value) in certificates.Files.Settings())
        {
            _valid[key] = value;
        }
    }

    private static readonly Dictionary<string, string?> Valid = new()
    {
        ["AllowedHosts"] = $"localhost;{TestCertificates.HostName};{TestCertificates.LanAddress}",
        ["DataProtection:KeysPath"] = "/var/lib/snapfix/keys",
        ["Photos:Root"] = "/var/lib/snapfix/photos",
        ["DataProtection:CertificatePath"] = "/var/lib/snapfix/tls/signin-keys.pfx",
        ["DataProtection:CertificatePassword"] = "Not-a-real-password-77",
        ["Seed:Enabled"] = "false",
        ["Simulator:Enabled"] = "false",
        ["Assistant:Provider"] = "",
    };

    private IReadOnlyList<string> Check(params (string Key, string? Value)[] changes)
    {
        var settings = new Dictionary<string, string?>(_valid);
        foreach (var (key, value) in changes)
        {
            settings[key] = value;
        }

        return ProductionGuard.Check(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), DateTimeOffset.UtcNow);
    }

    [Fact]
    public void A_production_configuration_passes() => Assert.Empty(Check());

    [Theory]
    [InlineData("Seed:Enabled", "true")]
    [InlineData("Simulator:Enabled", "true")]
    [InlineData("Simulator:Enabled", "yes")] // not a boolean: counts as on
    [InlineData("Security:AllowAntiforgeryOverHttp", "true")]
    [InlineData("Assistant:Anthropic:LiveAccess", "true")]
    [InlineData("Assistant:Provider", "Fake")]
    [InlineData("Assistant:Provider", "Anthropic")]
    [InlineData("Assistant:Provider", "AnyOther")]
    [InlineData("AllowedHosts", "*")]
    [InlineData("AllowedHosts", "localhost;*")]
    [InlineData("AllowedHosts", "")]
    [InlineData("AllowedHosts", null)]
    [InlineData("DataProtection:KeysPath", "")]
    [InlineData("DataProtection:KeysPath", "keys")]
    [InlineData("Photos:Root", "")]
    [InlineData("DataProtection:CertificatePath", "")]
    [InlineData("DataProtection:CertificatePath", "signin-keys.pfx")]
    [InlineData("DataProtection:CertificatePassword", "")]
    [InlineData("DataProtection:CertificatePassword", null)]
    [InlineData("Photos:Root", "relative-folder")] // a value that the message never contains as a word
    public void Each_development_setting_is_refused_by_its_name_and_never_its_value(string key, string? value)
    {
        var problem = Assert.Single(Check((key, value)));

        Assert.StartsWith(key, problem, StringComparison.Ordinal);
        if (value is { Length: > 5 })
        {
            Assert.DoesNotContain(value, problem, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_problem_is_reported_at_once()
    {
        var problems = Check(("Seed:Enabled", "true"), ("Simulator:Enabled", "true"), ("AllowedHosts", "*"));

        Assert.Equal(3, problems.Count);
    }

    [Fact]
    public void The_counter_is_left_to_its_own_wording_gate()
    {
        Assert.Empty(Check(("Counter:Enabled", "true")));
        Assert.Empty(Check(("Counter:Enabled", "true"), ("Counter:HazardWordingReviewed", "true")));
    }

    [Theory]
    [InlineData("Production", true)]
    [InlineData("Staging", true)]
    [InlineData("Development", false)]
    [InlineData("Testing", false)]
    public void It_applies_everywhere_but_Development_and_Testing(string environment, bool applies) =>
        Assert.Equal(applies, ProductionGuard.Applies(new HostingEnvironment { EnvironmentName = environment }));
}

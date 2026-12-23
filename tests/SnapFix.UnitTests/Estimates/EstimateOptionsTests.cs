using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using SnapFix.Api.Modules.Estimates;

namespace SnapFix.UnitTests.Estimates;

/// <summary>
/// The pilot gate (ADR 0026, section 14): confirmation is always open in development and testing, and elsewhere only once both
/// pilot decisions are recorded.
/// </summary>
public sealed class EstimateOptionsTests
{
    [Theory]
    [InlineData("Development", false, false, true)]
    [InlineData("Testing", false, false, true)]
    [InlineData("Production", false, false, false)]
    [InlineData("Production", true, false, false)]
    [InlineData("Production", false, true, false)]
    [InlineData("Production", true, true, true)]
    [InlineData("Staging", false, true, false)]
    [InlineData("Staging", true, true, true)]
    public void Confirmation_outside_development_and_testing_needs_both_pilot_decisions(
        string environment, bool taxDecisionRecorded, bool retentionDecisionRecorded, bool allowed)
    {
        var options = new EstimateOptions
        {
            TaxDecisionRecorded = taxDecisionRecorded,
            RetentionDecisionRecorded = retentionDecisionRecorded,
        };

        Assert.Equal(allowed, options.AllowsConfirmationIn(new StubEnvironment(environment)));
    }

    private sealed class StubEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "SnapFix.Api";

        public string ContentRootPath { get; set; } = string.Empty;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

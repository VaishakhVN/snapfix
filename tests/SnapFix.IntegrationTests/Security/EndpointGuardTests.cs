using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Security;

/// <summary>
/// Runs the endpoint rules against the real API. Row-level security knows the tenant but not the
/// role, so a forgotten policy would fail open; these tests are the second layer for roles.
/// </summary>
public sealed class EndpointGuardTests(IntegrationFixture fixture)
{
    /// <summary>State-changing endpoints that are not configuration writes. Adding one is a security decision.</summary>
    private static readonly HashSet<string> ExemptWrites =
    [
        "Login", "Logout", "ApiNotFound", "CreateReply", "SendSimulatorMessage",
        "ResumeAssistant", "CorrectIntake", "ConfirmProposal", "RejectProposal", "CancelAppointment",
    ];

    /// <summary>Endpoints that work without a tenant: sign-in, session and the 404 catch-all.</summary>
    private static readonly HashSet<string> PlatformEndpoints =
        ["GetAntiforgeryToken", "Login", "Logout", "GetSession", "ApiNotFound"];

    /// <summary>Ingestion must open its own transaction (ADR 0005, section 3).</summary>
    private static readonly HashSet<string> OwnTransactionEndpoints = ["SendSimulatorMessage"];

    private IReadOnlyList<RouteEndpoint> ApiEndpoints =>
        EndpointGuard.ApiEndpoints(fixture.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints);

    [Fact]
    public void Every_state_changing_endpoint_is_classified_and_protected() =>
        Assert.Empty(EndpointGuard.WriteViolations(ApiEndpoints, ExemptWrites));

    [Fact]
    public void Every_endpoint_is_tenant_scoped_or_a_named_platform_endpoint() =>
        Assert.Empty(EndpointGuard.TenantViolations(ApiEndpoints, PlatformEndpoints, OwnTransactionEndpoints));

    [Fact]
    public void The_guard_sees_the_real_endpoints_and_has_no_outdated_exemptions()
    {
        var names = ApiEndpoints.Select(EndpointGuard.Name).ToHashSet();

        // Without this, an empty endpoint list would make the tests above pass.
        Assert.Contains("GetCurrentShop", names);
        Assert.Superset(ExemptWrites, names);
        Assert.Superset(PlatformEndpoints, names);
        Assert.Superset(OwnTransactionEndpoints, names);
    }
}

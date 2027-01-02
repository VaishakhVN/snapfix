using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Modules.Identity.Contracts;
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
        "Login", "Logout", "ChangePassword", "ApiNotFound", "CreateReply", "SendSimulatorMessage",
        "ResumeAssistant", "CorrectIntake", "ConfirmProposal", "RejectProposal", "CancelAppointment", "CheckInAppointment",
        "StartCounterSession", "RecordCounterIntake", "FindCounterTimes", "RequestCounterAppointment", "CloseCounterSession",

        // Stock (ADR 0027): receipts by owners and staff; counts and write-offs by owners only, through ManageShopConfiguration.
        "ReceiveStock", "CountStockUp", "CountStockDown", "WriteOffStock",

        // A work order's parts (ADR 0027): used by its technician or an owner, which the command checks; put back and waived by owners
        // only, through ManageShopConfiguration.
        "UseWorkOrderParts", "ReturnWorkOrderParts", "WaiveWorkOrderShortfall",

        // Owners and staff only, through the default policy; each is checked for who may act (ADR 0025).
        "AssignWorkOrder", "AddWorkOrderNote", "TransitionWorkOrder",

        // Owners and staff only, through the default policy; each checks who may act (ADR 0026, section 9).
        "CreateEstimateDraft", "EditEstimateDraft", "DiscardEstimate", "ConfirmEstimate", "WithdrawEstimate",
        "StartApprovalSession", "CancelApprovalSession",

        // Counter devices only, through the CounterDevice policy; each reads and decides only its own session, bound by its digest
        // (ADR 0026, sections 10 and 16).
        "RecordApprovalDecision", "CloseApprovalSession",
    ];

    /// <summary>
    /// Endpoints that work without a tenant: sign-in, session, one's own password (the account, not the shop's data; ADR 0018)
    /// and the 404 catch-all.
    /// </summary>
    private static readonly HashSet<string> PlatformEndpoints =
        [
            "GetAntiforgeryToken", "Login", "Logout", "ChangePassword", "GetSession", "ApiNotFound",

            // jobs has no RLS: these name the shop from the cookie in every statement (ADR 0020).
            "GetJobStatus", "RetryJob", "MarkJobHandled",
        ];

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

    /// <summary>A counter device reaches its own routes only, and they admit nothing but a counter device (ADR 0013).</summary>
    [Fact]
    public void Only_the_counter_routes_admit_a_counter_device_and_they_admit_nothing_else()
    {
        var violations = new List<string>();
        foreach (var endpoint in ApiEndpoints)
        {
            var isCounterRoute = endpoint.RoutePattern.RawText!.StartsWith("/api/counter", StringComparison.Ordinal);
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).ToList();
            if (isCounterRoute != policies.Contains(AuthorizationPolicies.CounterDevice))
            {
                violations.Add(endpoint.RoutePattern.RawText);
            }

            if (isCounterRoute && policies.Any(p => p != AuthorizationPolicies.CounterDevice))
            {
                violations.Add($"{endpoint.RoutePattern.RawText} has another policy too");
            }
        }

        Assert.Empty(violations);
        Assert.Contains(ApiEndpoints, e => EndpointGuard.Name(e) == "GetCounterSession");
    }

    /// <summary>
    /// The policies that admit a person who must first change a temporary password (ADR 0019), and the only endpoints that
    /// may use them. Every other route uses the default policy, the owner's or the counter's, which refuse such a person. A new
    /// route that used one of these would let them past the forced change.
    /// </summary>
    [Fact]
    public void Only_the_session_and_the_password_change_admit_a_person_with_a_temporary_password()
    {
        var allowed = new Dictionary<string, string[]>
        {
            [AuthorizationPolicies.SignedIn] = ["Logout", "GetSession"],
            [AuthorizationPolicies.OwnPassword] = ["ChangePassword"],
        };
        var violations = new List<string>();
        foreach (var endpoint in ApiEndpoints)
        {
            foreach (var policy in endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy))
            {
                if (policy is not null && allowed.TryGetValue(policy, out var names) && !names.Contains(EndpointGuard.Name(endpoint)))
                {
                    violations.Add($"{endpoint.RoutePattern.RawText} uses {policy}");
                }
            }
        }

        Assert.Empty(violations);
    }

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

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.IntegrationTests.Security;

/// <summary>
/// The rules every /api endpoint must follow. Kept apart from the tests so the same rules can be run
/// against the real API and against deliberately broken endpoints.
/// </summary>
internal static class EndpointGuard
{
    public static IReadOnlyList<RouteEndpoint> ApiEndpoints(IEnumerable<Endpoint> endpoints) =>
        [.. endpoints.OfType<RouteEndpoint>().Where(IsApi)];

    /// <summary>Who may write: every state-changing endpoint is classified and protected accordingly.</summary>
    public static IReadOnlyList<string> WriteViolations(
        IEnumerable<Endpoint> endpoints, IReadOnlySet<string> exemptWrites)
    {
        var violations = new List<string>();
        foreach (var endpoint in ApiEndpoints(endpoints).Where(MayChangeState))
        {
            var kinds = endpoint.Metadata.GetOrderedMetadata<WriteClassification>();
            if (kinds.Count != 1)
            {
                violations.Add($"{Describe(endpoint)}: expected exactly one write classification, found {kinds.Count}.");
            }
            else if (kinds[0].Kind == WriteKind.Other)
            {
                if (!exemptWrites.Contains(Name(endpoint)))
                {
                    violations.Add($"{Describe(endpoint)}: not a configuration write and has no named exemption.");
                }
            }
            else
            {
                if (endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                    .All(a => a.Policy != AuthorizationPolicies.ManageShopConfiguration))
                {
                    violations.Add($"{Describe(endpoint)}: does not require {AuthorizationPolicies.ManageShopConfiguration}.");
                }

                if (AllowsAnonymous(endpoint))
                {
                    violations.Add($"{Describe(endpoint)}: allows anonymous access.");
                }
            }
        }

        return violations;
    }

    /// <summary>Whose data: every endpoint is tenant-scoped and authenticated, or a named platform endpoint.</summary>
    public static IReadOnlyList<string> TenantViolations(
        IEnumerable<Endpoint> endpoints, IReadOnlySet<string> platformEndpoints, IReadOnlySet<string> ownTransactionEndpoints)
    {
        var violations = new List<string>();
        foreach (var endpoint in ApiEndpoints(endpoints))
        {
            var isPlatform = platformEndpoints.Contains(Name(endpoint));
            var hasOwnTransaction = TenantScopedEndpoints.HasOwnTransaction(endpoint);
            if (hasOwnTransaction && !ownTransactionEndpoints.Contains(Name(endpoint)))
            {
                violations.Add($"{Describe(endpoint)}: opens its own transaction and has no named exemption.");
            }

            if (!TenantScopedEndpoints.IsTenantScoped(endpoint) && !hasOwnTransaction)
            {
                if (!isPlatform)
                {
                    violations.Add($"{Describe(endpoint)}: is not tenant-scoped (RequireTenant).");
                }
            }
            else if (endpoint.Metadata.GetMetadata<IAuthorizeData>() is null || AllowsAnonymous(endpoint))
            {
                violations.Add($"{Describe(endpoint)}: is tenant-scoped but does not require sign-in.");
            }
        }

        return violations;
    }

    public static string Name(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? string.Empty;

    private static bool IsApi(RouteEndpoint endpoint) =>
        endpoint.RoutePattern.RawText?.TrimStart('/').Split('/')[0].Equals("api", StringComparison.OrdinalIgnoreCase) == true;

    // An endpoint that declares no methods accepts all of them. Anything outside the safe methods
    // counts as a write, which matches AntiforgeryValidationFilter.
    private static bool MayChangeState(Endpoint endpoint)
    {
        var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
        return methods.Count == 0 || methods.Any(m =>
            !HttpMethods.IsGet(m) && !HttpMethods.IsHead(m) && !HttpMethods.IsOptions(m));
    }

    private static bool AllowsAnonymous(Endpoint endpoint) => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;

    private static string Describe(RouteEndpoint endpoint) =>
        $"{endpoint.DisplayName ?? endpoint.RoutePattern.RawText}";
}

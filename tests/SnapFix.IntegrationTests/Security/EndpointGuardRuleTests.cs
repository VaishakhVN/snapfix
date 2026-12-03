using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.IntegrationTests.Security;

/// <summary>
/// Proves the guard itself works. The API has no configuration writes yet, so without these the
/// guard would have nothing to catch. Each case removes one protection from an otherwise valid endpoint.
/// </summary>
public sealed class EndpointGuardRuleTests
{
    private const string Manage = AuthorizationPolicies.ManageShopConfiguration;
    private static readonly HashSet<string> None = [];

    private static readonly string[] Put = ["PUT"];
    private static readonly string[] SafeMethods = ["GET", "HEAD", "OPTIONS"];
    private static readonly string[] Mixed = ["GET", "POST"];

    [Fact]
    public void Accepts_a_configuration_write_with_the_policy_on_the_endpoint() =>
        Assert.Empty(Writes(api => Map(api, Put).ClassifyWrite(WriteKind.Configuration).RequireAuthorization(Manage)));

    [Fact]
    public void Accepts_a_configuration_write_with_the_policy_on_its_group() =>
        Assert.Empty(Writes(api => Map(api.MapGroup("/shop").RequireAuthorization(Manage), Put)
            .ClassifyWrite(WriteKind.Configuration)));

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public void Rejects_an_unclassified_write(string method) =>
        Assert.Contains("classification", Assert.Single(
            Writes(api => Map(api, [method]).RequireAuthorization(Manage))), StringComparison.Ordinal);

    [Fact]
    public void Rejects_an_unclassified_endpoint_that_declares_no_methods() =>
        Assert.Contains("classification", Assert.Single(
            Writes(api => api.Map("/x", () => TypedResults.Ok()))), StringComparison.Ordinal);

    [Fact]
    public void Rejects_an_unclassified_endpoint_that_mixes_safe_and_unsafe_methods() =>
        Assert.Contains("classification", Assert.Single(Writes(api => Map(api, Mixed))), StringComparison.Ordinal);

    [Fact]
    public void Rejects_contradictory_classifications() =>
        Assert.Contains("found 2", Assert.Single(Writes(api => Map(api, Put).RequireAuthorization(Manage)
            .ClassifyWrite(WriteKind.Configuration).ClassifyWrite(WriteKind.Other))), StringComparison.Ordinal);

    [Fact]
    public void Does_not_require_safe_methods_to_be_classified() =>
        Assert.Empty(Writes(api => Map(api, SafeMethods)));

    [Fact]
    public void Rejects_a_configuration_write_without_authorization() =>
        Assert.Contains(Manage, Assert.Single(
            Writes(api => Map(api, Put).ClassifyWrite(WriteKind.Configuration))), StringComparison.Ordinal);

    [Fact]
    public void Rejects_a_configuration_write_that_only_requires_sign_in() =>
        Assert.Contains(Manage, Assert.Single(Writes(api =>
            Map(api, Put).ClassifyWrite(WriteKind.Configuration).RequireAuthorization())), StringComparison.Ordinal);

    [Fact]
    public void Rejects_a_configuration_write_that_requires_another_policy() =>
        Assert.Contains(Manage, Assert.Single(Writes(api =>
            Map(api, Put).ClassifyWrite(WriteKind.Configuration).RequireAuthorization("Other"))), StringComparison.Ordinal);

    [Fact]
    public void Rejects_allow_anonymous_on_a_configuration_write() =>
        Assert.Contains("anonymous", Assert.Single(Writes(api => Map(api, Put)
            .ClassifyWrite(WriteKind.Configuration).RequireAuthorization(Manage).AllowAnonymous())), StringComparison.Ordinal);

    [Fact]
    public void Rejects_allow_anonymous_inherited_from_a_group() =>
        Assert.Contains("anonymous", Assert.Single(Writes(api => Map(api.MapGroup("/shop").AllowAnonymous(), Put)
            .ClassifyWrite(WriteKind.Configuration).RequireAuthorization(Manage))), StringComparison.Ordinal);

    [Fact]
    public void Rejects_another_kind_of_write_without_a_named_exemption() =>
        Assert.Contains("exemption", Assert.Single(
            Writes(api => Map(api, Put).WithName("Sneaky").ClassifyWrite(WriteKind.Other))), StringComparison.Ordinal);

    [Fact]
    public void Accepts_another_kind_of_write_with_a_named_exemption() =>
        Assert.Empty(EndpointGuard.WriteViolations(
            Build(api => Map(api, Put).WithName("Login").ClassifyWrite(WriteKind.Other)), new HashSet<string> { "Login" }));

    [Fact]
    public void Accepts_a_signed_in_tenant_endpoint() =>
        Assert.Empty(Tenancy(api => Map(api.MapGroup("/shop").RequireAuthorization().RequireTenant(), SafeMethods)));

    [Fact]
    public void Rejects_an_endpoint_without_tenant_scope() =>
        Assert.Contains("not tenant-scoped", Assert.Single(
            Tenancy(api => Map(api, SafeMethods).RequireAuthorization())), StringComparison.Ordinal);

    [Fact]
    public void Rejects_a_tenant_endpoint_without_sign_in() =>
        Assert.Contains("sign-in", Assert.Single(
            Tenancy(api => Map(api, SafeMethods).RequireTenant())), StringComparison.Ordinal);

    [Fact]
    public void Rejects_an_anonymous_tenant_endpoint() =>
        Assert.Contains("sign-in", Assert.Single(Tenancy(api =>
            Map(api, SafeMethods).RequireAuthorization().RequireTenant().AllowAnonymous())), StringComparison.Ordinal);

    [Fact]
    public void Rejects_an_own_transaction_without_a_named_exemption() =>
        Assert.Contains("own transaction", Assert.Single(Tenancy(api =>
            Map(api, SafeMethods).RequireAuthorization().RequireTenantWithOwnTransaction())), StringComparison.Ordinal);

    [Fact]
    public void Accepts_a_named_own_transaction_only_with_sign_in()
    {
        var named = new HashSet<string> { "x" };
        Assert.Empty(EndpointGuard.TenantViolations(
            Build(api => Map(api, SafeMethods).WithName("x").RequireAuthorization().RequireTenantWithOwnTransaction()), None, named));
        Assert.Contains("sign-in", Assert.Single(EndpointGuard.TenantViolations(
            Build(api => Map(api, SafeMethods).WithName("x").RequireTenantWithOwnTransaction()), None, named)), StringComparison.Ordinal);
    }

    private static RouteHandlerBuilder Map(RouteGroupBuilder api, string[] methods) =>
        api.MapMethods("/x", methods, () => TypedResults.Ok());

    private static IReadOnlyList<string> Writes(Action<RouteGroupBuilder> map) =>
        EndpointGuard.WriteViolations(Build(map), None);

    private static IReadOnlyList<string> Tenancy(Action<RouteGroupBuilder> map) =>
        EndpointGuard.TenantViolations(Build(map), None, None);

    private static List<Endpoint> Build(Action<RouteGroupBuilder> map)
    {
        var app = WebApplication.CreateSlimBuilder().Build();
        map(app.MapGroup("/api"));
        return [.. ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints)];
    }
}

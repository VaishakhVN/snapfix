using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Security;

public sealed class RoleTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Owner_may_manage_shop_configuration()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);

        Assert.True(await MayManageAsync(shop.OwnerEmail));
    }

    [Fact]
    public async Task Staff_may_not_manage_shop_configuration()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);

        Assert.False(await MayManageAsync(await shop.AddStaffAsync(fixture.Api.Services)));
    }

    [Fact]
    public async Task Anonymous_users_may_not_manage_shop_configuration() =>
        Assert.False(await MayManageAsync(new ClaimsPrincipal(new ClaimsIdentity())));

    [Fact]
    public async Task An_unauthenticated_identity_with_the_owner_role_may_not_manage_shop_configuration() =>
        Assert.False(await MayManageAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, Roles.Owner)]))));

    [Fact]
    public async Task Staff_can_sign_in_and_read_only_their_own_shop()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(await shop.AddStaffAsync(fixture.Api.Services), TestShop.DefaultPassword, Ct);

        var session = await client.Http.GetFromJsonAsync<SessionResponse>("/api/auth/me", Ct);
        using var response = await client.Http.GetAsync("/api/shop", Ct);

        Assert.Equal([Roles.Staff], session!.Roles);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(shop.TenantId, (await response.Content.ReadFromJsonAsync<ShopResponse>(Ct))!.Id);
    }

    /// <summary>Evaluates the real policy against the claims the real sign-in would issue.</summary>
    private async Task<bool> MayManageAsync(string email)
    {
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email);
        var factory = scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>();
        return await MayManageAsync(await factory.CreateAsync(user!));
    }

    private async Task<bool> MayManageAsync(ClaimsPrincipal principal)
    {
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        return (await authorization.AuthorizeAsync(principal, AuthorizationPolicies.ManageShopConfiguration)).Succeeded;
    }
}

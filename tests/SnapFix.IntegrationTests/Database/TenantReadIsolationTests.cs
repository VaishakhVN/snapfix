using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Database;

/// <summary>Runs the real endpoint filter around a probe handler, against real PostgreSQL.</summary>
public sealed class TenantReadIsolationTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("GET", "repeatable read", "on")]
    [InlineData("PUT", "read committed", "off")]
    [InlineData("DELETE", "read committed", "off")]
    public async Task Each_request_kind_gets_its_transaction_mode(string method, string isolation, string readOnly)
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);

        await RunInFilterAsync(shop, method, async db =>
        {
            Assert.Equal(isolation, await SettingAsync(db, "transaction_isolation"));
            Assert.Equal(readOnly, await SettingAsync(db, "transaction_read_only"));
        });
    }

    [Fact]
    public async Task A_commit_between_the_statements_of_a_get_does_not_change_what_it_sees()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var owner = fixture.Api.CreateApiClient();
        await owner.SignInAsync(shop, Ct);

        await RunInFilterAsync(shop, "GET", async db =>
        {
            var before = await ReadAsync(db);

            using var save = await owner.Http.PutAsJsonAsync(
                "/api/shop", new UpdateShopRequest("Saved meanwhile", "UTC", "EUR", "en", 5, 1), Ct);
            save.EnsureSuccessStatusCode();

            Assert.Equal(before, await ReadAsync(db));
        });

        Assert.Equal("Saved meanwhile", (await owner.Http.GetFromJsonAsync<ShopResponse>("/api/shop", Ct))!.Name);
    }

    [Fact]
    public async Task A_write_in_a_tenant_get_is_refused_by_the_database()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);

        await RunInFilterAsync(shop, "GET", async db =>
        {
            var error = await Assert.ThrowsAsync<PostgresException>(
                () => db.ShopProfiles.ExecuteUpdateAsync(p => p.SetProperty(x => x.Capacity, 9), Ct));
            Assert.Equal(PostgresErrorCodes.ReadOnlySqlTransaction, error.SqlState);
        }, failed: true);
    }

    private async Task RunInFilterAsync(TestShop shop, string method, Func<AppDbContext, Task> handler, bool failed = false)
    {
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(shop.TenantId);
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Method = method;
        var ran = false;

        await new TenantUnitOfWorkFilter().InvokeAsync(
            EndpointFilterInvocationContext.Create(http),
            async _ =>
            {
                await handler(scope.ServiceProvider.GetRequiredService<AppDbContext>());
                ran = true;
                return failed ? TypedResults.Problem() : TypedResults.NoContent();
            });

        Assert.True(ran);
    }

    private static async Task<(string Name, int Version)> ReadAsync(AppDbContext db)
    {
        var shop = await db.ShopProfiles.AsNoTracking().SingleAsync(Ct);
        return (shop.Name, shop.Version);
    }

    private static Task<string> SettingAsync(AppDbContext db, string name) =>
        db.Database.SqlQuery<string>($"SELECT current_setting({name}) AS \"Value\"").SingleAsync(Ct);
}

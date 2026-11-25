using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.UnitTests.Tenancy;

/// <summary>
/// The application-level tenancy guards. These checks happen before any SQL is sent, so no
/// database is needed: the context is configured for PostgreSQL but never opens a connection.
/// </summary>
public sealed class AppDbContextTenancyTests
{
    [Fact]
    public async Task Saving_an_entity_for_another_tenant_throws_before_reaching_the_database()
    {
        var current = Guid.NewGuid();
        await using var db = CreateContext(current);
        db.ShopProfiles.Add(ShopProfile.Create(Guid.NewGuid(), "Other shop", "UTC", "EUR", "en"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.SaveChangesAsync(TestContext.Current.CancellationToken));
        Assert.Contains("tenant other than the current one", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saving_a_tenant_owned_entity_without_a_tenant_context_throws()
    {
        await using var db = CreateContext(tenantId: null);
        db.ShopProfiles.Add(ShopProfile.Create(Guid.NewGuid(), "Shop", "UTC", "EUR", "en"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Queries_on_tenant_owned_entities_are_filtered_by_tenant()
    {
        using var db = CreateContext(Guid.NewGuid());

        var sql = db.ShopProfiles.ToQueryString();

        Assert.Contains("WHERE s.tenant_id = @", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Platform_entities_are_not_filtered_by_tenant()
    {
        using var db = CreateContext(Guid.NewGuid());

        var sql = db.Tenants.ToQueryString();

        Assert.DoesNotContain("WHERE", sql, StringComparison.Ordinal);
    }

    private static AppDbContext CreateContext(Guid? tenantId)
    {
        var tenant = new TenantContext();
        if (tenantId is { } id)
        {
            tenant.Set(id);
        }

        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, "Host=unused.invalid;Database=unused");
        return new AppDbContext(options.Options, tenant);
    }
}

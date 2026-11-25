using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Database;

public sealed class MigrationTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task All_migrations_are_applied_to_a_fresh_database()
    {
        await using var db = CreateMigratorContext();

        var pending = await db.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken);
        var applied = await db.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken);

        Assert.Empty(pending);
        Assert.Equal(db.Database.GetMigrations(), applied);
    }

    [Fact]
    public void Model_has_no_changes_missing_from_migrations()
    {
        using var db = CreateMigratorContext();

        Assert.False(
            db.Database.HasPendingModelChanges(),
            "The EF model changed without a migration. Run: dotnet ef migrations add <Name> --project src/SnapFix.Api");
    }

    private AppDbContext CreateMigratorContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, fixture.MigratorConnectionString);
        return new AppDbContext(options.Options, new TenantContext());
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>
/// Used only by <c>dotnet ef</c> (migrations add / bundle). The connection string is a placeholder:
/// the migration bundle receives the real one through <c>--connection</c> at deploy time.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.Configure(options, "Host=localhost;Database=snapfix;Username=snapfix_migrator");
        return new AppDbContext(options.Options, new TenantContext());
    }
}

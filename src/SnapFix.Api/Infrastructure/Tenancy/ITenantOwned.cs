namespace SnapFix.Api.Infrastructure.Tenancy;

/// <summary>
/// Marks an entity whose rows belong to exactly one shop (tenant). Tables for these entities
/// get an EF Core query filter and a PostgreSQL row-level security policy.
/// </summary>
public interface ITenantOwned
{
    Guid TenantId { get; }
}

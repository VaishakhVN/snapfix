namespace SnapFix.Api.Modules.Shops.Domain;

/// <summary>
/// A customer of SnapFix: one repair shop. This is a platform-level row (no row-level security)
/// because it has to be readable before a tenant context exists, e.g. while routing a login.
/// </summary>
public sealed class Tenant
{
    private Tenant(Guid id, DateTimeOffset createdAt)
    {
        Id = id;
        CreatedAt = createdAt;
        IsActive = true;
    }

    public Guid Id { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public bool IsActive { get; private set; }

    public static Tenant Create(DateTimeOffset now) => new(Guid.CreateVersion7(now), now.ToUniversalTime());
}

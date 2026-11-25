namespace SnapFix.Api.Infrastructure.Tenancy;

/// <summary>
/// Scoped holder for the current tenant. It is set once per scope from a trusted source
/// (the auth cookie claim, or a background job's row) and can never be changed afterwards.
/// </summary>
public sealed class TenantContext : ITenantContext
{
    private Guid? _tenantId;

    public bool IsSet => _tenantId.HasValue;

    public Guid TenantId =>
        _tenantId ?? throw new InvalidOperationException("No tenant has been set for the current scope.");

    public void Set(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        if (_tenantId.HasValue)
        {
            throw new InvalidOperationException("The tenant for this scope has already been set.");
        }

        _tenantId = tenantId;
    }
}

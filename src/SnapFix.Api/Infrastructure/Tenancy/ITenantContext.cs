namespace SnapFix.Api.Infrastructure.Tenancy;

/// <summary>The tenant (shop) that the current request or job acts on behalf of.</summary>
public interface ITenantContext
{
    bool IsSet { get; }

    /// <exception cref="InvalidOperationException">No tenant has been set for this scope.</exception>
    Guid TenantId { get; }
}

using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.Api.Modules.Identity;

/// <summary>
/// Counter devices (ADR 0013, section 1). An account is a device when its only role is Counter; an owner or staff account is never one,
/// and a disabled account is refused, as every other sign-in is (ADR 0019).
/// </summary>
internal sealed class CounterDevices(AppDbContext db, ITenantContext tenant) : ICounterDevices
{
    public async Task<bool> IsCounterDeviceAsync(Guid userId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var count = await db.Database.SqlQuery<int>(
            $"""
            SELECT count(*)::int AS "Value" FROM users u
            JOIN user_roles ur ON ur.user_id = u.id JOIN roles r ON r.id = ur.role_id
            WHERE u.tenant_id = {tenantId} AND u.id = {userId} AND u.disabled_at IS NULL AND r.name = {Roles.Counter}
              AND NOT EXISTS (
                SELECT 1 FROM user_roles x JOIN roles y ON y.id = x.role_id
                WHERE x.user_id = u.id AND y.name IN ({Roles.Owner}, {Roles.Staff}))
            """).SingleAsync(cancellationToken);
        return count > 0;
    }
}

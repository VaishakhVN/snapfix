using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.Api.Modules.Identity;

/// <summary>Users have no RLS, so the shop is a condition here.</summary>
internal sealed class StaffDirectory(AppDbContext db, ITenantContext tenant) : IStaffDirectory
{
    public async Task<IReadOnlyDictionary<Guid, string>> ReadEmailsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return await db.Set<ApplicationUser>().AsNoTracking()
            .Where(u => u.TenantId == tenantId && userIds.Contains(u.Id) && u.Email != null)
            .ToDictionaryAsync(u => u.Id, u => u.Email!, cancellationToken);
    }

    public async Task<IReadOnlyList<AssignableStaff>> ReadAssignableAsync(CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return await (
                from user in db.Set<ApplicationUser>().AsNoTracking()
                join link in db.Set<IdentityUserRole<Guid>>().AsNoTracking() on user.Id equals link.UserId
                join role in db.Set<IdentityRole<Guid>>().AsNoTracking() on link.RoleId equals role.Id
                where user.TenantId == tenantId
                    && user.DisabledAt == null
                    && !user.MustChangePassword
                    && user.Email != null
                    && (role.Name == Roles.Owner || role.Name == Roles.Staff)
                orderby user.Email
                select new AssignableStaff(user.Id, user.Email!, role.Name!))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CounterDeviceAccount>> ReadCounterDevicesAsync(CancellationToken cancellationToken)
    {
        // The definition is CounterDevices.IsCounterDeviceAsync's: the account's only role is Counter, and it is not disabled.
        var tenantId = tenant.TenantId;
        return await (
                from user in db.Set<ApplicationUser>().AsNoTracking()
                join link in db.Set<IdentityUserRole<Guid>>().AsNoTracking() on user.Id equals link.UserId
                join role in db.Set<IdentityRole<Guid>>().AsNoTracking() on link.RoleId equals role.Id
                where user.TenantId == tenantId
                    && user.DisabledAt == null
                    && user.Email != null
                    && role.Name == Roles.Counter
                    && !(
                        from other in db.Set<IdentityUserRole<Guid>>().AsNoTracking()
                        join otherRole in db.Set<IdentityRole<Guid>>().AsNoTracking() on other.RoleId equals otherRole.Id
                        where other.UserId == user.Id && (otherRole.Name == Roles.Owner || otherRole.Name == Roles.Staff)
                        select other.UserId).Any()
                orderby user.Email
                select new CounterDeviceAccount(user.Id, user.Email!))
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> TryLockAssignableAsync(Guid userId, CancellationToken cancellationToken)
    {
        // The lock comes first: the read below then sees the committed state, under Read Committed. It is taken only on this
        // shop's account, so an account ID from another shop locks nothing (users has no row-level security).
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM users WHERE id = {userId} AND tenant_id = {tenantId} FOR SHARE", cancellationToken);

        return await (
                from user in db.Set<ApplicationUser>().AsNoTracking()
                join link in db.Set<IdentityUserRole<Guid>>().AsNoTracking() on user.Id equals link.UserId
                join role in db.Set<IdentityRole<Guid>>().AsNoTracking() on link.RoleId equals role.Id
                where user.Id == userId
                    && user.TenantId == tenantId
                    && user.DisabledAt == null
                    && !user.MustChangePassword
                    && (role.Name == Roles.Owner || role.Name == Roles.Staff)
                select user.Id)
            .AnyAsync(cancellationToken);
    }
}

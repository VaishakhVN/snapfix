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
}

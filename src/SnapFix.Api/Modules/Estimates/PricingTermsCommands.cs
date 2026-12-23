using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Estimates.Domain;

namespace SnapFix.Api.Modules.Estimates;

/// <param name="Changed">Whether the terms were written. False when the version was not the current one.</param>
/// <param name="Terms">The terms as they now stand, or null when the shop has none.</param>
internal sealed record PricingTermsResult(bool Changed, PricingTerms? Terms);

/// <summary>
/// The shop's pricing terms (ADR 0026, section 3). Owners change them. Every change is recorded in the same transaction, in
/// <c>shop_pricing_terms_changes</c>, which is append-only.
/// </summary>
internal sealed class PricingTermsCommands(AppDbContext db, ITenantContext tenant, TimeProvider time)
{
    public Task<PricingTerms?> ReadAsync(CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        return db.ShopPricingTerms.AsNoTracking().SingleOrDefaultAsync(p => p.TenantId == tenantId, cancellationToken);
    }

    /// <summary>
    /// Replaces the terms. The version must be the one the owner saw: 0 to create the terms, the current pricing version to change
    /// them. A mismatch writes nothing.
    /// </summary>
    public async Task<PricingTermsResult> ChangeAsync(
        PricingTermsValues values, long expectedVersion, Guid actorUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM shop_pricing_terms WHERE tenant_id = {tenantId} FOR UPDATE", cancellationToken);
        var terms = await db.ShopPricingTerms.SingleOrDefaultAsync(p => p.TenantId == tenantId, cancellationToken);
        if ((terms?.PricingVersion ?? 0) != expectedVersion)
        {
            return new PricingTermsResult(false, terms);
        }

        var now = time.GetUtcNow();
        if (terms is null)
        {
            terms = new PricingTerms(tenantId, values);
            db.Add(terms);
            db.Add(PricingTermsChange.Record(tenantId, PricingTermsChangeAction.Created, actorUserId, now, terms.PricingVersion, null, values));
        }
        else
        {
            var before = terms.Values;
            terms.Change(values);
            db.Add(PricingTermsChange.Record(
                tenantId, PricingTermsChangeAction.Updated, actorUserId, now, terms.PricingVersion, before, values));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two creations at once: the second finds the first's row, so its version is no longer the current one.
            return new PricingTermsResult(false, terms);
        }

        return new PricingTermsResult(true, terms);
    }
}

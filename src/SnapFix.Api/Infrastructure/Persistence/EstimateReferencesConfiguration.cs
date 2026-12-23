using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Estimates.Domain;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Modules.Shops.Domain;
using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>
/// The Estimates module's keys to work orders, services and accounts, which a module may not map itself (ADR 0026, section 13).
/// </summary>
internal sealed class EstimateReferencesConfiguration :
    IEntityTypeConfiguration<Estimate>,
    IEntityTypeConfiguration<EstimateLine>,
    IEntityTypeConfiguration<PricingTermsChange>,
    IEntityTypeConfiguration<CounterApprovalSession>,
    IEntityTypeConfiguration<EstimateDecision>
{
    public void Configure(EntityTypeBuilder<Estimate> builder)
    {
        builder.HasOne<WorkOrder>().WithMany()
            .HasForeignKey(e => new { e.TenantId, e.WorkOrderId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(e => e.ConfirmedByUserId).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<EstimateLine> builder)
    {
        // A line copied from a service keeps its service's key. The service may be archived, never deleted (ADR 0026, section 4).
        builder.HasOne<ShopService>().WithMany()
            .HasForeignKey(l => new { l.TenantId, l.ServiceId }).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<PricingTermsChange> builder) =>
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(c => c.ActorUserId).OnDelete(DeleteBehavior.Restrict);

    public void Configure(EntityTypeBuilder<CounterApprovalSession> builder)
    {
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(s => s.CounterDeviceUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(s => s.StartedByUserId).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<EstimateDecision> builder)
    {
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(d => d.CounterDeviceUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(d => d.StartedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

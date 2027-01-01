using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Estimates.Domain;

namespace SnapFix.Api.Modules.Estimates.Persistence;

internal sealed class PartDemandConfiguration : IEntityTypeConfiguration<EstimatePartDemand>
{
    public void Configure(EntityTypeBuilder<EstimatePartDemand> builder)
    {
        builder.ToTable("estimate_part_demands", table =>
        {
            table.HasCheckConstraint("ck_estimate_part_demands_approved", "approved_total >= 1");
            table.HasCheckConstraint("ck_estimate_part_demands_reserved", "reserved_total >= 0 AND reserved_total <= approved_total");
            table.HasCheckConstraint("ck_estimate_part_demands_released", "released_at IS NULL OR reserved_total = 0");
        });
        builder.HasKey(d => d.Id);
        builder.HasOne<Estimate>().WithMany()
            .HasPrincipalKey(e => new { e.TenantId, e.Id, e.WorkOrderId })
            .HasForeignKey(d => new { d.TenantId, d.EstimateId, d.WorkOrderId })
            .OnDelete(DeleteBehavior.Restrict);
        // One open demand per work order and part (ADR 0027, F1). Released rows keep their history.
        builder.HasIndex(d => new { d.TenantId, d.WorkOrderId, d.PartId })
            .IsUnique()
            .HasFilter("released_at IS NULL")
            .HasDatabaseName("ux_estimate_part_demands_open");
        // The fill looks for open shortfalls of a part, oldest approval first.
        builder.HasIndex(d => new { d.TenantId, d.PartId, d.ApprovedAt })
            .HasFilter("released_at IS NULL")
            .HasDatabaseName("ix_estimate_part_demands_part_open");
    }
}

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

            // What is reserved, used and waived never adds up to more than was approved (ADR 0027, F9 and D16).
            table.HasCheckConstraint(
                "ck_estimate_part_demands_totals",
                "reserved_total >= 0 AND consumed_total >= 0 AND waived_total >= 0"
                + " AND reserved_total + consumed_total + waived_total <= approved_total");

            // Once the approval no longer holds the part, nothing stays reserved or waived. What was used stays used.
            table.HasCheckConstraint(
                "ck_estimate_part_demands_released", "released_at IS NULL OR (reserved_total = 0 AND waived_total = 0)");
            table.HasCheckConstraint("ck_estimate_part_demands_version", "version >= 1");
        });
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Version).HasDefaultValue(1L).IsConcurrencyToken();
        builder.Ignore(d => d.IsOpen);
        builder.Ignore(d => d.Shortfall);
        builder.HasOne<Estimate>().WithMany()
            .HasPrincipalKey(e => new { e.TenantId, e.Id, e.WorkOrderId })
            .HasForeignKey(d => new { d.TenantId, d.EstimateId, d.WorkOrderId })
            .OnDelete(DeleteBehavior.Restrict);

        // One row per work order and part, over every estimate the work order has (ADR 0027, F1).
        builder.HasIndex(d => new { d.TenantId, d.WorkOrderId, d.PartId })
            .IsUnique()
            .HasDatabaseName("ux_estimate_part_demands_work_order_part");

        // The fill looks for open shortfalls of a part, oldest approval first.
        builder.HasIndex(d => new { d.TenantId, d.PartId, d.ApprovedAt })
            .HasFilter("released_at IS NULL")
            .HasDatabaseName("ix_estimate_part_demands_part_open");
    }
}

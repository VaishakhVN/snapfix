using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Estimates.Domain;

namespace SnapFix.Api.Modules.Estimates.Persistence;

/// <summary>
/// The counter approval tables (ADR 0026, sections 10, 11, 13 and 18). A session is updated only to close it; a decision is never
/// changed. The triggers, the row-level security and the device's foreign key are in the M9CounterApprovals migration.
/// </summary>
internal sealed class CounterApprovalSessionConfiguration : IEntityTypeConfiguration<CounterApprovalSession>
{
    public void Configure(EntityTypeBuilder<CounterApprovalSession> builder)
    {
        builder.ToTable("counter_approval_sessions", table =>
        {
            table.HasCheckConstraint(
                "ck_counter_approval_sessions_closed",
                "(closed_at IS NULL AND closed_reason IS NULL) OR (closed_at IS NOT NULL AND closed_reason IN "
                + "('Decided', 'Closed', 'Cancelled', 'Replaced', 'EstimateEnded'))");
            table.HasCheckConstraint(
                "ck_counter_approval_sessions_times", "idle_expires_at > started_at AND absolute_expires_at >= idle_expires_at");
        });

        builder.HasKey(s => new { s.TenantId, s.Id });
        builder.Property(s => s.ClosedReason).HasConversion<string>().HasMaxLength(20);

        // At most one open session per device, and at most one per estimate (ADR 0026, section 10).
        builder.HasIndex(s => new { s.TenantId, s.CounterDeviceUserId }).IsUnique().HasFilter("closed_at IS NULL")
            .HasDatabaseName("ux_counter_approval_sessions_one_open_per_device");
        builder.HasIndex(s => new { s.TenantId, s.EstimateId }).IsUnique().HasFilter("closed_at IS NULL")
            .HasDatabaseName("ux_counter_approval_sessions_one_open_per_estimate");

        // The session names its estimate with the work order, so the two cannot disagree (ADR 0026, section 13).
        builder.HasOne<Estimate>().WithMany()
            .HasPrincipalKey(e => new { e.TenantId, e.Id, e.WorkOrderId })
            .HasForeignKey(s => new { s.TenantId, s.EstimateId, s.WorkOrderId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EstimateDecisionConfiguration : IEntityTypeConfiguration<EstimateDecision>
{
    public void Configure(EntityTypeBuilder<EstimateDecision> builder)
    {
        builder.ToTable("estimate_decisions", table =>
        {
            table.HasCheckConstraint("ck_estimate_decisions_decision", "decision IN ('Approve', 'Decline')");
            table.HasCheckConstraint("ck_estimate_decisions_digest", "digest ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_estimate_decisions_currency", "currency ~ '^[A-Z]{3}$'");
            table.HasCheckConstraint(
                "ck_estimate_decisions_payable", "payable_max >= 0 AND payable_max <= 999999999999.99");
            table.HasCheckConstraint("ck_estimate_decisions_pricing_version", "pricing_version >= 1");
        });

        builder.HasKey(d => new { d.TenantId, d.Id });
        builder.Property(d => d.Decision).HasConversion<string>().HasMaxLength(10);
        builder.Property(d => d.Digest).HasMaxLength(64);
        builder.Property(d => d.Currency).HasMaxLength(3);
        builder.Property(d => d.PayableMax).HasPrecision(14, 2);

        // One decision per estimate, and one per session: a decided session answers a retry, and nothing else is written.
        builder.HasIndex(d => new { d.TenantId, d.EstimateId }).IsUnique().HasDatabaseName("ux_estimate_decisions_one_per_estimate");
        builder.HasIndex(d => new { d.TenantId, d.SessionId }).IsUnique().HasDatabaseName("ux_estimate_decisions_one_per_session");

        builder.HasOne<Estimate>().WithMany()
            .HasPrincipalKey(e => new { e.TenantId, e.Id, e.WorkOrderId })
            .HasForeignKey(d => new { d.TenantId, d.EstimateId, d.WorkOrderId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CounterApprovalSession>().WithMany()
            .HasForeignKey(d => new { d.TenantId, d.SessionId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

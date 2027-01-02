using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.Api.Modules.WorkOrders.Persistence;

internal sealed class WorkOrderConfiguration : IEntityTypeConfiguration<WorkOrder>
{
    private const string StatusList = "'Intake', 'Diagnosing', 'InRepair', 'ReadyForCollection', 'Collected', 'Closed'";

    public void Configure(EntityTypeBuilder<WorkOrder> builder)
    {
        builder.ToTable("work_orders", table =>
        {
            table.HasCheckConstraint("ck_work_orders_status", $"status IN ({StatusList})");
            table.HasCheckConstraint("ck_work_orders_reviewed", "reviewed_through_sequence >= 0");
            table.HasCheckConstraint("ck_work_orders_versions", "version >= 1 AND status_version >= 1 AND status_version <= version");
            table.HasCheckConstraint("ck_work_orders_outcome", "outcome IS NULL OR outcome IN ('Repaired', 'NotRepaired')");

            // An outcome exists exactly once the work is finished (ready, collected or closed).
            table.HasCheckConstraint(
                "ck_work_orders_outcome_finished",
                "(status IN ('ReadyForCollection', 'Collected', 'Closed')) = (outcome IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_work_orders_collected",
                "(status IN ('Collected', 'Closed')) = (collected_by_name IS NOT NULL AND collected_at IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_work_orders_collector_name",
                $"collected_by_name IS NULL OR char_length(collected_by_name) BETWEEN 1 AND {WorkOrder.MaxCollectorNameLength}");
        });
        builder.HasKey(w => new { w.TenantId, w.Id });
        builder.Property(w => w.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(w => w.Outcome).HasConversion<string>().HasMaxLength(20);
        builder.Property(w => w.CollectedByName).HasMaxLength(WorkOrder.MaxCollectorNameLength);
        builder.HasIndex(w => new { w.TenantId, w.AppointmentId }).IsUnique();
        builder.HasIndex(w => new { w.TenantId, w.CheckedInAt, w.Id });
        builder.HasIndex(w => new { w.TenantId, w.Status, w.CheckedInAt, w.Id });
        builder.HasIndex(w => new { w.TenantId, w.TechnicianUserId, w.CheckedInAt, w.Id });
    }
}

internal sealed class WorkOrderPhotoConfiguration : IEntityTypeConfiguration<WorkOrderPhoto>
{
    public void Configure(EntityTypeBuilder<WorkOrderPhoto> builder)
    {
        builder.ToTable("work_order_photos", table =>
        {
            table.HasCheckConstraint("ck_work_order_photos_position", "position >= 0");
            table.HasCheckConstraint("ck_work_order_photos_size", "width > 0 AND height > 0");
        });
        builder.HasKey(p => new { p.TenantId, p.WorkOrderId, p.PhotoId });
        builder.HasOne<WorkOrder>().WithMany()
            .HasForeignKey(p => new { p.TenantId, p.WorkOrderId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(p => new { p.TenantId, p.WorkOrderId, p.Position }).IsUnique();
    }
}

internal sealed class WorkOrderNoteConfiguration : IEntityTypeConfiguration<WorkOrderNote>
{
    public void Configure(EntityTypeBuilder<WorkOrderNote> builder)
    {
        builder.ToTable("work_order_notes", table =>
        {
            table.HasCheckConstraint("ck_work_order_notes_kind", "kind IN ('Diagnosis', 'Repair', 'General')");
            table.HasCheckConstraint("ck_work_order_notes_body", $"char_length(body) BETWEEN 1 AND {WorkOrderNote.MaxBodyLength}");

            // Version 1 is the check-in, which writes no note.
            table.HasCheckConstraint("ck_work_order_notes_version", "version >= 2");
        });
        builder.HasKey(n => new { n.TenantId, n.Id });
        builder.Property(n => n.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(n => n.Body).HasMaxLength(WorkOrderNote.MaxBodyLength);
        builder.HasOne<WorkOrder>().WithMany()
            .HasForeignKey(n => new { n.TenantId, n.WorkOrderId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(n => new { n.TenantId, n.WorkOrderId, n.Version }).IsUnique();
    }
}

internal sealed class WorkOrderEventConfiguration : IEntityTypeConfiguration<WorkOrderEvent>
{
    private const string StatusList = "'Intake', 'Diagnosing', 'InRepair', 'ReadyForCollection', 'Collected', 'Closed'";
    private const string KindList =
        "'CheckedIn', 'TechnicianAssigned', 'NoteAdded', 'StatusChanged', 'EstimateDrafted', 'EstimateChanged',"
        + " 'EstimateDiscarded', 'EstimateConfirmed', 'EstimateApproved', 'EstimateDeclined', 'EstimateWithdrawn',"
        + " 'ApprovalSent', 'ApprovalClosed', " + PartKinds;

    /// <summary>The kinds that name a stock movement (ADR 0027, D16).</summary>
    private const string PartKinds = "'PartsUsed', 'PartsReturned', 'ShortfallWaived'";

    /// <summary>The estimate fields, which a work-order kind never sets.</summary>
    private const string NoEstimateFields =
        "estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL"
        + " AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL";

    /// <summary>The work-order fields, which an estimate kind never sets.</summary>
    private const string NoWorkFields =
        "from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL"
        + " AND outcome IS NULL AND note_id IS NULL";

    /// <summary>A draft's event, or a draft's change: a draft has no terms, so it has no currency or price limit.</summary>
    private const string DraftFields =
        "estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NULL"
        + " AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL";

    /// <summary>A confirmed estimate's event: it carries the currency and the price limit, and no device.</summary>
    private const string TermsFields =
        "estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL"
        + " AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NULL";

    /// <summary>A device's event (PR 2 writes these): the same terms, and the device account that acted or owns the session.</summary>
    private const string DeviceTermsFields =
        "estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL"
        + " AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NOT NULL";

    /// <summary>
    /// A status change that names the estimate it ended (ADR 0026, section 15): a return without repair, which withdraws the approved
    /// estimate, and a closing, which completes it. It carries the terms, and no device.
    /// </summary>
    private const string NamedEstimateFields =
        "estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL"
        + " AND estimate_payable_max IS NOT NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL"
        + " AND (to_status = 'Closed' OR (to_status = 'ReadyForCollection' AND outcome = 'NotRepaired'))";

    public void Configure(EntityTypeBuilder<WorkOrderEvent> builder)
    {
        builder.ToTable("work_order_events", table =>
        {
            table.HasCheckConstraint("ck_work_order_events_kind", $"kind IN ({KindList})");
            table.HasCheckConstraint(
                "ck_work_order_events_statuses",
                $"(from_status IS NULL OR from_status IN ({StatusList})) AND (to_status IS NULL OR to_status IN ({StatusList}))");
            table.HasCheckConstraint("ck_work_order_events_outcome", "outcome IS NULL OR outcome IN ('Repaired', 'NotRepaired')");
            table.HasCheckConstraint("ck_work_order_events_estimate_number", "estimate_number IS NULL OR estimate_number >= 1");
            table.HasCheckConstraint("ck_work_order_events_estimate_version", "estimate_version IS NULL OR estimate_version >= 1");
            table.HasCheckConstraint(
                "ck_work_order_events_estimate_currency", "estimate_currency IS NULL OR estimate_currency ~ '^[A-Z]{3}$'");
            table.HasCheckConstraint(
                "ck_work_order_events_estimate_payable",
                "estimate_payable_max IS NULL OR (estimate_payable_max >= 0 AND estimate_payable_max <= 999999999999.99)");
            table.HasCheckConstraint(
                "ck_work_order_events_superseded", "estimate_superseded_number IS NULL OR estimate_superseded_number >= 1");
            table.HasCheckConstraint(
                "ck_work_order_events_closed_reason",
                "(kind = 'ApprovalClosed' AND closed_reason IS NOT NULL AND closed_reason IN ('Closed', 'Cancelled')) OR (kind <> 'ApprovalClosed' AND closed_reason IS NULL)");

            // A part event names its movement, and no other event names one.
            table.HasCheckConstraint(
                "ck_work_order_events_part_movement", $"(kind IN ({PartKinds})) = (part_movement_id IS NOT NULL)");

            // Each kind has exactly the fields it needs, so a row cannot describe a change it did not make.
            table.HasCheckConstraint(
                "ck_work_order_events_shape",
                "(kind = 'CheckedIn' AND version = 1 AND from_status IS NULL AND to_status = 'Intake' AND " + NoEstimateFields + ")"
                + " OR (kind = 'TechnicianAssigned' AND version >= 2 AND technician_before IS DISTINCT FROM technician_after AND "
                + NoEstimateFields + ")"
                + " OR (kind = 'NoteAdded' AND version >= 2 AND note_id IS NOT NULL AND " + NoEstimateFields + ")"
                + " OR (kind = 'StatusChanged' AND version >= 2 AND from_status IS NOT NULL AND to_status IS NOT NULL"
                + " AND from_status <> to_status AND (" + NoEstimateFields + " OR " + NamedEstimateFields + "))"
                + " OR (kind IN ('EstimateDrafted', 'EstimateChanged', 'EstimateDiscarded') AND version >= 2 AND "
                + DraftFields + " AND " + NoWorkFields + ")"
                + " OR (kind = 'EstimateConfirmed' AND version >= 2 AND " + TermsFields + " AND " + NoWorkFields + ")"
                + " OR (kind = 'EstimateWithdrawn' AND version >= 2 AND " + TermsFields
                + " AND estimate_superseded_number IS NULL AND " + NoWorkFields + ")"
                + " OR (kind = 'EstimateApproved' AND version >= 2 AND " + DeviceTermsFields + " AND " + NoWorkFields + ")"
                + " OR (kind IN ('EstimateDeclined', 'ApprovalSent', 'ApprovalClosed') AND version >= 2 AND "
                + DeviceTermsFields + " AND estimate_superseded_number IS NULL AND " + NoWorkFields + ")"
                + " OR (kind IN (" + PartKinds + ") AND version >= 2 AND " + NoEstimateFields + " AND " + NoWorkFields + ")");
        });
        builder.HasKey(e => new { e.TenantId, e.WorkOrderId, e.Version });
        builder.Property(e => e.Kind).HasConversion<string>().HasMaxLength(30);
        builder.Property(e => e.FromStatus).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.ToStatus).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.Outcome).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.EstimateCurrency).HasColumnType("character(3)");
        builder.Property(e => e.EstimatePayableMax).HasColumnType("numeric(14,2)");
        builder.Property(e => e.ClosedReason).HasConversion<string>().HasMaxLength(20);
        builder.HasOne<WorkOrder>().WithMany()
            .HasForeignKey(e => new { e.TenantId, e.WorkOrderId }).OnDelete(DeleteBehavior.Restrict);
    }
}

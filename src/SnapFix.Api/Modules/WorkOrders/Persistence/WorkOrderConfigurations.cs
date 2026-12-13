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

    public void Configure(EntityTypeBuilder<WorkOrderEvent> builder)
    {
        builder.ToTable("work_order_events", table =>
        {
            table.HasCheckConstraint("ck_work_order_events_kind", "kind IN ('CheckedIn', 'TechnicianAssigned', 'NoteAdded', 'StatusChanged')");
            table.HasCheckConstraint("ck_work_order_events_statuses", $"(from_status IS NULL OR from_status IN ({StatusList})) AND (to_status IS NULL OR to_status IN ({StatusList}))");
            table.HasCheckConstraint("ck_work_order_events_outcome", "outcome IS NULL OR outcome IN ('Repaired', 'NotRepaired')");

            // Each kind has exactly the fields it needs, so a row cannot describe a change it did not make.
            table.HasCheckConstraint(
                "ck_work_order_events_shape",
                "(kind = 'CheckedIn' AND version = 1 AND from_status IS NULL AND to_status = 'Intake')"
                + " OR (kind = 'TechnicianAssigned' AND version >= 2 AND technician_before IS DISTINCT FROM technician_after)"
                + " OR (kind = 'NoteAdded' AND version >= 2 AND note_id IS NOT NULL)"
                + " OR (kind = 'StatusChanged' AND version >= 2 AND from_status IS NOT NULL AND to_status IS NOT NULL AND from_status <> to_status)");
        });
        builder.HasKey(e => new { e.TenantId, e.WorkOrderId, e.Version });
        builder.Property(e => e.Kind).HasConversion<string>().HasMaxLength(30);
        builder.Property(e => e.FromStatus).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.ToStatus).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.Outcome).HasConversion<string>().HasMaxLength(20);
        builder.HasOne<WorkOrder>().WithMany()
            .HasForeignKey(e => new { e.TenantId, e.WorkOrderId }).OnDelete(DeleteBehavior.Restrict);
    }
}

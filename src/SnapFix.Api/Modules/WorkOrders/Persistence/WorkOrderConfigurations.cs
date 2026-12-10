using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.Api.Modules.WorkOrders.Persistence;

internal sealed class WorkOrderConfiguration : IEntityTypeConfiguration<WorkOrder>
{
    public void Configure(EntityTypeBuilder<WorkOrder> builder)
    {
        builder.ToTable("work_orders", table =>
        {
            table.HasCheckConstraint("ck_work_orders_status", "status IN ('Intake')");
            table.HasCheckConstraint("ck_work_orders_reviewed", "reviewed_through_sequence >= 0");
        });
        builder.HasKey(w => new { w.TenantId, w.Id });
        builder.Property(w => w.Status).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(w => new { w.TenantId, w.AppointmentId }).IsUnique();
        builder.HasIndex(w => new { w.TenantId, w.CheckedInAt, w.Id });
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

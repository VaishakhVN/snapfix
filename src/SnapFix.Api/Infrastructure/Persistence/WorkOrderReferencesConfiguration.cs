using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>
/// The WorkOrders module's keys to appointments, conversations, customers, photos and accounts, which a module may not map
/// itself (ADR 0024, ADR 0025).
/// </summary>
internal sealed class WorkOrderReferencesConfiguration :
    IEntityTypeConfiguration<WorkOrder>,
    IEntityTypeConfiguration<WorkOrderPhoto>,
    IEntityTypeConfiguration<WorkOrderNote>,
    IEntityTypeConfiguration<WorkOrderEvent>
{
    public void Configure(EntityTypeBuilder<WorkOrder> builder)
    {
        builder.HasOne<Appointment>().WithMany()
            .HasForeignKey(w => new { w.TenantId, w.AppointmentId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Conversation>().WithMany()
            .HasForeignKey(w => new { w.TenantId, w.ConversationId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Customer>().WithMany()
            .HasForeignKey(w => new { w.TenantId, w.CustomerId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(w => w.TechnicianUserId).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<WorkOrderPhoto> builder) =>
        builder.HasOne<MessagePhoto>().WithMany()
            .HasForeignKey(p => new { p.TenantId, p.PhotoId }).OnDelete(DeleteBehavior.Restrict);

    public void Configure(EntityTypeBuilder<WorkOrderNote> builder) =>
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(n => n.AuthorUserId).OnDelete(DeleteBehavior.Restrict);

    public void Configure(EntityTypeBuilder<WorkOrderEvent> builder)
    {
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(e => e.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany()
            .HasForeignKey(e => e.CounterDeviceUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

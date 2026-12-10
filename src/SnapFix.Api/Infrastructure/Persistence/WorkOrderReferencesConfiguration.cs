using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>The WorkOrders module's keys to appointments, conversations, customers and photos, which a module may not map itself (ADR 0024).</summary>
internal sealed class WorkOrderReferencesConfiguration : IEntityTypeConfiguration<WorkOrder>, IEntityTypeConfiguration<WorkOrderPhoto>
{
    public void Configure(EntityTypeBuilder<WorkOrder> builder)
    {
        builder.HasOne<Appointment>().WithMany()
            .HasForeignKey(w => new { w.TenantId, w.AppointmentId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Conversation>().WithMany()
            .HasForeignKey(w => new { w.TenantId, w.ConversationId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Customer>().WithMany()
            .HasForeignKey(w => new { w.TenantId, w.CustomerId }).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<WorkOrderPhoto> builder) =>
        builder.HasOne<MessagePhoto>().WithMany()
            .HasForeignKey(p => new { p.TenantId, p.PhotoId }).OnDelete(DeleteBehavior.Restrict);
}

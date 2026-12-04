using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>
/// The Scheduling module's keys to conversations and services, which a module may not map itself. They are why services
/// are archived and never deleted.
/// </summary>
internal sealed class SchedulingReferencesConfiguration
    : IEntityTypeConfiguration<OfferedSlot>, IEntityTypeConfiguration<Appointment>, IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<OfferedSlot> builder)
    {
        builder.HasOne<Conversation>().WithMany()
            .HasForeignKey(o => new { o.TenantId, o.ConversationId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ShopService>().WithMany()
            .HasForeignKey(o => new { o.TenantId, o.ServiceId }).OnDelete(DeleteBehavior.Restrict);
    }

    // A confirmation is sent in its appointment's own conversation.
    public void Configure(EntityTypeBuilder<Message> builder) =>
        builder.HasOne<Appointment>().WithMany()
            .HasForeignKey(m => new { m.TenantId, m.AppointmentId, m.ConversationId })
            .HasPrincipalKey(a => new { a.TenantId, a.Id, a.ConversationId })
            .OnDelete(DeleteBehavior.Restrict);

    // Its conversation is tied through its proposal.
    public void Configure(EntityTypeBuilder<Appointment> builder) =>
        builder.HasOne<ShopService>().WithMany()
            .HasForeignKey(a => new { a.TenantId, a.ServiceId }).OnDelete(DeleteBehavior.Restrict);
}

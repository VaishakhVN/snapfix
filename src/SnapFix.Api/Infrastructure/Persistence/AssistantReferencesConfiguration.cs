using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>The Assistant module's keys to conversations and shops, which a module may not map itself.</summary>
internal sealed class AssistantReferencesConfiguration
    : IEntityTypeConfiguration<IntakeRevision>, IEntityTypeConfiguration<AssistantTurn>, IEntityTypeConfiguration<AssistantSettings>
{
    public void Configure(EntityTypeBuilder<IntakeRevision> builder) =>
        builder.HasOne<Conversation>().WithMany()
            .HasForeignKey(r => new { r.TenantId, r.ConversationId }).OnDelete(DeleteBehavior.Restrict);

    public void Configure(EntityTypeBuilder<AssistantTurn> builder)
    {
        builder.HasOne<Message>().WithMany()
            .HasForeignKey(t => new { t.TenantId, t.MessageId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Conversation>().WithMany()
            .HasForeignKey(t => new { t.TenantId, t.ConversationId }).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<AssistantSettings> builder) =>
        builder.HasOne<Tenant>().WithOne().HasForeignKey<AssistantSettings>(s => s.TenantId).OnDelete(DeleteBehavior.Restrict);
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>The Assistant module's keys to conversations, which a module may not map itself.</summary>
internal sealed class AssistantReferencesConfiguration : IEntityTypeConfiguration<IntakeRevision>
{
    public void Configure(EntityTypeBuilder<IntakeRevision> builder) =>
        builder.HasOne<Conversation>().WithMany()
            .HasForeignKey(r => new { r.TenantId, r.ConversationId }).OnDelete(DeleteBehavior.Restrict);
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Assistant.Domain;

namespace SnapFix.Api.Modules.Assistant.Persistence;

internal sealed class AssistantTurnConfiguration : IEntityTypeConfiguration<AssistantTurn>
{
    public void Configure(EntityTypeBuilder<AssistantTurn> builder)
    {
        builder.ToTable("assistant_turns", table => table.HasCheckConstraint(
            "ck_assistant_turns_outcome",
            "(outcome IS NULL AND ended_at IS NULL AND handoff_reason IS NULL) OR "
            + "(outcome IS NOT NULL AND outcome IN ('Replied', 'HandedOff', 'Discarded') AND ended_at IS NOT NULL "
            + "AND (outcome = 'HandedOff') = (handoff_reason IS NOT NULL))"));
        builder.HasKey(t => new { t.TenantId, t.MessageId });
        builder.Property(t => t.Sequence).UseIdentityAlwaysColumn();
        builder.Property(t => t.Outcome).HasConversion<string>().HasMaxLength(20);
        builder.Property(t => t.HandoffReason).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(t => new { t.TenantId, t.ConversationId, t.Sequence }).IsUnique();
    }
}

internal sealed class AssistantSettingsConfiguration : IEntityTypeConfiguration<AssistantSettings>
{
    public void Configure(EntityTypeBuilder<AssistantSettings> builder)
    {
        builder.ToTable("assistant_settings");
        builder.HasKey(s => s.TenantId);
        builder.Property(s => s.TenantId).ValueGeneratedNever();
    }
}

/// <summary>The migration adds the append-only trigger, which EF Core cannot model.</summary>
internal sealed class IntakeRevisionConfiguration : IEntityTypeConfiguration<IntakeRevision>
{
    public void Configure(EntityTypeBuilder<IntakeRevision> builder)
    {
        builder.ToTable("intake_revisions", table =>
        {
            table.HasCheckConstraint("ck_intake_revisions_field", "field IN ('Device', 'Symptoms', 'PhotoObservation')");
            table.HasCheckConstraint(
                "ck_intake_revisions_author",
                "(author = 'Assistant' AND staff_user_id IS NULL AND value IS NOT NULL) OR (author = 'Staff' AND staff_user_id IS NOT NULL)");
            table.HasCheckConstraint("ck_intake_revisions_value", "value <> ''");
        });
        builder.HasKey(r => new { r.TenantId, r.Id });
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Sequence).UseIdentityAlwaysColumn();
        builder.Property(r => r.Field).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.Author).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.Value).HasMaxLength(IntakeRevision.ValueMaxLength);
        builder.HasIndex(r => new { r.TenantId, r.ConversationId, r.Sequence }).IsUnique();
    }
}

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
                "(author = 'Assistant' AND staff_user_id IS NULL AND value IS NOT NULL) OR (author = 'Staff' AND staff_user_id IS NOT NULL) "
                + "OR (author = 'Customer' AND staff_user_id IS NULL AND value IS NOT NULL AND field IN ('Device', 'Symptoms'))");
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

/// <summary>The migration adds the trigger that allows only settlement, which EF Core cannot model.</summary>
internal sealed class ModelInvocationConfiguration : IEntityTypeConfiguration<ModelInvocation>
{
    public void Configure(EntityTypeBuilder<ModelInvocation> builder)
    {
        builder.ToTable("model_invocations", table =>
        {
            table.HasCheckConstraint(
                "ck_model_invocations_charge",
                "charged_input_tokens >= 0 AND charged_output_tokens >= 0 AND charged_micros >= 0 "
                + "AND reserved_input_tokens >= 0 AND reserved_output_tokens >= 0 AND reserved_micros >= 0");
            table.HasCheckConstraint("ck_model_invocations_images", "image_count >= 0 AND image_bytes >= 0");
            table.HasCheckConstraint(
                "ck_model_invocations_settled",
                "(settled_at IS NULL) = (outcome IS NULL) AND (usage_source IS NULL OR settled_at IS NOT NULL)");
        });
        builder.HasKey(i => new { i.TenantId, i.Id });
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Property(i => i.PromptVersion).HasMaxLength(100);
        builder.Property(i => i.Provider).HasMaxLength(50);
        builder.Property(i => i.Model).HasMaxLength(100);
        builder.Property(i => i.UsageSource).HasConversion<string>().HasMaxLength(20);
        builder.Property(i => i.Outcome).HasConversion<string>().HasMaxLength(20);
        builder.Property(i => i.OutputKind).HasMaxLength(20);
        builder.Property(i => i.ToolCounts).HasColumnType("jsonb");
        builder.HasIndex(i => new { i.JobId, i.JobAttempt, i.Number }).IsUnique();
        builder.HasIndex(i => new { i.TenantId, i.SettledAt });
        builder.HasOne<AssistantTurn>().WithMany().HasForeignKey(i => new { i.TenantId, i.MessageId }).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ModelUsageCounterConfiguration : IEntityTypeConfiguration<ModelUsageCounter>
{
    public void Configure(EntityTypeBuilder<ModelUsageCounter> builder)
    {
        builder.ToTable("model_usage_counters", table => table.HasCheckConstraint(
            "ck_model_usage_counters_amounts", "input_tokens >= 0 AND output_tokens >= 0 AND micros >= 0"));
        builder.HasKey(c => new { c.TenantId, c.Period, c.StartsOn });
        builder.Property(c => c.Period).HasConversion<string>().HasMaxLength(10);
    }
}

internal sealed class PlatformModelSpendConfiguration : IEntityTypeConfiguration<PlatformModelSpend>
{
    public void Configure(EntityTypeBuilder<PlatformModelSpend> builder)
    {
        builder.ToTable("platform_model_spend", table => table.HasCheckConstraint("ck_platform_model_spend_micros", "micros >= 0"));
        builder.HasKey(s => s.Month);
    }
}

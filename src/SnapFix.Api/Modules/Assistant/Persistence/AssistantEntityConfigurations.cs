using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Assistant.Domain;

namespace SnapFix.Api.Modules.Assistant.Persistence;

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

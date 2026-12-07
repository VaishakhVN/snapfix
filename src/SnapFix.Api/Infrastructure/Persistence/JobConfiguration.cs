using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>Lives here, not with the jobs, because only persistence may know the Shops module's tenants.</summary>
internal sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    private const string Unfinished = "status IN ('Pending', 'Running')";

    public void Configure(EntityTypeBuilder<Job> builder)
    {
        builder.ToTable("jobs", table =>
        {
            table.HasCheckConstraint("ck_jobs_status", "status IN ('Pending', 'Running', 'Succeeded', 'Dead')");
            table.HasCheckConstraint("ck_jobs_attempts", $"attempts BETWEEN 0 AND {JobPolicy.MaxAttempts}");
            table.HasCheckConstraint(
                "ck_jobs_lease",
                "(status = 'Running') = (lease_token IS NOT NULL) AND (status = 'Running') = (lease_expires_at IS NOT NULL)");
            table.HasCheckConstraint("ck_jobs_finished", "(status IN ('Succeeded', 'Dead')) = (finished_at IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_jobs_resolution",
                "resolution IN ('Retried', 'Handled') AND resolved_at IS NOT NULL AND resolved_by IS NOT NULL"
                + " OR resolution IS NULL AND resolved_at IS NULL AND resolved_by IS NULL");
        });
        builder.HasKey(j => j.Id);
        builder.Property(j => j.Id).ValueGeneratedNever();
        builder.Property(j => j.Sequence).UseIdentityAlwaysColumn();
        builder.Property(j => j.Kind).HasMaxLength(100);
        builder.Property(j => j.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(j => j.Resolution).HasMaxLength(20);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(j => j.TenantId).OnDelete(DeleteBehavior.Restrict);

        // Finished jobs stay in the table, so the claim must not have to read past them.
        builder.HasIndex(j => new { j.AvailableAt, j.Sequence }).HasFilter(Unfinished);
        builder.HasIndex(j => new { j.TenantId, j.OrderingKey, j.Sequence }).HasFilter(Unfinished);
        builder.HasIndex(j => j.Sequence).IsUnique();

        // A shop's dead jobs, for the owner's status (ADR 0020), and finished jobs by age, for retention.
        builder.HasIndex(j => new { j.TenantId, j.FinishedAt }).HasFilter("status = 'Dead'");
        builder.HasIndex(j => j.FinishedAt).HasFilter("status IN ('Succeeded', 'Dead')");
    }
}

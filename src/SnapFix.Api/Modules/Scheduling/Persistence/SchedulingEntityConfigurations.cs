using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling.Persistence;

// References include tenant_id, because referential checks bypass row-level security. The keys to conversations and
// services are mapped in Infrastructure.Persistence, which may know other modules' entities.

internal static class BookingColumns
{
    public static void MapBooking<T>(
        this EntityTypeBuilder<T> builder, Expression<Func<T, BookingTime?>> time, Expression<Func<T, ServiceTerms?>> terms)
        where T : class
    {
        builder.ComplexProperty(time, t =>
        {
            t.IsRequired();
            t.Property(x => x.StartsAt).HasColumnName("starts_at");
            t.Property(x => x.EndsAt).HasColumnName("ends_at");
            t.Property(x => x.TimeZone).HasColumnName("time_zone").HasMaxLength(64);
            t.Property(x => x.StartOffsetSeconds).HasColumnName("start_offset_seconds");
            t.Property(x => x.EndOffsetSeconds).HasColumnName("end_offset_seconds");
        });
        builder.ComplexProperty(terms, t =>
        {
            t.IsRequired();
            t.Property(x => x.Name).HasColumnName("service_name").HasMaxLength(200);
            t.Property(x => x.DurationMinutes).HasColumnName("duration_minutes");
            t.ComplexProperty(x => x.Estimate, e =>
            {
                e.IsRequired();
                e.Property(x => x.Kind).HasColumnName("estimate_kind").HasConversion<string>().HasMaxLength(20);
                e.Property(x => x.Min).HasColumnName("estimate_min").HasPrecision(12, 3);
                e.Property(x => x.Max).HasColumnName("estimate_max").HasPrecision(12, 3);
                e.Property(x => x.Currency).HasColumnName("estimate_currency").HasMaxLength(3).IsFixedLength();
            });
        });
    }

    public static void AddBookingChecks<T>(this TableBuilder<T> table, string name)
        where T : class
    {
        // Subtracting gives elapsed time, whatever the clock does in between.
        table.HasCheckConstraint(
            $"ck_{name}_interval",
            "duration_minutes >= 1 AND EXTRACT(EPOCH FROM (ends_at - starts_at)) = duration_minutes * 60");
        table.HasCheckConstraint(
            $"ck_{name}_estimate",
            "(estimate_kind = 'Unpriced' AND estimate_min IS NULL AND estimate_max IS NULL AND estimate_currency IS NULL) OR "
            + "(estimate_kind = 'Priced' AND estimate_min IS NOT NULL AND estimate_max IS NOT NULL AND estimate_currency IS NOT NULL "
            + "AND estimate_min >= 0 AND estimate_min <= estimate_max AND estimate_max <= 999999999.999)");
    }
}

internal sealed class OfferedSlotConfiguration : IEntityTypeConfiguration<OfferedSlot>
{
    public void Configure(EntityTypeBuilder<OfferedSlot> builder)
    {
        builder.ToTable("offered_slots", table => table.AddBookingChecks("offered_slots"));
        builder.HasKey(o => new { o.TenantId, o.Id });
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.MapBooking(o => o.Time, o => o.Terms);

        // What a proposal's reference must match: the offer's own conversation and service.
        builder.HasAlternateKey(o => new { o.TenantId, o.Id, o.ConversationId, o.ServiceId });
    }
}

internal sealed class AppointmentProposalConfiguration : IEntityTypeConfiguration<AppointmentProposal>
{
    public void Configure(EntityTypeBuilder<AppointmentProposal> builder)
    {
        builder.ToTable("appointment_proposals", table =>
        {
            table.AddBookingChecks("appointment_proposals");
            table.HasCheckConstraint(
                "ck_appointment_proposals_status",
                "(status = 'PendingStaffReview' AND decided_by_user_id IS NULL AND decided_at IS NULL) OR "
                + "(status IN ('Confirmed', 'Rejected') AND decided_by_user_id IS NOT NULL AND decided_at IS NOT NULL) OR "
                + "(status = 'Superseded' AND decided_by_user_id IS NULL AND decided_at IS NOT NULL)");
        });
        builder.HasKey(p => new { p.TenantId, p.Id });
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
        builder.MapBooking(p => p.Time, p => p.Terms);
        builder.HasIndex(p => new { p.TenantId, p.ConversationId }).IsUnique().HasFilter("status = 'PendingStaffReview'");
        builder.HasAlternateKey(p => new { p.TenantId, p.Id, p.ConversationId });
        builder.HasOne<OfferedSlot>().WithMany()
            .HasForeignKey(p => new { p.TenantId, p.OfferedSlotId, p.ConversationId, p.ServiceId })
            .HasPrincipalKey(o => new { o.TenantId, o.Id, o.ConversationId, o.ServiceId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AppointmentConfiguration : IEntityTypeConfiguration<Appointment>
{
    public void Configure(EntityTypeBuilder<Appointment> builder)
    {
        builder.ToTable("appointments", table =>
        {
            table.AddBookingChecks("appointments");
            table.HasCheckConstraint(
                "ck_appointments_status",
                "(status = 'Confirmed' AND cancelled_by_user_id IS NULL AND cancelled_at IS NULL) OR "
                + "(status = 'Cancelled' AND cancelled_by_user_id IS NOT NULL AND cancelled_at IS NOT NULL)");
        });
        builder.HasKey(a => new { a.TenantId, a.Id });
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
        builder.MapBooking(a => a.Time, a => a.Terms);
        builder.Property(a => a.NoMessage).HasDefaultValue(false);
        builder.HasIndex(a => new { a.TenantId, a.ProposalId }).IsUnique();
        builder.HasOne<AppointmentProposal>().WithMany()
            .HasForeignKey(a => new { a.TenantId, a.ProposalId, a.ConversationId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id, p.ConversationId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

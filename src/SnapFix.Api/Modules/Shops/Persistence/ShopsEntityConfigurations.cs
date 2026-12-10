using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.Api.Modules.Shops.Persistence;

internal sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public void Configure(EntityTypeBuilder<Tenant> builder)
    {
        builder.ToTable("tenants");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
    }
}

internal sealed class ShopProfileConfiguration : IEntityTypeConfiguration<ShopProfile>
{
    public void Configure(EntityTypeBuilder<ShopProfile> builder)
    {
        builder.ToTable("shop_profiles", table =>
        {
            table.HasCheckConstraint(
                "ck_shop_profiles_capacity", $"capacity BETWEEN 1 AND {ShopProfileRules.MaxCapacity}");
            table.HasCheckConstraint("ck_shop_profiles_version", "version >= 1");
        });
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Name).HasMaxLength(ShopProfileRules.NameMaxLength);
        builder.Property(p => p.TimeZone).HasMaxLength(ShopProfileRules.TimeZoneMaxLength);
        builder.Property(p => p.Currency).HasMaxLength(3).IsFixedLength();
        builder.Property(p => p.Locale).HasMaxLength(ShopProfileRules.LocaleMaxLength);
        // The defaults also fill existing rows when the columns are added.
        builder.Property(p => p.Capacity).HasDefaultValue(ShopProfileRules.DefaultCapacity);
        builder.Property(p => p.Version).HasDefaultValue(1).IsConcurrencyToken();

        // One profile per shop.
        builder.HasIndex(p => p.TenantId).IsUnique();

        // Referenced by ShopCurrencyConstraint.
        builder.HasIndex(p => new { p.TenantId, p.Currency }).IsUnique();
        builder.HasOne<Tenant>().WithMany().HasForeignKey(p => p.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ShopScheduleConfiguration : IEntityTypeConfiguration<ShopSchedule>
{
    public void Configure(EntityTypeBuilder<ShopSchedule> builder)
    {
        builder.ToTable("shop_schedules", table =>
            table.HasCheckConstraint("ck_shop_schedules_version", "version >= 1"));
        builder.HasKey(s => s.TenantId);
        builder.Property(s => s.TenantId).ValueGeneratedNever();
        builder.HasOne<Tenant>().WithOne().HasForeignKey<ShopSchedule>(s => s.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OpeningPeriodConfiguration : IEntityTypeConfiguration<OpeningPeriodRow>
{
    public void Configure(EntityTypeBuilder<OpeningPeriodRow> builder)
    {
        builder.ToTable("opening_periods", table =>
        {
            table.HasCheckConstraint("ck_opening_periods_weekday", "weekday BETWEEN 1 AND 7");
            table.HasCheckConstraint(
                "ck_opening_periods_minutes",
                "opens_minute BETWEEN 0 AND 1439 AND closes_minute BETWEEN 1 AND 1440 AND opens_minute < closes_minute");
        });
        builder.HasKey(p => new { p.TenantId, p.Weekday, p.OpensMinute });
        builder.HasOne<ShopSchedule>().WithMany().HasForeignKey(p => p.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ShopClosureConfiguration : IEntityTypeConfiguration<ShopClosure>
{
    public void Configure(EntityTypeBuilder<ShopClosure> builder)
    {
        builder.ToTable("closures", table =>
        {
            table.HasCheckConstraint(
                "ck_closures_dates", $"last_date >= first_date AND last_date - first_date < {ClosureRules.MaxDates}");
            table.HasCheckConstraint(
                "ck_closures_minutes",
                "(start_minute IS NULL AND end_minute IS NULL) OR "
                + "(start_minute IS NOT NULL AND end_minute IS NOT NULL AND first_date = last_date AND "
                + "start_minute BETWEEN 0 AND 1439 AND end_minute BETWEEN 1 AND 1440 AND start_minute < end_minute)");
            table.HasCheckConstraint("ck_closures_version", "version >= 1");
        });
        builder.HasKey(c => new { c.TenantId, c.Id });
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Reason).HasMaxLength(ClosureRules.ReasonMaxLength);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(c => c.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ClosureChangeConfiguration : IEntityTypeConfiguration<ClosureChange>
{
    public void Configure(EntityTypeBuilder<ClosureChange> builder)
    {
        builder.ToTable("closure_changes", table =>
        {
            table.HasCheckConstraint("ck_closure_changes_action", "action IN ('Created', 'Updated', 'Deleted')");
            table.HasCheckConstraint(
                "ck_closure_changes_values",
                "(action = 'Created' AND before_first_date IS NULL AND after_first_date IS NOT NULL) OR "
                + "(action = 'Updated' AND before_first_date IS NOT NULL AND after_first_date IS NOT NULL) OR "
                + "(action = 'Deleted' AND before_first_date IS NOT NULL AND after_first_date IS NULL)");
        });
        builder.HasKey(c => new { c.TenantId, c.Id });
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Action).HasConversion<string>().HasMaxLength(10);
        builder.Property(c => c.BeforeReason).HasMaxLength(ClosureRules.ReasonMaxLength);
        builder.Property(c => c.AfterReason).HasMaxLength(ClosureRules.ReasonMaxLength);
        builder.HasIndex(c => new { c.TenantId, c.ClosureId, c.OccurredAt });
        builder.HasOne<Tenant>().WithMany().HasForeignKey(c => c.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ShopServiceConfiguration : IEntityTypeConfiguration<ShopService>
{
    public void Configure(EntityTypeBuilder<ShopService> builder)
    {
        builder.ToTable("services", table =>
        {
            table.HasCheckConstraint(
                "ck_services_duration", $"duration_minutes BETWEEN 1 AND {ServiceRules.MaxDurationMinutes}");
            // The upper bound also refuses NaN, which PostgreSQL sorts above every number.
            table.HasCheckConstraint(
                "ck_services_price",
                "(price_min IS NULL AND price_max IS NULL AND price_currency IS NULL) OR "
                + "(price_min IS NOT NULL AND price_max IS NOT NULL AND price_currency IS NOT NULL AND "
                + "price_min >= 0 AND price_min <= price_max AND price_max <= 999999999.999)");
            table.HasCheckConstraint("ck_services_version", "version >= 1");
            table.HasCheckConstraint("ck_services_archived", "archived_at IS NULL OR price_min IS NULL");
        });
        builder.HasKey(s => new { s.TenantId, s.Id });
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Name).HasMaxLength(ServiceRules.NameMaxLength);
        builder.Property(s => s.PriceMin).HasPrecision(12, 3);
        builder.Property(s => s.PriceMax).HasPrecision(12, 3);
        builder.Property(s => s.PriceCurrency).HasMaxLength(3).IsFixedLength();

        // Required even when unpriced: the currency key does not check a row without a currency.
        builder.HasOne<Tenant>().WithMany().HasForeignKey(s => s.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}

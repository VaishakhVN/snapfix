using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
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

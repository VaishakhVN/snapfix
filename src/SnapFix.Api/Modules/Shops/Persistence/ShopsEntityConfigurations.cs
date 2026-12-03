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

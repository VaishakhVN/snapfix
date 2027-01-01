using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Inventory.Domain;

namespace SnapFix.Api.Modules.Inventory.Persistence;

/// <summary>
/// The shape of the stock tables (ADR 0027). A NULL passes a CHECK, so the checks below use IS NULL where a value must be absent.
/// The case-insensitive unique SKU index and the append-only trigger are written in the migration, as the other append-only tables'
/// are.
/// </summary>
internal sealed class PartConfiguration : IEntityTypeConfiguration<Part>
{
    public void Configure(EntityTypeBuilder<Part> builder)
    {
        builder.ToTable("parts", table =>
        {
            table.HasCheckConstraint("ck_parts_sku", "sku ~ '^[A-Za-z0-9][A-Za-z0-9-]{0,39}$'");
            table.HasCheckConstraint("ck_parts_name", $"char_length(name) BETWEEN 1 AND {Part.MaxNameLength}");
            table.HasCheckConstraint("ck_parts_reorder", "reorder_level IS NULL OR reorder_level >= 0");
            table.HasCheckConstraint("ck_parts_version", "version >= 1");
        });
        builder.HasKey(p => p.Id);
        // The composite key lets a movement and a balance refer to a part of their own shop only (ADR 0027, decision 14).
        builder.HasAlternateKey(p => new { p.TenantId, p.Id });
        builder.Property(p => p.Sku).HasMaxLength(40);
        builder.Property(p => p.Name).HasMaxLength(Part.MaxNameLength);
        builder.Property(p => p.Version).IsConcurrencyToken();
        builder.Ignore(p => p.IsArchived);
    }
}

internal sealed class StockBalanceConfiguration : IEntityTypeConfiguration<StockBalance>
{
    public void Configure(EntityTypeBuilder<StockBalance> builder)
    {
        builder.ToTable("stock_balances", table =>
        {
            table.HasCheckConstraint("ck_stock_balances_on_hand", "on_hand >= 0");
            table.HasCheckConstraint("ck_stock_balances_reserved", "reserved >= 0 AND reserved <= on_hand");
            table.HasCheckConstraint("ck_stock_balances_value", "value >= 0 AND (on_hand > 0 OR value = 0)");
            table.HasCheckConstraint("ck_stock_balances_version", "version >= 1");
        });
        builder.HasKey(b => b.PartId);
        builder.HasOne<Part>().WithMany()
            .HasPrincipalKey(p => new { p.TenantId, p.Id })
            .HasForeignKey(b => new { b.TenantId, b.PartId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(b => b.Value).HasPrecision(18, 4);
        builder.Property(b => b.Version).IsConcurrencyToken();
        builder.Ignore(b => b.Available);
        builder.Ignore(b => b.AverageCost);
    }
}

internal sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> builder)
    {
        builder.ToTable("stock_movements", table =>
        {
            table.HasCheckConstraint(
                "ck_stock_movements_kind",
                "kind IN ('Receipt', 'AdjustIn', 'AdjustOut', 'WriteOff', 'Reserve', 'Release')");
            table.HasCheckConstraint("ck_stock_movements_quantity", "quantity > 0");
            table.HasCheckConstraint(
                "ck_stock_movements_link",
                "(kind IN ('Reserve', 'Release') AND work_order_id IS NOT NULL AND estimate_id IS NOT NULL)"
                + " OR (kind NOT IN ('Reserve', 'Release') AND work_order_id IS NULL AND estimate_id IS NULL)");
            table.HasCheckConstraint(
                "ck_stock_movements_cost",
                "(kind = 'Receipt' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta >= 0 AND reason IS NULL)"
                + " OR (kind = 'AdjustIn' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta >= 0 AND reason IS NOT NULL)"
                + " OR (kind IN ('AdjustOut', 'WriteOff') AND unit_cost IS NULL AND value_delta <= 0 AND reason IS NOT NULL)"
                + " OR (kind IN ('Reserve', 'Release') AND unit_cost IS NULL AND value_delta = 0 AND reason IS NULL)");
            table.HasCheckConstraint(
                "ck_stock_movements_reason",
                "reason IS NULL OR char_length(reason) BETWEEN 1 AND 200");
            table.HasCheckConstraint("ck_stock_movements_after", "on_hand_after >= 0 AND value_after >= 0");
        });
        builder.HasKey(m => m.Id);
        builder.HasOne<Part>().WithMany()
            .HasPrincipalKey(p => new { p.TenantId, p.Id })
            .HasForeignKey(m => new { m.TenantId, m.PartId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(m => m.UnitCost).HasPrecision(18, 4);
        builder.Property(m => m.ValueDelta).HasPrecision(18, 4);
        builder.Property(m => m.ValueAfter).HasPrecision(18, 4);
        builder.Property(m => m.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.Reason).HasMaxLength(200);
    }
}

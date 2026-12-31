using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SnapFix.Api.Modules.Estimates.Domain;

namespace SnapFix.Api.Modules.Estimates.Persistence;

/// <summary>
/// The shape of the estimate tables (ADR 0026). Every check is written so that a NULL cannot pass it by accident: a check
/// passes when its expression is NULL, so the nullable columns are tested with IS NULL or IS NOT DISTINCT FROM. The triggers
/// that fix a confirmed estimate are in the migration, as the other append-only tables' are.
/// </summary>
internal static class EstimateChecks
{
    /// <summary>The columns a confirmed estimate must have. Each is set together, at confirmation.</summary>
    public const string ConfirmedFields =
        "currency IS NOT NULL AND pricing_version IS NOT NULL AND tax_mode IS NOT NULL AND tax_rate_basis_points IS NOT NULL"
        + " AND tax_label IS NOT NULL AND subtotal_min IS NOT NULL AND subtotal_max IS NOT NULL AND tax_min IS NOT NULL"
        + " AND tax_max IS NOT NULL AND payable_min IS NOT NULL AND payable_max IS NOT NULL AND valid_until IS NOT NULL"
        + " AND digest IS NOT NULL AND confirmed_by_user_id IS NOT NULL AND confirmed_at IS NOT NULL";

    /// <summary>The columns a draft or a discarded draft has: none of the terms, which are set only at confirmation.</summary>
    public const string UnconfirmedFields =
        "currency IS NULL AND pricing_version IS NULL AND tax_mode IS NULL AND tax_rate_basis_points IS NULL AND tax_label IS NULL"
        + " AND subtotal_min IS NULL AND subtotal_max IS NULL AND tax_min IS NULL AND tax_max IS NULL AND payable_min IS NULL"
        + " AND payable_max IS NULL AND valid_until IS NULL AND digest IS NULL AND confirmed_by_user_id IS NULL"
        + " AND confirmed_at IS NULL";
}

internal sealed class EstimateConfiguration : IEntityTypeConfiguration<Estimate>
{
    public void Configure(EntityTypeBuilder<Estimate> builder)
    {
        builder.ToTable("estimates", table =>
        {
            table.HasCheckConstraint("ck_estimates_digest_version", "digest_version IN (1, 2)");
            table.HasCheckConstraint(
                "ck_estimates_status",
                "status IN ('Draft', 'Confirmed', 'Approved', 'Declined', 'Superseded', 'Withdrawn', 'Discarded', 'Completed')");
            table.HasCheckConstraint("ck_estimates_numbers", "number >= 1 AND version >= 1");
            table.HasCheckConstraint(
                "ck_estimates_charge",
                "charge_mode IN ('Charge', 'NoCharge') AND (no_charge_reason IS NULL OR no_charge_reason IN ('Warranty', 'Goodwill', 'Other'))");
            table.HasCheckConstraint("ck_estimates_charge_reason", "(charge_mode = 'Charge') = (no_charge_reason IS NULL)");
            table.HasCheckConstraint(
                "ck_estimates_no_charge_note",
                "(no_charge_reason IS NOT DISTINCT FROM 'Other') = (no_charge_note IS NOT NULL)"
                + " AND (no_charge_note IS NULL OR char_length(no_charge_note) BETWEEN 1 AND 200)");
            table.HasCheckConstraint("ck_estimates_currency", "currency IS NULL OR currency ~ '^[A-Z]{3}$'");
            table.HasCheckConstraint(
                "ck_estimates_pricing_terms",
                "(tax_mode IS NULL OR tax_mode IN ('Exclusive', 'Inclusive', 'None'))"
                + " AND (tax_rate_basis_points IS NULL OR tax_rate_basis_points BETWEEN 0 AND 10000)"
                + " AND (tax_label IS NULL OR char_length(tax_label) BETWEEN 1 AND 20)"
                + " AND (tax_mode IS NULL OR tax_mode <> 'None' OR tax_rate_basis_points = 0)"
                + " AND (pricing_version IS NULL OR pricing_version >= 1)");
            table.HasCheckConstraint(
                "ck_estimates_draft_has_no_terms",
                $"status NOT IN ('Draft', 'Discarded') OR ({EstimateChecks.UnconfirmedFields})");
            table.HasCheckConstraint(
                "ck_estimates_confirmed_has_terms",
                $"status IN ('Draft', 'Discarded') OR ({EstimateChecks.ConfirmedFields})");
            table.HasCheckConstraint(
                "ck_estimates_amount_caps",
                "(subtotal_max IS NULL OR subtotal_max <= 999999999999.99) AND (tax_max IS NULL OR tax_max <= 999999999999.99)"
                + " AND (payable_max IS NULL OR payable_max <= 999999999999.99)");
            table.HasCheckConstraint(
                "ck_estimates_totals",
                "(subtotal_min IS NULL OR (subtotal_min >= 0 AND subtotal_min <= subtotal_max))"
                + " AND (tax_min IS NULL OR (tax_min >= 0 AND tax_min <= tax_max))"
                + " AND (payable_min IS NULL OR (payable_min >= 0 AND payable_min <= payable_max))");
            table.HasCheckConstraint(
                "ck_estimates_charge_total",
                "status IN ('Draft', 'Discarded') OR (charge_mode = 'Charge') = (payable_max > 0)");
            table.HasCheckConstraint(
                "ck_estimates_validity",
                "valid_until IS NULL OR confirmed_at IS NULL OR valid_until > confirmed_at");
            table.HasCheckConstraint("ck_estimates_digest", "digest IS NULL OR digest ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint(
                "ck_estimates_ended",
                "(ended_at IS NULL) = (status IN ('Draft', 'Confirmed', 'Approved'))");
            table.HasCheckConstraint(
                "ck_estimates_superseded",
                "(status = 'Superseded') = (superseded_by_estimate_id IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_estimates_withdrawn",
                "(status = 'Withdrawn') = (withdrawn_reason IS NOT NULL)"
                + " AND (withdrawn_reason IS NULL OR char_length(withdrawn_reason) BETWEEN 1 AND 200)");
        });

        builder.HasKey(e => new { e.TenantId, e.Id });

        // Lets a later table (PR 2's approval) reference an estimate together with its work order (ADR 0026, section 13).
        builder.HasAlternateKey(e => new { e.TenantId, e.Id, e.WorkOrderId });
        builder.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.ChargeMode).HasConversion<string>().HasMaxLength(10);
        builder.Property(e => e.NoChargeReason).HasConversion<string>().HasMaxLength(10);
        builder.Property(e => e.NoChargeNote).HasMaxLength(200);
        builder.Property(e => e.Currency).HasColumnType("character(3)");
        builder.Property(e => e.TaxMode).HasConversion<string>().HasMaxLength(10);
        builder.Property(e => e.TaxLabel).HasMaxLength(20);
        builder.Property(e => e.SubtotalMin).HasColumnType("numeric(14,2)");
        builder.Property(e => e.SubtotalMax).HasColumnType("numeric(14,2)");
        builder.Property(e => e.TaxMin).HasColumnType("numeric(14,2)");
        builder.Property(e => e.TaxMax).HasColumnType("numeric(14,2)");
        builder.Property(e => e.PayableMin).HasColumnType("numeric(14,2)");
        builder.Property(e => e.PayableMax).HasColumnType("numeric(14,2)");
        builder.Property(e => e.Digest).HasColumnType("character(64)");
        builder.Property(e => e.DigestVersion).HasDefaultValue(1);
        builder.Property(e => e.WithdrawnReason).HasMaxLength(200);

        // The work order's foreign key is in the migration: this module may not name the WorkOrders types (ArchitectureTests).
        builder.HasIndex(e => new { e.TenantId, e.WorkOrderId, e.Number }).IsUnique()
            .HasDatabaseName("ux_estimates_work_order_number");

        // At most one draft, one confirmed and one approved estimate per work order (ADR 0026, section 6). EF Core keeps one index
        // per column list, so three declarations on the same columns would overwrite one another and leave only the last filter.
        // This index is the approved one; the migration creates ux_estimates_one_draft and ux_estimates_one_confirmed in SQL with the
        // same columns and filters, and EstimateTests reads pg_indexes to confirm all three.
        builder.HasIndex(e => new { e.TenantId, e.WorkOrderId }).IsUnique()
            .HasFilter("status = 'Approved'")
            .HasDatabaseName("ux_estimates_one_approved");

        builder.HasOne<Estimate>().WithMany()
            .HasForeignKey(e => new { e.TenantId, e.SupersededByEstimateId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EstimateLineConfiguration : IEntityTypeConfiguration<EstimateLine>
{
    public void Configure(EntityTypeBuilder<EstimateLine> builder)
    {
        builder.ToTable("estimate_lines", table =>
        {
            table.HasCheckConstraint("ck_estimate_lines_position", "position BETWEEN 1 AND 50");
            table.HasCheckConstraint("ck_estimate_lines_kind", "kind IN ('Labour', 'Other', 'Part')");
            table.HasCheckConstraint(
                "ck_estimate_lines_part",
                "(kind = 'Part') = (part_id IS NOT NULL AND part_sku IS NOT NULL) AND (part_sku IS NULL OR part_sku ~ '^[A-Za-z0-9][A-Za-z0-9-]{0,39}$')");
            table.HasCheckConstraint("ck_estimate_lines_description", "char_length(description) BETWEEN 1 AND 200");
            table.HasCheckConstraint("ck_estimate_lines_quantity", "quantity BETWEEN 1 AND 99");
            table.HasCheckConstraint("ck_estimate_lines_service", "(kind = 'Labour') = (service_id IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_estimate_lines_amounts",
                "(unit_min IS NULL) = (unit_max IS NULL)"
                + " AND (unit_min IS NULL OR (unit_min >= 0 AND unit_min <= unit_max AND unit_max <= 999999999999.99))");
            table.HasCheckConstraint(
                "ck_estimate_lines_totals",
                "(line_min IS NULL) = (unit_min IS NULL) AND (line_max IS NULL) = (unit_max IS NULL)"
                + " AND (line_min IS NULL OR (line_min = quantity * unit_min AND line_max = quantity * unit_max"
                + " AND line_max <= 999999999999.99))");
        });

        builder.HasKey(l => new { l.TenantId, l.Id });
        builder.Property(l => l.Kind).HasConversion<string>().HasMaxLength(10);
        builder.Property(l => l.Description).HasMaxLength(200);
        builder.Property(l => l.UnitMin).HasColumnType("numeric(14,2)");
        builder.Property(l => l.UnitMax).HasColumnType("numeric(14,2)");
        builder.Property(l => l.LineMin).HasColumnType("numeric(14,2)");
        builder.Property(l => l.LineMax).HasColumnType("numeric(14,2)");
        builder.HasIndex(l => new { l.TenantId, l.EstimateId, l.Position }).IsUnique();
        builder.HasOne<Estimate>().WithMany()
            .HasForeignKey(l => new { l.TenantId, l.EstimateId })
            .OnDelete(DeleteBehavior.Restrict);

        // A part line names a part of its own shop. The key is skipped when the part is absent (a labour or other line).
        builder.Property(l => l.PartSku).HasMaxLength(40);
        builder.HasOne<SnapFix.Api.Modules.Inventory.Domain.Part>().WithMany()
            .HasPrincipalKey(p => new { p.TenantId, p.Id })
            .HasForeignKey(l => new { l.TenantId, l.PartId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PricingTermsConfiguration : IEntityTypeConfiguration<PricingTerms>
{
    public void Configure(EntityTypeBuilder<PricingTerms> builder)
    {
        builder.ToTable("shop_pricing_terms", table =>
        {
            table.HasCheckConstraint("ck_shop_pricing_terms_mode", "tax_mode IN ('Exclusive', 'Inclusive', 'None')");
            table.HasCheckConstraint("ck_shop_pricing_terms_rate", "tax_rate_basis_points BETWEEN 0 AND 10000");
            table.HasCheckConstraint("ck_shop_pricing_terms_none", "tax_mode <> 'None' OR tax_rate_basis_points = 0");
            table.HasCheckConstraint("ck_shop_pricing_terms_label", "char_length(tax_label) BETWEEN 1 AND 20");
            table.HasCheckConstraint("ck_shop_pricing_terms_version", "pricing_version >= 1");
        });
        builder.HasKey(p => p.TenantId);
        builder.Property(p => p.TaxMode).HasConversion<string>().HasMaxLength(10);
        builder.Property(p => p.TaxLabel).HasMaxLength(20);
    }
}

internal sealed class PricingTermsChangeConfiguration : IEntityTypeConfiguration<PricingTermsChange>
{
    public void Configure(EntityTypeBuilder<PricingTermsChange> builder)
    {
        builder.ToTable("shop_pricing_terms_changes", table =>
        {
            table.HasCheckConstraint("ck_shop_pricing_terms_changes_action", "action IN ('Created', 'Updated')");
            table.HasCheckConstraint("ck_shop_pricing_terms_changes_version", "pricing_version >= 1");
            table.HasCheckConstraint(
                "ck_shop_pricing_terms_changes_before",
                "(action = 'Created') = (before_tax_mode IS NULL AND before_tax_rate_basis_points IS NULL AND before_tax_label IS NULL)"
                + " AND (before_tax_rate_basis_points IS NULL OR before_tax_rate_basis_points BETWEEN 0 AND 10000)"
                + " AND (before_tax_label IS NULL OR char_length(before_tax_label) BETWEEN 1 AND 20)");
            table.HasCheckConstraint(
                "ck_shop_pricing_terms_changes_after",
                "after_tax_mode IN ('Exclusive', 'Inclusive', 'None') AND after_tax_rate_basis_points BETWEEN 0 AND 10000"
                + " AND char_length(after_tax_label) BETWEEN 1 AND 20");
        });
        builder.HasKey(c => new { c.TenantId, c.Id });
        builder.Property(c => c.Action).HasConversion<string>().HasMaxLength(10);
        builder.Property(c => c.BeforeTaxMode).HasConversion<string>().HasMaxLength(10);
        builder.Property(c => c.AfterTaxMode).HasConversion<string>().HasMaxLength(10);
        builder.Property(c => c.BeforeTaxLabel).HasMaxLength(20);
        builder.Property(c => c.AfterTaxLabel).HasMaxLength(20);
        builder.HasIndex(c => new { c.TenantId, c.OccurredAt });
    }
}

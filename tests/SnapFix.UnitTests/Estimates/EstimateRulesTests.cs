using System.Globalization;
using SnapFix.Api.Modules.Estimates.Domain;

namespace SnapFix.UnitTests.Estimates;

/// <summary>The validation rules of pricing terms, lines, charges and confirmation (ADR 0026, decisions 2, 3, 5 and 7).</summary>
public sealed class EstimateRulesTests
{
    private static decimal Dec(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);

    private static LineDraft Other(string description = "Screen", int quantity = 1, string? min = "10.00", string? max = "10.00") =>
        new(LineKind.Other, description, null, quantity, min is null ? null : Dec(min), max is null ? null : Dec(max));

    [Theory]
    [InlineData(TaxMode.Exclusive, 0, "VAT", false)]
    [InlineData(TaxMode.Exclusive, 10000, "VAT", false)]
    [InlineData(TaxMode.Exclusive, -1, "VAT", true)]
    [InlineData(TaxMode.Exclusive, 10001, "VAT", true)]
    [InlineData(TaxMode.None, 0, "No tax", false)]
    [InlineData(TaxMode.None, 1, "No tax", true)]
    [InlineData(TaxMode.Exclusive, 2000, "", true)]
    [InlineData(TaxMode.Exclusive, 2000, "   ", true)]
    [InlineData(TaxMode.Exclusive, 2000, "12345678901234567890", false)]
    [InlineData(TaxMode.Exclusive, 2000, "123456789012345678901", true)]
    public void Pricing_terms_need_a_rate_from_0_to_10000_a_label_of_1_to_20_and_no_rate_without_tax(
        TaxMode mode, int rate, string label, bool refused) =>
        Assert.Equal(refused, EstimateRules.PricingTermsErrors(mode, rate, label).Count > 0);

    [Fact]
    public void A_valid_line_has_no_errors()
    {
        Assert.Empty(EstimateRules.LineErrors(Other(), 0));
        Assert.Empty(EstimateRules.LineErrors(Other(min: null, max: null), 0));
    }

    [Theory]
    [InlineData("", 1, "10.00", "10.00", "lines[0].description")]
    [InlineData("   ", 1, "10.00", "10.00", "lines[0].description")]
    [InlineData("x", 0, "10.00", "10.00", "lines[0].quantity")]
    [InlineData("x", 100, "10.00", "10.00", "lines[0].quantity")]
    [InlineData("x", 1, "10.00", null, "lines[0].unitMax")]
    [InlineData("x", 1, "10.001", "10.001", "lines[0].unitMin")]
    [InlineData("x", 1, "11.00", "10.00", "lines[0].unitMin")]
    [InlineData("x", 1, "-1.00", "10.00", "lines[0].unitMin")]
    public void A_line_needs_a_description_quantity_and_amounts_within_limits(
        string description, int quantity, string min, string? max, string field)
    {
        var errors = EstimateRules.LineErrors(Other(description, quantity, min, max), 0);

        Assert.True(errors.ContainsKey(field), $"expected an error on {field}");
    }

    [Fact]
    public void A_description_of_200_characters_is_allowed_and_201_is_not()
    {
        Assert.Empty(EstimateRules.LineErrors(Other(new string('x', 200)), 0));
        Assert.Contains("lines[0].description", EstimateRules.LineErrors(Other(new string('x', 201)), 0).Keys);
    }

    [Fact]
    public void The_largest_line_total_that_fits_the_column_is_allowed()
    {
        var line = Other(quantity: 2, min: "499999999999.99", max: "499999999999.99");
        Assert.Empty(EstimateRules.LineErrors(line, 0));
        Assert.True(EstimateRules.LineTotalFits(line));
    }

    [Fact]
    public void A_line_total_above_the_cap_is_refused_as_incomplete_not_as_a_field_error()
    {
        // A unit amount inside the column can still overflow once it is multiplied (ADR 0026, section 3). That is an estimate
        // that cannot be completed (422), so the field check stays silent and LineTotalFits refuses it.
        var line = Other(quantity: 2, min: "500000000000.00", max: "500000000000.00");
        Assert.Empty(EstimateRules.LineErrors(line, 0));
        Assert.False(EstimateRules.LineTotalFits(line));
    }

    [Fact]
    public void A_line_without_amounts_has_no_total_to_refuse()
    {
        Assert.True(EstimateRules.LineTotalFits(Other(min: null, max: null)));
    }

    [Fact]
    public void A_charge_has_no_reason_and_no_note()
    {
        Assert.Empty(EstimateRules.ChargeErrors(ChargeMode.Charge, null, null));
        Assert.Contains("noChargeReason", EstimateRules.ChargeErrors(ChargeMode.Charge, NoChargeReason.Warranty, null).Keys);
        Assert.Contains("noChargeNote", EstimateRules.ChargeErrors(ChargeMode.Charge, null, "note").Keys);
    }

    [Fact]
    public void A_no_charge_needs_a_reason_and_only_the_other_reason_takes_a_note()
    {
        Assert.Contains("noChargeReason", EstimateRules.ChargeErrors(ChargeMode.NoCharge, null, null).Keys);
        Assert.Empty(EstimateRules.ChargeErrors(ChargeMode.NoCharge, NoChargeReason.Warranty, null));
        Assert.Empty(EstimateRules.ChargeErrors(ChargeMode.NoCharge, NoChargeReason.Goodwill, null));
        Assert.Contains("noChargeNote", EstimateRules.ChargeErrors(ChargeMode.NoCharge, NoChargeReason.Warranty, "x").Keys);
    }

    [Theory]
    [InlineData(NoChargeReason.Other, null, true)]
    [InlineData(NoChargeReason.Other, "   ", true)]
    [InlineData(NoChargeReason.Other, "customer's own note", false)]
    public void An_other_reason_needs_a_note_of_text(NoChargeReason reason, string? note, bool refused) =>
        Assert.Equal(refused, EstimateRules.ChargeErrors(ChargeMode.NoCharge, reason, note).ContainsKey("noChargeNote"));

    [Theory]
    [InlineData(200, false)]
    [InlineData(201, true)]
    public void A_no_charge_note_is_at_most_200_characters(int length, bool refused) =>
        Assert.Equal(
            refused,
            EstimateRules.ChargeErrors(ChargeMode.NoCharge, NoChargeReason.Other, new string('n', length)).ContainsKey("noChargeNote"));

    [Theory]
    [InlineData("10.00", "10.00", true)]
    [InlineData("10.005", "10.00", false)]
    [InlineData("10.00", "10.001", false)]
    public void A_copied_price_is_copied_only_when_it_has_at_most_two_places(string min, string max, bool copyable) =>
        Assert.Equal(copyable, EstimateRules.PriceCanBeCopied(Dec(min), Dec(max)));

    [Fact]
    public void A_price_on_request_copies_no_amounts()
    {
        Assert.True(EstimateRules.PriceCanBeCopied(null, null));
    }

    [Fact]
    public void Confirmation_needs_one_to_fifty_lines_each_with_amounts()
    {
        var priced = (UnitMin: (decimal?)1m, UnitMax: (decimal?)1m);
        var unpriced = (UnitMin: (decimal?)null, UnitMax: (decimal?)null);

        Assert.False(EstimateRules.LinesCanBeConfirmed([]));
        Assert.True(EstimateRules.LinesCanBeConfirmed([priced]));
        Assert.False(EstimateRules.LinesCanBeConfirmed([priced, unpriced]));
        Assert.False(EstimateRules.LinesCanBeConfirmed(Enumerable.Repeat(priced, 51).ToArray()));
        Assert.True(EstimateRules.LinesCanBeConfirmed(Enumerable.Repeat(priced, 50).ToArray()));
    }

    [Theory]
    [InlineData(ChargeMode.Charge, "0", false)]
    [InlineData(ChargeMode.Charge, "0.01", true)]
    [InlineData(ChargeMode.NoCharge, "0", true)]
    [InlineData(ChargeMode.NoCharge, "0.01", false)]
    public void A_charge_is_above_zero_and_a_no_charge_is_zero(ChargeMode mode, string payable, bool matches) =>
        Assert.Equal(matches, EstimateRules.ChargeMatchesTotal(mode, Dec(payable)));

    [Fact]
    public void Validity_is_after_the_confirmation_and_no_more_than_the_maximum_ahead()
    {
        var now = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

        Assert.False(EstimateRules.ValidityAllowed(now, now, 30));
        Assert.True(EstimateRules.ValidityAllowed(now, now.AddSeconds(1), 30));
        Assert.True(EstimateRules.ValidityAllowed(now, now.AddDays(30), 30));
        Assert.False(EstimateRules.ValidityAllowed(now, now.AddDays(30).AddSeconds(1), 30));
        Assert.False(EstimateRules.ValidityAllowed(now, now.AddSeconds(-1), 30));
    }

    [Fact]
    public void The_maximum_validity_is_a_setting_and_the_default_is_30_days()
    {
        var now = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

        Assert.Equal(30, EstimateRules.DefaultMaxValidityDays);
        Assert.False(EstimateRules.ValidityAllowed(now, now.AddDays(8), 7));
        Assert.True(EstimateRules.ValidityAllowed(now, now.AddDays(7), 7));
    }

    [Fact]
    public void Validity_is_stored_to_the_second_in_utc()
    {
        var local = new DateTimeOffset(2026, 12, 12, 10, 0, 0, 750, TimeSpan.FromHours(1));

        Assert.Equal(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero), EstimateRules.ToWholeSecondUtc(local));
    }

    [Fact]
    public void Totals_fit_the_columns_up_to_the_largest_amount_and_no_further()
    {
        var fits = new EstimateTotals(
            new AmountRange(0m, EstimateMoney.MaxAmount),
            new AmountRange(0m, 0m),
            new AmountRange(0m, EstimateMoney.MaxAmount));
        var overflows = fits with { Payable = new AmountRange(0m, EstimateMoney.MaxAmount + 0.01m) };

        Assert.True(EstimateRules.TotalsFitColumns(fits));
        Assert.False(EstimateRules.TotalsFitColumns(overflows));
    }
}

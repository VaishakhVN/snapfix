using SnapFix.Api.Modules.Estimates.Domain;

namespace SnapFix.UnitTests.Estimates;

/// <summary>The tax and total formulas (ADR 0026, decision 3, with the decimal rule), at their boundaries.</summary>
public sealed class EstimateMoneyTests
{
    /// <summary>An amount written in the invariant culture, so that the test reads the same on any machine.</summary>
    private static decimal Dec(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(0, "100.00", "0.00")]
    [InlineData(2000, "0.00", "0.00")]
    [InlineData(2000, "100.00", "20.00")]
    [InlineData(5000, "0.05", "0.03")]
    [InlineData(5000, "0.01", "0.01")]
    [InlineData(4999, "0.01", "0.00")]
    [InlineData(10000, "0.01", "0.01")]
    public void Exclusive_tax_is_the_rate_on_the_total_rounded_half_away_from_zero(int rate, string total, string expected) =>
        Assert.Equal(Dec(expected), EstimateMoney.Tax(TaxMode.Exclusive, rate, Dec(total)));

    [Theory]
    [InlineData(2000, "1.00", "0.17")]
    [InlineData(0, "1.00", "0.00")]
    [InlineData(0, "0.00", "0.00")]
    [InlineData(2000, "0.00", "0.00")]
    [InlineData(10000, "0.03", "0.01")]
    [InlineData(10000, "3.00", "1.50")]
    [InlineData(1000, "1.00", "0.09")]
    public void Inclusive_tax_is_the_total_less_its_net_rounded_half_away_from_zero(int rate, string total, string expected) =>
        Assert.Equal(Dec(expected), EstimateMoney.Tax(TaxMode.Inclusive, rate, Dec(total)));

    [Theory]
    [InlineData(0)]
    [InlineData(2000)]
    [InlineData(10000)]
    public void No_tax_is_zero_whatever_the_rate(int rate) =>
        Assert.Equal(0m, EstimateMoney.Tax(TaxMode.None, rate, 123.45m));

    [Fact]
    public void Net_of_a_total_at_zero_rate_is_the_total() =>
        Assert.Equal(12.34m, EstimateMoney.Net(0, 12.34m));

    [Fact]
    public void Exclusive_totals_add_tax_to_the_subtotal_for_both_bounds()
    {
        var totals = EstimateMoney.Totals(TaxMode.Exclusive, 2000, new AmountRange(100m, 200m));

        Assert.Equal(new AmountRange(100m, 200m), totals.Subtotal);
        Assert.Equal(new AmountRange(20m, 40m), totals.Tax);
        Assert.Equal(new AmountRange(120m, 240m), totals.Payable);
    }

    [Fact]
    public void Inclusive_totals_pay_the_subtotal_and_take_the_tax_out_of_it_for_both_bounds()
    {
        var totals = EstimateMoney.Totals(TaxMode.Inclusive, 2000, new AmountRange(120m, 240m));

        Assert.Equal(new AmountRange(20m, 40m), totals.Tax);
        Assert.Equal(new AmountRange(120m, 240m), totals.Payable);
    }

    [Fact]
    public void No_tax_totals_pay_the_subtotal()
    {
        var totals = EstimateMoney.Totals(TaxMode.None, 0, new AmountRange(5m, 9m));

        Assert.Equal(new AmountRange(0m, 0m), totals.Tax);
        Assert.Equal(new AmountRange(5m, 9m), totals.Payable);
    }

    [Theory]
    [InlineData("1.00", true)]
    [InlineData("0.5", true)]
    [InlineData("0", true)]
    [InlineData("1.005", false)]
    [InlineData("0.001", false)]
    public void An_amount_has_at_most_two_places_only_when_storing_it_rounds_nothing(string amount, bool expected) =>
        Assert.Equal(expected, EstimateMoney.HasTwoPlacesOrFewer(Dec(amount)));
}

using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.UnitTests.Shops;

public sealed class ServiceRulesTests
{
    [Fact]
    public void No_prices_means_price_on_request_which_is_not_the_same_as_free()
    {
        Assert.Empty(ServiceRules.Validate("Repair", 30, null, null, null, out var onRequest));
        Assert.Empty(ServiceRules.Validate("Repair", 30, "0", "0", "EUR", out var free));

        Assert.Null(onRequest);
        Assert.Equal(new ServicePrice(0m, 0m, "EUR"), free);
    }

    [Theory]
    [InlineData("50", "50", 50, 50)]   // fixed
    [InlineData("50", "90.5", 50, 90.5)] // range
    [InlineData("0", "25", 0, 25)]
    public void Fixed_prices_and_bounded_ranges_are_accepted(string min, string max, double expectedMin, double expectedMax)
    {
        Assert.Empty(ServiceRules.Validate("Repair", 30, min, max, "USD", out var price));

        Assert.Equal(new ServicePrice((decimal)expectedMin, (decimal)expectedMax, "USD"), price);
    }

    [Theory]
    [InlineData("50", null, "USD", "priceMax")]  // "from 50" has no upper bound
    [InlineData(null, "50", "USD", "priceMin")]
    [InlineData("90", "50", "USD", "priceMax")]
    [InlineData("-1", "50", "USD", "priceMin")]
    [InlineData("50", "50", null, "currency")]
    [InlineData("50", "50", "ZZZ", "currency")]
    [InlineData(null, null, "USD", "currency")]
    public void One_sided_reversed_negative_and_currency_mismatched_prices_are_rejected(
        string? min, string? max, string? currency, string field)
    {
        var errors = ServiceRules.Validate("Repair", 30, min, max, currency, out var price);

        Assert.Equal([field], errors.Keys);
        Assert.Null(price);
    }

    [Theory]
    [InlineData("JPY", "50", true)]
    [InlineData("JPY", "50.0", false)]
    [InlineData("USD", "50.99", true)]
    [InlineData("USD", "50.9", true)]
    [InlineData("USD", "50.990", false)] // excess precision is refused even when it would round cleanly
    [InlineData("KWD", "50.999", true)]
    [InlineData("KWD", "50.9999", false)]
    [InlineData("USD", "999999999.99", true)]
    [InlineData("KWD", "999999999.999", true)]
    [InlineData("USD", "1000000000", false)]
    [InlineData("USD", "49,90", false)]
    [InlineData("USD", "1,000", false)]
    [InlineData("USD", "1e3", false)]
    [InlineData("USD", "+5", false)]
    [InlineData("USD", "-0", false)]
    [InlineData("USD", " 5", false)]
    [InlineData("USD", "5 ", false)]
    [InlineData("USD", "5\n", false)]
    [InlineData("USD", "05", false)]
    [InlineData("USD", ".5", false)]
    [InlineData("USD", "5.", false)]
    [InlineData("USD", "", false)]
    [InlineData("USD", "NaN", false)]
    [InlineData("USD", "٥", false)] // an Arabic-Indic digit
    public void The_original_text_is_checked_for_format_precision_and_bounds(string currency, string amount, bool valid)
    {
        var errors = ServiceRules.Validate("Repair", 30, amount, amount, currency, out var price);

        Assert.Equal(valid, errors.Count == 0);
        Assert.Equal(valid, price is not null);
    }

    [Theory]
    [InlineData("JPY", "50")]
    [InlineData("USD", "50.00")]
    [InlineData("KWD", "50.000")]
    public void Amounts_are_formatted_at_the_currencys_precision(string currency, string expected) =>
        Assert.Equal(expected, ServiceRules.Format(50.000m, currency));

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(1440, true)]
    [InlineData(1441, false)]
    public void Durations_are_limited_to_one_day(int minutes, bool valid) =>
        Assert.Equal(valid, ServiceRules.Validate("Repair", minutes, null, null, null, out _).Count == 0);

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("two\nlines")]
    public void Invalid_names_are_rejected(string? name) =>
        Assert.Equal(["name"], ServiceRules.Validate(name, 30, null, null, null, out _).Keys);

    [Fact]
    public void Names_are_limited_to_200_characters()
    {
        Assert.Empty(ServiceRules.Validate(new string('x', 200), 30, null, null, null, out _));
        Assert.Equal(["name"], ServiceRules.Validate(new string('x', 201), 30, null, null, null, out _).Keys);
    }
}

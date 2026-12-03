using SnapFix.Api.Modules.Shops.Domain;

namespace SnapFix.UnitTests.Shops;

public sealed class ShopProfileTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Theory]
    [InlineData("America/Chicago", "USD", "en-US")]
    [InlineData("Europe/London", "GBP", "en-GB")]
    [InlineData("Asia/Kolkata", "INR", "hi-IN")]
    [InlineData("Australia/Sydney", "AUD", "en-AU")]
    public void Valid_regional_settings_are_accepted(string timeZone, string currency, string locale)
    {
        var profile = ShopProfile.Create(TenantId, "  Fix It Fast  ", timeZone, currency, locale);

        Assert.Equal(TenantId, profile.TenantId);
        Assert.Equal("Fix It Fast", profile.Name);
        Assert.Equal(timeZone, profile.TimeZone);
        Assert.Equal(currency, profile.Currency);
        Assert.Equal(locale, profile.Locale);
    }

    [Theory]
    [InlineData("Not/AZone")]
    [InlineData("Pacific Standard Time")] // a Windows id, not IANA
    [InlineData("")]
    public void Unknown_or_non_IANA_time_zones_are_rejected(string timeZone) =>
        Assert.Throws<ArgumentException>(() => ShopProfile.Create(TenantId, "Shop", timeZone, "EUR", "en"));

    [Theory]
    [InlineData("usd")]
    [InlineData("EURO")]
    [InlineData("")]
    public void Malformed_currency_codes_are_rejected(string currency) =>
        Assert.Throws<ArgumentException>(() => ShopProfile.Create(TenantId, "Shop", "UTC", currency, "en"));

    [Fact]
    public void Unknown_locales_are_rejected() =>
        Assert.Throws<ArgumentException>(() => ShopProfile.Create(TenantId, "Shop", "UTC", "EUR", "xx-NOTREAL"));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_names_are_rejected(string name) =>
        Assert.Throws<ArgumentException>(() => ShopProfile.Create(TenantId, name, "UTC", "EUR", "en"));

    [Fact]
    public void Overlong_names_are_rejected() =>
        Assert.Throws<ArgumentException>(
            () => ShopProfile.Create(TenantId, new string('x', ShopProfileRules.NameMaxLength + 1), "UTC", "EUR", "en"));

    [Theory]
    [InlineData("ZZZ")] // well-formed but not a currency
    [InlineData("XAU")] // a precious metal
    [InlineData("CLF")] // a unit of account
    [InlineData(null)]
    public void Unsupported_currencies_are_rejected(string? currency) =>
        Assert.Throws<ArgumentException>(() => ShopProfile.Create(TenantId, "Shop", "UTC", currency!, "en"));

    [Theory]
    [InlineData("JPY")]
    [InlineData("USD")]
    [InlineData("KWD")]
    public void Currencies_with_zero_two_and_three_decimals_are_supported(string currency) =>
        Assert.Equal(currency, ShopProfile.Create(TenantId, "Shop", "UTC", currency, "en").Currency);

    [Theory]
    [InlineData("UTC+05")] // NodaTime would resolve this fixed offset, but it is not an IANA zone
    [InlineData("europe/london")]
    [InlineData(" Europe/London")]
    [InlineData(null)]
    public void Only_exact_IANA_zone_ids_are_accepted(string? timeZone) =>
        Assert.Throws<ArgumentException>(() => ShopProfile.Create(TenantId, "Shop", timeZone!, "EUR", "en"));

    [Fact]
    public void New_profiles_start_with_capacity_one_and_version_one()
    {
        var profile = ShopProfile.Create(TenantId, "Shop", "UTC", "EUR", "en");

        Assert.Equal(1, profile.Capacity);
        Assert.Equal(1, profile.Version);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void Updating_replaces_every_setting_and_advances_the_version(int capacity)
    {
        var profile = ShopProfile.Create(TenantId, "Shop", "UTC", "EUR", "en");

        profile.Update(" New name ", "Asia/Tokyo", "JPY", "ja-jp", capacity);

        Assert.Equal("New name", profile.Name);
        Assert.Equal("Asia/Tokyo", profile.TimeZone);
        Assert.Equal("JPY", profile.Currency);
        Assert.Equal("ja-JP", profile.Locale);
        Assert.Equal(capacity, profile.Capacity);
        Assert.Equal(2, profile.Version);
        Assert.Equal(TenantId, profile.TenantId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public void An_invalid_update_changes_nothing(int capacity)
    {
        var profile = ShopProfile.Create(TenantId, "Shop", "UTC", "EUR", "en");

        Assert.Throws<ArgumentException>(() => profile.Update("New name", "Asia/Tokyo", "JPY", "ja-JP", capacity));

        Assert.Equal("Shop", profile.Name);
        Assert.Equal(1, profile.Capacity);
        Assert.Equal(1, profile.Version);
    }

    [Fact]
    public void Profile_requires_a_tenant() =>
        Assert.Throws<ArgumentException>(() => ShopProfile.Create(Guid.Empty, "Shop", "UTC", "EUR", "en"));
}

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
            () => ShopProfile.Create(TenantId, new string('x', ShopProfile.NameMaxLength + 1), "UTC", "EUR", "en"));

    [Fact]
    public void Profile_requires_a_tenant() =>
        Assert.Throws<ArgumentException>(() => ShopProfile.Create(Guid.Empty, "Shop", "UTC", "EUR", "en"));
}

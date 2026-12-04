using NodaTime;
using SnapFix.Api.Modules.Scheduling;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.UnitTests.Scheduling;

public sealed class ConfirmationTextTests
{
    [Theory]
    [InlineData(0, "Sunday, 25 October 2026, 02:15 (UTC+02:00) to 02:15 (UTC+01:00), Europe/Berlin")]
    [InlineData(1, "Sunday, 25 October 2026, 02:15 (UTC+01:00) to 03:15 (UTC+01:00), Europe/Berlin")]
    public void The_two_occurrences_of_a_repeated_time_differ(int hoursLater, string expected) =>
        Assert.Equal(expected, Text(Instant.FromUtc(2026, 10, 25, 0, 15) + Duration.FromHours(hoursLater), ServiceEstimate.Unpriced)[2]);

    public static TheoryData<decimal?, decimal?, string?, string> Estimates() => new()
    {
        { null, null, null, "Price on request. The shop confirms the final price." },
        { 0, 0, "EUR", "The shop's listed estimate: free. The shop confirms the final price." },
        { 49.9m, 49.9m, "EUR", "The shop's listed estimate: EUR 49.90. The shop confirms the final price." },
        { 0, 90, "USD", "The shop's listed estimate: USD 0.00 to 90.00. The shop confirms the final price." },
        { 5000, 8000, "JPY", "The shop's listed estimate: JPY 5000 to 8000. The shop confirms the final price." },
    };

    [Theory]
    [MemberData(nameof(Estimates))]
    public void The_estimate_is_the_accepted_one(decimal? min, decimal? max, string? currency, string expected)
    {
        var estimate = currency is null ? ServiceEstimate.Unpriced : ServiceEstimate.Priced(min!.Value, max!.Value, currency);

        Assert.Equal(expected, Text(Instant.FromUtc(2026, 6, 1, 8, 0), estimate)[3]);
    }

    private static string[] Text(Instant start, ServiceEstimate estimate)
    {
        var zone = DateTimeZoneProviders.Tzdb["Europe/Berlin"];
        var slot = new Slot(
            start.InZone(zone).ToOffsetDateTime(), (start + Duration.FromHours(1)).InZone(zone).ToOffsetDateTime());
        return ConfirmationText.For(new BookingTime(slot, zone.Id), new ServiceTerms("Repair", 60, estimate)).Split('\n');
    }
}

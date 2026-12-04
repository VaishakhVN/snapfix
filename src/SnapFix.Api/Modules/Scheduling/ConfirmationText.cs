using System.Globalization;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling;

/// <summary>
/// What a customer is told when staff confirm. Written only from the accepted snapshot, and in English until
/// messages are translated. The offsets tell the two occurrences of a repeated clock time apart.
/// </summary>
internal static class ConfirmationText
{
    public static string For(BookingTime time, ServiceTerms terms)
    {
        var start = time.StartsAt.ToOffset(TimeSpan.FromSeconds(time.StartOffsetSeconds));
        var end = time.EndsAt.ToOffset(TimeSpan.FromSeconds(time.EndOffsetSeconds));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"""
            Your appointment is confirmed.
            {terms.Name}
            {start:dddd, d MMMM yyyy}, {start:HH:mm} (UTC{start:zzz}) to {end:HH:mm} (UTC{end:zzz}), {time.TimeZone}
            {Estimate(terms.Estimate)}
            """).ReplaceLineEndings("\n");
    }

    private static string Estimate(ServiceEstimate estimate)
    {
        if (estimate is not { Kind: EstimateKind.Priced, Min: { } min, Max: { } max, Currency: { } currency })
        {
            return "Price on request. The shop confirms the final price.";
        }

        var low = ServiceEstimate.Format(min, currency);
        var range = max == 0 ? "free"
            : min == max ? $"{currency} {low}"
            : $"{currency} {low} to {ServiceEstimate.Format(max, currency)}";
        return $"The shop's listed estimate: {range}. The shop confirms the final price.";
    }
}

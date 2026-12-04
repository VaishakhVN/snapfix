using System.Globalization;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling.Contracts;

/// <summary>
/// How times and estimates are written to customers, in English until messages are translated. The offsets tell the two
/// occurrences of a repeated clock time apart.
/// </summary>
public static class CustomerText
{
    public static string Time(BookingInterval time) => string.Create(
        CultureInfo.InvariantCulture,
        $"{time.StartsAt:dddd, d MMMM yyyy}, {time.StartsAt:HH:mm} (UTC{time.StartsAt:zzz}) to {time.EndsAt:HH:mm} (UTC{time.EndsAt:zzz}), {time.TimeZone}");

    public static string Estimate(ServiceEstimate estimate)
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

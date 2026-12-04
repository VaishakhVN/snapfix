using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling;

/// <summary>What a customer is told when staff confirm. Written only from the accepted snapshot.</summary>
internal static class ConfirmationText
{
    public static string For(BookingTime time, ServiceTerms terms) =>
        $"Your appointment is confirmed.\n{terms.Name}\n{CustomerText.Time(time.ToInterval())}\n{CustomerText.Estimate(terms.Estimate)}";
}

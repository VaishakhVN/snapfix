using System.ComponentModel;
using System.Text.Json.Serialization;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling.Contracts;

/// <param name="Name">The service's name.</param>
/// <param name="DurationMinutes">Minutes one bench is occupied.</param>
/// <param name="EstimateKind">Unpriced (price on request, no amounts) or Priced. Free is Priced, "0" to "0".</param>
/// <param name="EstimateMin">Decimal string, or null if unpriced.</param>
/// <param name="EstimateMax">Decimal string, or null if unpriced.</param>
/// <param name="EstimateCurrency">ISO 4217, or null if unpriced.</param>
public sealed record BookingTerms(
    [property: JsonRequired] string Name,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int DurationMinutes,
    [property: JsonRequired] string EstimateKind,
    [property: JsonRequired] string? EstimateMin,
    [property: JsonRequired] string? EstimateMax,
    [property: JsonRequired] string? EstimateCurrency)
{
    public static BookingTerms From(ServiceTerms terms) => new(
        terms.Name,
        terms.DurationMinutes,
        terms.Estimate.Kind.ToString(),
        Format(terms.Estimate.Min, terms.Estimate.Currency),
        Format(terms.Estimate.Max, terms.Estimate.Currency),
        terms.Estimate.Currency);

    private static string? Format(decimal? amount, string? currency) =>
        amount is { } value && currency is not null ? ServiceEstimate.Format(value, currency) : null;
}

/// <param name="StartsAt">With the offset the shop's clock had when it was recorded.</param>
/// <param name="EndsAt">With the offset the shop's clock had when it was recorded.</param>
/// <param name="TimeZone">The shop's zone when it was recorded.</param>
public sealed record BookingInterval(DateTimeOffset StartsAt, DateTimeOffset EndsAt, string TimeZone);

/// <param name="Id">The proposal.</param>
/// <param name="ConversationId">Where the customer asked.</param>
/// <param name="ContactAddress">The customer's address: E.164, or a counter reference such as K-7Q2M9XKD (ADR 0013).</param>
/// <param name="IsOptedOut">Confirming then needs the no-message acknowledgement.</param>
/// <param name="ServiceId">What the customer asked for.</param>
/// <param name="Time">What the customer saw.</param>
/// <param name="Terms">What the customer saw.</param>
/// <param name="CurrentTerms">What the service is now. Null if it is archived.</param>
/// <param name="CreatedAt">When the customer asked.</param>
public sealed record ProposalResponse(
    Guid Id, Guid ConversationId, string ContactAddress, bool IsOptedOut, Guid ServiceId, BookingInterval Time,
    BookingTerms Terms, BookingTerms? CurrentTerms, DateTimeOffset CreatedAt);

/// <param name="Items">Pending proposals, oldest first. They hold no bench.</param>
/// <param name="HasMore">There are more than these 100.</param>
public sealed record ProposalList(IReadOnlyList<ProposalResponse> Items, bool HasMore);

/// <summary>What staff selected and saw. The server judges all of it again.</summary>
public sealed record ConfirmProposalRequest(
    [property: JsonRequired] Guid ServiceId,
    [property: JsonRequired] DateTimeOffset StartsAt,
    [property: JsonRequired] DateTimeOffset EndsAt,
    [property: Description("The service's current terms, as shown to staff.")]
    [property: JsonRequired]
    BookingTerms Terms,
    [property: Description("Staff accepted that this differs from what the customer saw.")]
    [property: JsonRequired]
    bool AcceptsChanges,
    [property: Description("Staff accepted that the customer gets no confirmation message. None is sent then.")]
    [property: JsonRequired]
    bool AcknowledgesNoMessage);

/// <param name="AppointmentId">The appointment. Confirming again returns the same.</param>
/// <param name="MessageQueued">Whether a confirmation was queued with it. Stays as it was when it was booked.</param>
public sealed record ConfirmProposalResponse(Guid AppointmentId, bool MessageQueued);

/// <param name="Id">The appointment.</param>
/// <param name="ConversationId">The customer's conversation.</param>
/// <param name="ContactAddress">The customer's address: E.164, or a counter reference (ADR 0013).</param>
/// <param name="ServiceId">What was booked.</param>
/// <param name="Time">As booked.</param>
/// <param name="Terms">As staff accepted them.</param>
/// <param name="Confirmation">None, Queued, MayBeDelivered, Sent or NotSent.</param>
/// <param name="Warnings">
/// What changed since: OutsideHours, Closed, OverCapacity, TimeZoneChanged, OffsetChanged, ServiceArchived, ServiceChanged.
/// The appointment stays until staff cancel it.
/// </param>
public sealed record AppointmentResponse(
    Guid Id, Guid ConversationId, string ContactAddress, Guid ServiceId, BookingInterval Time, BookingTerms Terms,
    string Confirmation, IReadOnlyList<string> Warnings);

/// <param name="Items">Confirmed appointments that have not ended, earliest first.</param>
/// <param name="HasMore">There are more than these 200.</param>
public sealed record AppointmentList(IReadOnlyList<AppointmentResponse> Items, bool HasMore);

/// <param name="Confirmation">What became of the confirmation: None, MayBeDelivered, Sent or NotSent.</param>
/// <param name="CustomerMayHaveConfirmation">
/// Staff need to contact the customer directly, because no message tells them about the cancellation.
/// </param>
public sealed record CancelAppointmentResponse(string Confirmation, bool CustomerMayHaveConfirmation);

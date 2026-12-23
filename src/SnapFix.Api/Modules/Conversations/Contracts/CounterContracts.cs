using System.ComponentModel;
using System.Text.Json.Serialization;
using SnapFix.Api.Modules.Scheduling.Contracts;

namespace SnapFix.Api.Modules.Conversations.Contracts;

/// <summary>The shop's counter device (ADR 0013). Off unless turned on; when off, its routes do not exist.</summary>
public sealed class CounterOptions
{
    public const string SectionName = "Counter";

    public bool Enabled { get; set; }

    /// <summary>
    /// A qualified person reviewed the hazard texts for customers at the counter. Required outside Development and Testing:
    /// the texts are approved for the simulator only (ADR 0006).
    /// </summary>
    public bool HazardWordingReviewed { get; set; }

    /// <summary>A session ends after this long without a change by the device.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>A session ends this long after it started, whatever happens.</summary>
    public TimeSpan AbsoluteTimeout { get; set; } = TimeSpan.FromMinutes(30);

    public bool IsValid => IdleTimeout > TimeSpan.Zero && AbsoluteTimeout >= IdleTimeout && AbsoluteTimeout <= TimeSpan.FromHours(4);
}

/// <param name="SessionId">Names the session in every later call, together with this device's sign-in.</param>
/// <param name="Reference">For the customer and staff to recognize the request, such as K-7Q2M9XKD. It authorizes nothing.</param>
/// <param name="Stage">Intake, ChooseTime, HandedToStaff or Submitted.</param>
/// <param name="HandoffText">When staff took over: the fixed text to show the customer. Never a model's.</param>
/// <param name="Outcome">Once submitted: what became of the request.</param>
/// <param name="IdleExpiresAt">When the session ends unless the device changes something before.</param>
/// <param name="ExpiresAt">When the session ends at the latest.</param>
public sealed record CounterSessionResponse(
    Guid SessionId,
    string Reference,
    string Stage,
    string? HandoffText,
    CounterOutcome? Outcome,
    DateTimeOffset IdleExpiresAt,
    DateTimeOffset ExpiresAt);

/// <param name="Status">Pending (staff have not decided), Confirmed, Rejected, Cancelled (after it was confirmed) or Withdrawn.</param>
/// <param name="Requested">What the customer asked for, as they saw it.</param>
/// <param name="Booked">Once confirmed: what staff booked. The service, time or estimate may differ from the request.</param>
public sealed record CounterOutcome(string Status, CounterBooking Requested, CounterBooking? Booked);

/// <param name="ServiceId">The service.</param>
/// <param name="Time">Start and end in the shop's time zone.</param>
/// <param name="Terms">Name, duration and estimate.</param>
/// <param name="TimeText">The time, written for the customer.</param>
/// <param name="EstimateText">The estimate, written for the customer.</param>
public sealed record CounterBooking(Guid ServiceId, BookingInterval Time, BookingTerms Terms, string TimeText, string EstimateText);

/// <param name="Id">The service.</param>
/// <param name="Terms">Name, duration and estimate.</param>
/// <param name="EstimateText">The estimate, written for the customer.</param>
public sealed record CounterServiceResponse(Guid Id, BookingTerms Terms, string EstimateText);

/// <param name="Items">The shop's services that are not archived, by name.</param>
public sealed record CounterServiceList(IReadOnlyList<CounterServiceResponse> Items);

/// <summary>What the customer typed and answered. Every answer is required: there is no default for a safety question.</summary>
public sealed record CounterIntakeRequest(
    [property: Description("The device, 1-1000 characters.")][property: JsonRequired] string Device,
    [property: Description("What is wrong, 1-1000 characters.")][property: JsonRequired] string Problem,
    [property: Description("Smoke, fire, sparks, a burning smell, hissing or extreme heat now.")][property: JsonRequired] bool UrgentSigns,
    [property: Description("A swollen, damaged or overheating battery.")][property: JsonRequired] bool BatteryProblem,
    [property: Description("The device got wet or had liquid on it.")][property: JsonRequired] bool LiquidContact)
{
    /// <summary>Leaves out what the customer typed, so that logging a request cannot leak it.</summary>
    public override string ToString() => nameof(CounterIntakeRequest);
}

public sealed record CounterTimesRequest(
    [property: JsonRequired] Guid ServiceId,
    [property: Description("First shop-local date to look at; today if absent. Up to a week is shown.")] DateOnly? From);

/// <param name="OfferId">Choose it with this ID.</param>
/// <param name="Booking">The time and terms offered.</param>
public sealed record CounterOffer(Guid OfferId, CounterBooking Booking);

/// <param name="Items">Times that can be requested now, earliest first. Empty if none.</param>
public sealed record CounterOfferList(IReadOnlyList<CounterOffer> Items);

/// <summary>Asks staff for an offered time. Staff confirm or reject it; nothing is booked yet.</summary>
public sealed record CounterRequestRequest(
    [property: Description("The device's ID for this request. Sending it again returns the same result.")][property: JsonRequired] Guid SubmissionId,
    [property: JsonRequired] Guid OfferId,
    [property: Description("The customer's name, 1-100 characters.")][property: JsonRequired] string Name,
    [property: Description("A phone number staff can call: 5-30 characters of digits, spaces, +, -, ( and ).")][property: JsonRequired] string Phone)
{
    /// <summary>Leaves out the customer's details, so that logging a request cannot leak them.</summary>
    public override string ToString() => nameof(CounterRequestRequest);
}

/// <summary>
/// The lock that serialises the starts on one counter device (ADR 0013, section 2; ADR 0026, section 10). Intake starts, and approval
/// starts from staff, take it first, so that a device never has two open sessions. The key is shared by every module that takes it.
/// </summary>
public static class CounterDeviceLock
{
    /// <summary>The key a device's start lock is taken with: <c>pg_advisory_xact_lock(hashtextextended(key, 0))</c>.</summary>
    public static string KeyFor(Guid counterDeviceUserId) => $"counter-device:{counterDeviceUserId}";
}

/// <summary>
/// Closes a counter device's open approval sessions when the device starts intake (ADR 0026, section 10). Conversations declares it
/// and calls it under the device's start lock; Estimates implements it.
/// </summary>
public interface IApprovalSessionCloser
{
    /// <summary>Closes the device's open approval sessions, as replaced. The caller holds the device's start lock.</summary>
    Task CloseDeviceSessionsAsync(Guid counterDeviceUserId, CancellationToken cancellationToken);
}

/// <summary>
/// Closes a counter device's open intake sessions when staff start an approval for it (ADR 0026, section 10). Conversations implements
/// it; Estimates calls it under the device's start lock, and takes no work order lock.
/// </summary>
public interface ICounterIntakeCloser
{
    /// <summary>Closes the device's open intake sessions, as replaced. The caller holds the device's start lock.</summary>
    Task CloseDeviceSessionsAsync(Guid counterDeviceUserId, CancellationToken cancellationToken);
}

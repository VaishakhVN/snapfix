using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Scheduling;

internal enum ConfirmOutcome
{
    Confirmed,

    /// <summary>The same selection was confirmed before. Nothing was written.</summary>
    Repeated,

    UnknownProposal,

    /// <summary>It was rejected or superseded, or confirmed with another selection.</summary>
    AlreadyDecided,

    /// <summary>The selected service is archived or unknown. Select another.</summary>
    ServiceUnavailable,

    /// <summary>The selected interval is not available now. Select another.</summary>
    SlotUnavailable,

    /// <summary>The service is no longer as staff saw it. Review the current terms.</summary>
    TermsChanged,

    /// <summary>The selection differs from what the customer saw, and staff did not accept that.</summary>
    ChangesNotAccepted,

    /// <summary>The customer opted out, and staff did not acknowledge that no message is sent.</summary>
    OptedOut,
}

/// <summary>What staff selected and saw.</summary>
/// <param name="ServiceId">The customer's service or another.</param>
/// <param name="StartsAt">The exact start.</param>
/// <param name="EndsAt">The exact end.</param>
/// <param name="Terms">The service's terms as shown to staff.</param>
/// <param name="AcceptsChanges">Staff explicitly accepted that this differs from what the customer saw.</param>
/// <param name="AcknowledgesNoMessage">Staff accepted that the customer gets no confirmation. None is sent then.</param>
internal sealed record StaffSelection(
    Guid ServiceId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, ServiceTerms Terms, bool AcceptsChanges,
    bool AcknowledgesNoMessage = false);

/// <param name="Outcome">What happened.</param>
/// <param name="AppointmentId">If confirmed or repeated.</param>
/// <param name="MessageQueued">Whether a confirmation was queued with it.</param>
/// <param name="CurrentTerms">What the service is now, if its terms changed or a difference was not accepted.</param>
internal sealed record ConfirmResult(
    ConfirmOutcome Outcome, Guid? AppointmentId = null, bool MessageQueued = false, ServiceTerms? CurrentTerms = null);

/// <summary>
/// The staff command, and the only way an appointment comes to exist, together with its confirmation message. Locks:
/// contact, conversation, then the shop's booking lock. Runs in the caller's Read Committed transaction, which must roll back unless it confirmed.
/// </summary>
internal sealed class ConfirmProposal(
    AppDbContext db, ProposalLock proposals, ShopCalendar calendar, IBookingConversations conversations, TimeProvider time)
{
    public async Task<ConfirmResult> HandleAsync(
        Guid proposalId, StaffSelection selection, Guid staffUserId, CancellationToken cancellationToken)
    {
        if (await proposals.LockAsync(proposalId, cancellationToken) is not { } proposal)
        {
            return new ConfirmResult(ConfirmOutcome.UnknownProposal);
        }

        if (proposal.Status == ProposalStatus.Confirmed)
        {
            var existing = await db.Set<Appointment>().AsNoTracking()
                .SingleAsync(a => a.ProposalId == proposal.Id, cancellationToken);
            return IsSame(existing, selection)
                ? new ConfirmResult(ConfirmOutcome.Repeated, existing.Id, !existing.NoMessage)
                : new ConfirmResult(ConfirmOutcome.AlreadyDecided);
        }

        if (proposal.Status != ProposalStatus.PendingStaffReview)
        {
            return new ConfirmResult(ConfirmOutcome.AlreadyDecided);
        }

        var view = await calendar.ReadForBookingAsync(selection.ServiceId, cancellationToken);
        if (view is null)
        {
            return new ConfirmResult(ConfirmOutcome.ServiceUnavailable);
        }

        if (view.Service != selection.Terms)
        {
            return new ConfirmResult(ConfirmOutcome.TermsChanged, CurrentTerms: view.Service);
        }

        // The whole interval, with notice, hours, closures and capacity, under the lock.
        if (view.Find(selection.StartsAt, selection.EndsAt) is not { } slot)
        {
            return new ConfirmResult(ConfirmOutcome.SlotUnavailable);
        }

        var booked = new BookingTime(slot, view.Zone.Id);
        var isAsCustomerSaw =
            selection.ServiceId == proposal.ServiceId && view.Service == proposal.Terms && booked == proposal.Time;
        if (!isAsCustomerSaw && !selection.AcceptsChanges)
        {
            return new ConfirmResult(ConfirmOutcome.ChangesNotAccepted, CurrentTerms: view.Service);
        }

        // The contact is locked, so a STOP comes before this or after the booking.
        if (!selection.AcknowledgesNoMessage
            && await conversations.IsOptedOutAsync(proposal.ConversationId, cancellationToken))
        {
            return new ConfirmResult(ConfirmOutcome.OptedOut);
        }

        var now = time.GetUtcNow();
        var appointment = new Appointment(
            Guid.CreateVersion7(), proposal, selection.ServiceId, booked, view.Service, staffUserId, now,
            selection.AcknowledgesNoMessage);
        proposal.Confirm(staffUserId, now);
        db.Add(appointment);
        await db.SaveChangesAsync(cancellationToken);
        if (!appointment.NoMessage)
        {
            await conversations.QueueConfirmationAsync(
                appointment.ConversationId, appointment.Id, staffUserId, ConfirmationText.For(appointment.Time, appointment.Terms),
                cancellationToken);
        }

        return new ConfirmResult(ConfirmOutcome.Confirmed, appointment.Id, !appointment.NoMessage);
    }

    private static bool IsSame(Appointment appointment, StaffSelection selection) =>
        appointment.ServiceId == selection.ServiceId
        && appointment.Time.StartsAt == selection.StartsAt
        && appointment.Time.EndsAt == selection.EndsAt
        && appointment.Terms == selection.Terms;
}

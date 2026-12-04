using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;

namespace SnapFix.Api.Modules.Scheduling;

internal enum RequestOutcome
{
    Proposed,

    /// <summary>The same offer is already awaiting staff.</summary>
    Repeated,

    /// <summary>Not offered in this conversation for this service.</summary>
    UnknownOffer,

    /// <summary>The service or its terms changed, or the time is gone. The customer must choose again.</summary>
    StaleOffer,
}

/// <summary>Offers times in a conversation and turns a chosen one into a proposal. Neither books anything.</summary>
internal sealed class SlotOffers(
    AppDbContext db, ITenantContext tenant, ShopCalendar calendar, IConversationLock conversations, TimeProvider time)
{
    /// <summary>Whether the offer still holds exactly as it was made. The view is its service's, or null if that is gone.</summary>
    public static bool IsCurrent(OfferedSlot offer, CalendarView? view) =>
        view is not null
        && view.Service == offer.Terms
        && view.Find(offer.Time.StartsAt, offer.Time.EndsAt) is { } slot
        && new BookingTime(slot, view.Zone.Id) == offer.Time;

    /// <summary>Stores slots of the view as offers, in the caller's transaction.</summary>
    public async Task<IReadOnlyList<OfferedSlot>> StoreAsync(
        Guid conversationId, Guid serviceId, CalendarView view, IEnumerable<Slot> slots, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        List<OfferedSlot> offers = [.. slots.Select(s => new OfferedSlot(
            Guid.CreateVersion7(), tenant.TenantId, conversationId, serviceId, new BookingTime(s, view.Zone.Id), view.Service, now))];
        db.AddRange(offers);
        await db.SaveChangesAsync(cancellationToken);
        return offers;
    }

    /// <summary>
    /// Proposes an offered time for staff review, replacing this conversation's pending proposal. The caller must roll
    /// back unless it succeeded.
    /// </summary>
    public async Task<(RequestOutcome Outcome, Guid? ProposalId)> RequestAsync(
        Guid conversationId, Guid serviceId, Guid offeredSlotId, CancellationToken cancellationToken)
    {
        if (!await conversations.TryLockAsync(conversationId, cancellationToken))
        {
            return (RequestOutcome.UnknownOffer, null);
        }

        var offer = await db.Set<OfferedSlot>().AsNoTracking().SingleOrDefaultAsync(
            o => o.Id == offeredSlotId && o.ConversationId == conversationId && o.ServiceId == serviceId, cancellationToken);
        if (offer is null)
        {
            return (RequestOutcome.UnknownOffer, null);
        }

        var pending = await db.Set<AppointmentProposal>().SingleOrDefaultAsync(
            p => p.ConversationId == conversationId && p.Status == ProposalStatus.PendingStaffReview, cancellationToken);
        if (pending?.OfferedSlotId == offer.Id)
        {
            return (RequestOutcome.Repeated, pending.Id);
        }

        // No booking lock: a proposal holds no bench, and confirming judges everything again.
        var view = await calendar.ReadAsync(serviceId, cancellationToken);
        if (!IsCurrent(offer, view))
        {
            return (RequestOutcome.StaleOffer, null);
        }

        var now = time.GetUtcNow();
        if (pending is not null)
        {
            pending.Supersede(now);
            await db.SaveChangesAsync(cancellationToken); // before the insert, for the one-pending index
        }

        var proposal = new AppointmentProposal(Guid.CreateVersion7(), offer, now);
        db.Add(proposal);
        await db.SaveChangesAsync(cancellationToken);
        return (RequestOutcome.Proposed, proposal.Id);
    }
}

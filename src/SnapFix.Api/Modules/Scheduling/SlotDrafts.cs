using Microsoft.EntityFrameworkCore;
using NodaTime;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;

namespace SnapFix.Api.Modules.Scheduling;

internal sealed class SlotDrafts(
    AppDbContext db, ITenantContext tenant, ShopCalendar calendar, SlotOffers offers, ISlotFacts facts, IClock clock, TimeProvider time)
    : ISlotDrafts
{
    public async Task<IReadOnlyList<OfferFacts>> FindAsync(
        Guid serviceId, DateOnly? from, int limit, CancellationToken cancellationToken)
    {
        if (await calendar.ReadAsync(serviceId, cancellationToken) is not { } view)
        {
            return [];
        }

        var (first, last) = SlotPolicy.Default.BookableDates(view.Now, view.Zone);
        var start = from is { } date ? LocalDate.FromDateOnly(date) : first;
        if (start < first || start > last)
        {
            return [];
        }

        return [.. view.Slots(start, LocalDate.Min(last, start.PlusDays(6))).Take(limit).Select(s =>
            new OfferFacts(Guid.CreateVersion7(), serviceId, new BookingTime(s, view.Zone.Id).ToInterval(), view.Service))];
    }

    public async Task<IReadOnlyList<OfferFacts>> ReadOfferedAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var now = clock.GetCurrentInstant().ToDateTimeOffset();
        var ids = await db.Set<OfferedSlot>()
            .Where(o => o.ConversationId == conversationId && o.Time.StartsAt > now)
            .OrderByDescending(o => o.OfferedAt)
            .Select(o => o.Id)
            .Take(20)
            .ToListAsync(cancellationToken);
        var current = await facts.ReadCurrentOffersAsync(conversationId, ids, cancellationToken);
        return [.. current.Values.OrderBy(o => o.Time.StartsAt)];
    }

    public async Task OfferAsync(Guid conversationId, IReadOnlyCollection<OfferFacts> drafts, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        foreach (var group in drafts.GroupBy(d => d.ServiceId))
        {
            var view = await calendar.ReadAsync(group.Key, cancellationToken);
            foreach (var draft in group)
            {
                if (view?.Find(draft.Time.StartsAt, draft.Time.EndsAt) is { } slot
                    && view.Service == draft.Terms
                    && new BookingTime(slot, view.Zone.Id) is var booked
                    && booked.ToInterval() is var interval && interval == draft.Time
                    && interval.StartsAt.Offset == draft.Time.StartsAt.Offset && interval.EndsAt.Offset == draft.Time.EndsAt.Offset)
                {
                    db.Add(new OfferedSlot(
                        draft.OfferId, tenant.TenantId, conversationId, draft.ServiceId, booked, view.Service, now));
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> TryRequestAsync(
        Guid conversationId, Guid serviceId, Guid offerId, CancellationToken cancellationToken) =>
        (await RequestAsync(conversationId, serviceId, offerId, cancellationToken)).Outcome
            is ProposalRequestOutcome.Proposed or ProposalRequestOutcome.Repeated;

    public async Task<ProposalRequest> RequestAsync(
        Guid conversationId, Guid serviceId, Guid offerId, CancellationToken cancellationToken)
    {
        var (outcome, proposalId) = await offers.RequestAsync(conversationId, serviceId, offerId, cancellationToken);
        return new ProposalRequest(
            outcome switch
            {
                RequestOutcome.Proposed => ProposalRequestOutcome.Proposed,
                RequestOutcome.Repeated => ProposalRequestOutcome.Repeated,
                RequestOutcome.UnknownOffer => ProposalRequestOutcome.UnknownOffer,
                RequestOutcome.StaleOffer => ProposalRequestOutcome.StaleOffer,
                _ => throw new InvalidOperationException("The request has an unknown outcome."),
            },
            proposalId);
    }
}

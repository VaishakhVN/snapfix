using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;

namespace SnapFix.Api.Modules.Scheduling;

internal sealed class SlotFacts(AppDbContext db, ShopCalendar calendar) : ISlotFacts
{
    public async Task<IReadOnlyDictionary<Guid, OfferFacts>> ReadCurrentOffersAsync(
        Guid conversationId, IReadOnlyCollection<Guid> offerIds, CancellationToken cancellationToken)
    {
        var current = new Dictionary<Guid, OfferFacts>();
        if (offerIds.Count == 0)
        {
            return current;
        }

        var offers = await db.Set<OfferedSlot>().AsNoTracking()
            .Where(o => o.ConversationId == conversationId && offerIds.Contains(o.Id))
            .ToListAsync(cancellationToken);
        foreach (var group in offers.GroupBy(o => o.ServiceId))
        {
            var view = await calendar.ReadAsync(group.Key, cancellationToken);
            foreach (var offer in group.Where(o => SlotOffers.IsCurrent(o, view)))
            {
                current.Add(offer.Id, new OfferFacts(offer.Id, offer.ServiceId, offer.Time.ToInterval(), offer.Terms));
            }
        }

        return current;
    }

    public async Task<ProposalOutcomeFacts?> ReadProposalOutcomeAsync(Guid proposalId, CancellationToken cancellationToken)
    {
        var proposal = await db.Set<AppointmentProposal>().AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == proposalId, cancellationToken);
        if (proposal is null)
        {
            return null;
        }

        var appointment = proposal.Status == ProposalStatus.Confirmed
            ? await db.Set<Appointment>().AsNoTracking().SingleOrDefaultAsync(a => a.ProposalId == proposalId, cancellationToken)
            : null;
        return new ProposalOutcomeFacts(
            proposal.Status switch
            {
                ProposalStatus.PendingStaffReview => ProposalState.Pending,
                ProposalStatus.Confirmed => ProposalState.Confirmed,
                ProposalStatus.Rejected => ProposalState.Rejected,
                ProposalStatus.Superseded => ProposalState.Superseded,
                _ => throw new InvalidOperationException("The proposal has an unknown status."),
            },
            proposal.ServiceId,
            proposal.Time.ToInterval(),
            proposal.Terms,
            appointment is null
                ? null
                : new AppointmentFacts(
                    appointment.ServiceId, appointment.Time.ToInterval(), appointment.Terms,
                    appointment.Status == AppointmentStatus.Cancelled));
    }

    public async Task<OfferFacts?> ReadPendingRequestAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var pending = await db.Set<AppointmentProposal>().AsNoTracking().SingleOrDefaultAsync(
            p => p.ConversationId == conversationId && p.Status == ProposalStatus.PendingStaffReview, cancellationToken);
        return pending is null
            ? null
            : new OfferFacts(pending.OfferedSlotId, pending.ServiceId, pending.Time.ToInterval(), pending.Terms);
    }
}

using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;

namespace SnapFix.Api.Modules.Scheduling;

internal enum RejectOutcome
{
    Rejected,
    Repeated,
    UnknownProposal,
    AlreadyDecided,
}

/// <summary>The staff command that turns a proposal down and leaves the conversation to staff.</summary>
internal sealed class RejectProposal(
    AppDbContext db, ProposalLock proposals, IBookingConversations conversations, TimeProvider time)
{
    public async Task<RejectOutcome> HandleAsync(Guid proposalId, Guid staffUserId, CancellationToken cancellationToken)
    {
        if (await proposals.LockAsync(proposalId, cancellationToken) is not { } proposal)
        {
            return RejectOutcome.UnknownProposal;
        }

        if (proposal.Status != ProposalStatus.PendingStaffReview)
        {
            return proposal.Status == ProposalStatus.Rejected ? RejectOutcome.Repeated : RejectOutcome.AlreadyDecided;
        }

        proposal.Reject(staffUserId, time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        await conversations.HandToStaffAsync(proposal.ConversationId, HandlingReason.ProposalRejected, cancellationToken);
        return RejectOutcome.Rejected;
    }
}

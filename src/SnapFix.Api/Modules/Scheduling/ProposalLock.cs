using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Scheduling.Domain;

namespace SnapFix.Api.Modules.Scheduling;

/// <summary>Everything that decides a proposal first locks its conversation, so that lock covers the proposal.</summary>
internal sealed class ProposalLock(AppDbContext db, IConversationLock conversations)
{
    /// <summary>The proposal as it is once its conversation is locked, or null if this shop has none.</summary>
    public async Task<AppointmentProposal?> LockAsync(Guid proposalId, CancellationToken cancellationToken)
    {
        // A proposal never moves to another conversation.
        var conversationId = await db.Set<AppointmentProposal>()
            .Where(p => p.Id == proposalId)
            .Select(p => (Guid?)p.ConversationId)
            .SingleOrDefaultAsync(cancellationToken);
        if (conversationId is null || !await conversations.TryLockAsync(conversationId.Value, cancellationToken))
        {
            return null;
        }

        // A statement after the lock, so it sees a decision committed by the previous holder.
        return await db.Set<AppointmentProposal>().SingleAsync(p => p.Id == proposalId, cancellationToken);
    }
}

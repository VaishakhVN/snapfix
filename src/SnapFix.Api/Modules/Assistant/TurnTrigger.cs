using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Conversations.Contracts;

namespace SnapFix.Api.Modules.Assistant;

/// <summary>
/// Adds a turn and its job with each customer message while the shop's switch is on. Also while staff handle the
/// conversation, because a hazard must still reach their attention. Registered only if there is a model.
/// </summary>
internal sealed class TurnTrigger(
    AppDbContext db, ITenantContext tenant, ITurnConversations conversations, JobEnqueuer jobs, TimeProvider time) : IInboundMessageListener
{
    public async Task OnStoredAsync(Guid conversationId, Guid messageId, CancellationToken cancellationToken)
    {
        if (await db.Set<AssistantSettings>().AsNoTracking().SingleOrDefaultAsync(cancellationToken) is not { Enabled: true } settings)
        {
            return;
        }

        var state = await conversations.ReadStateAsync(conversationId, cancellationToken);
        db.Add(new AssistantTurn(
            tenant.TenantId, conversationId, messageId, state.HandlingPeriod, state.ConsentSequence, settings.Version,
            time.GetUtcNow()));
        await db.SaveChangesAsync(cancellationToken);

        // Not the conversation, whose key orders deliveries: a stuck delivery must not hold back a hazard.
        await jobs.EnqueueAsync(TurnRunner.Kind, messageId, orderingKey: state.ContactId, TimeSpan.Zero, cancellationToken);
    }
}

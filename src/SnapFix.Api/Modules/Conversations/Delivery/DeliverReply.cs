using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Conversations.Delivery;

/// <summary>Hands one reply over to its channel (ADR 0005, section 5).</summary>
/// <remarks>
/// Known gap: a process that stalls after the check, for longer than its lease, can hand over a reply that another
/// runner has meanwhile marked Blocked or Failed. Every real provider needs a strategy for it (M8).
/// </remarks>
internal sealed class DeliverReply(
    AppDbContext db,
    TenantUnitOfWork unitOfWork,
    ContactConsent consent,
    JobLease lease,
    IShopStatus shops,
    IEnumerable<IOutboundChannel> channels) : IJobHandler
{
    public const string Kind = "deliver-reply";

    /// <summary>Well within the job's time, so that a slow channel fails the attempt rather than the runner.</summary>
    public static readonly TimeSpan ChannelTimeout = TimeSpan.FromSeconds(10);

    public async Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        Reply reply;
        bool isOptedOut = false;
        bool mayHandOver = false;
        // Not one snapshot: each answer must be as fresh as possible.
        await using (var transaction = await unitOfWork.BeginAsync(cancellationToken))
        {
            reply = await ReadAsync(job.SubjectId, cancellationToken);

            // An inactive shop sends nothing, and the reply is withdrawn for good, so that nothing queued before or while
            // the shop was inactive goes out after it is reactivated (ADR 0021). Deactivating withdraws the queued replies
            // too; this covers one queued after that. A withdrawal and an attempt update the same row, as below.
            if (!await shops.IsActiveAsync(job.TenantId, cancellationToken))
            {
                await WithdrawAsync(reply.Id, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            else
            {
                mayHandOver = await TryBeginAttemptAsync(reply.Id, cancellationToken); // may wait, so before the opt-out
                isOptedOut = await consent.IsOptedOutAsync(reply.ContactId, cancellationToken);

                // Last, so that as little as possible lies between the answer and the hand-over.
                if (!await lease.IsHeldAsync(cancellationToken))
                {
                    throw new InvalidOperationException("The job's lease was lost before the hand-over.");
                }

                // Not committed for an opted-out customer, so that it does not count as an attempt.
                mayHandOver &= !isOptedOut;
                if (mayHandOver)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
            }
        }

        var channel = ChannelOf(reply);
        if (!mayHandOver)
        {
            // An earlier attempt may have handed it over before the opt-out or the withdrawal.
            var status = await WasHandedOverAsync(channel, reply.Id, cancellationToken)
                ? DeliveryStatus.Sent
                : isOptedOut ? DeliveryStatus.Blocked : DeliveryStatus.Cancelled;
            return ct => SetStatusAsync(reply.Id, status, ct);
        }

        await WithTimeoutAsync(
            async ct =>
            {
                await channel.HandOverAsync(new OutboundMessage(reply.Id, reply.Address, reply.Text), ct);
                return true;
            },
            cancellationToken);
        return ct => SetStatusAsync(reply.Id, DeliveryStatus.Sent, ct);
    }

    public async Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken)
    {
        Reply reply;
        await using (await unitOfWork.BeginReadOnlyAsync(cancellationToken))
        {
            reply = await ReadAsync(job.SubjectId, cancellationToken);
        }

        var status = await WasHandedOverAsync(ChannelOf(reply), reply.Id, cancellationToken)
            ? DeliveryStatus.Sent
            : reply.IsWithdrawn ? DeliveryStatus.Cancelled : DeliveryStatus.Failed;
        return ct => SetStatusAsync(reply.Id, status, ct);
    }

    private static Task<bool> WasHandedOverAsync(IOutboundChannel channel, Guid id, CancellationToken cancellationToken) =>
        WithTimeoutAsync(ct => channel.WasHandedOverAsync(id, ct), cancellationToken);

    private static async Task<bool> WithTimeoutAsync(
        Func<CancellationToken, Task<bool>> call, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ChannelTimeout);
        try
        {
            return await call(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The channel did not answer in time.");
        }
    }

    private IOutboundChannel ChannelOf(Reply reply) => channels.Single(c => c.Channel == reply.Channel);

    private Task<Reply> ReadAsync(Guid id, CancellationToken cancellationToken) => (
        from message in db.Set<Message>()
        join conversation in db.Set<Conversation>() on message.ConversationId equals conversation.Id
        join contact in db.Set<CustomerContact>() on conversation.ContactId equals contact.Id
        where message.Id == id && message.Direction == MessageDirection.Outbound
        select new Reply(message.Id, contact.Id, message.Channel, contact.Address, message.Text!, message.WithdrawnAt != null))
        .SingleAsync(cancellationToken);

    /// <summary>
    /// Records that an attempt begins, unless the message was withdrawn. Both update the message's row, so whichever
    /// commits first is seen by the other: a withdrawal stops the attempt or learns of it.
    /// </summary>
    private async Task<bool> TryBeginAttemptAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Set<Message>().Where(m => m.Id == id && m.WithdrawnAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(m => m.DeliveryAttemptedAt, m => m.DeliveryAttemptedAt ?? DateTimeOffset.UtcNow),
                cancellationToken) == 1;

    private Task<int> WithdrawAsync(Guid id, CancellationToken cancellationToken) =>
        db.Set<Message>().Where(m => m.Id == id && m.Status == DeliveryStatus.Queued && m.WithdrawnAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.WithdrawnAt, DateTimeOffset.UtcNow), cancellationToken);

    private Task<int> SetStatusAsync(Guid id, DeliveryStatus status, CancellationToken cancellationToken) =>
        db.Set<Message>().Where(m => m.Id == id && m.Status == DeliveryStatus.Queued)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, status), cancellationToken);

    private sealed record Reply(Guid Id, Guid ContactId, ChannelType Channel, string Address, string Text, bool IsWithdrawn);
}

using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Delivery;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations.Counter;

/// <summary>
/// The counter's outbox end (ADR 0013). Nobody waits at the other end: the message is recorded at once, so its delivery job
/// ends Sent and never retries for a customer who has gone. The counter device never shows these messages, so none reaches the
/// next customer; staff see them in the conversation.
/// </summary>
internal sealed class CounterChannel(AppDbContext db, TenantUnitOfWork unitOfWork, ITenantContext tenant) : IOutboundChannel
{
    public ChannelType Channel => ChannelType.Counter;

    public ChannelCapabilities Capabilities { get; } =
        new(SupportsMedia: false, ReplyRules.TextMaxLength, RequiresTemplateOutsideSession: false);

    public async Task HandOverAsync(OutboundMessage message, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO counter_deliveries (tenant_id, message_id, delivered_at)
            VALUES ({tenant.TenantId}, {message.Id}, clock_timestamp())
            ON CONFLICT (tenant_id, message_id) DO NOTHING
            """,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<bool> WasHandedOverAsync(Guid messageId, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginReadOnlyAsync(cancellationToken);
        return await db.Set<CounterDelivery>().AnyAsync(d => d.MessageId == messageId, cancellationToken);
    }
}

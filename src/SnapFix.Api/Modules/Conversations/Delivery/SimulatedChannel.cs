using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations.Delivery;

/// <summary>
/// Stands for a provider: it has its own transaction, as a provider would have its own system. Its unique key makes
/// delivery exactly once, which a real provider does only with an idempotency key or lookup of its own (M8).
/// </summary>
internal sealed class SimulatedChannel(AppDbContext db, TenantUnitOfWork unitOfWork, ITenantContext tenant) : IOutboundChannel
{
    public ChannelType Channel => ChannelType.Simulated;

    public ChannelCapabilities Capabilities { get; } =
        new(SupportsMedia: false, ReplyRules.TextMaxLength, RequiresTemplateOutsideSession: false);

    public async Task HandOverAsync(OutboundMessage message, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO simulated_deliveries (tenant_id, message_id, delivered_at)
            VALUES ({tenant.TenantId}, {message.Id}, clock_timestamp())
            ON CONFLICT (tenant_id, message_id) DO NOTHING
            """,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<bool> WasHandedOverAsync(Guid messageId, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginReadOnlyAsync(cancellationToken);
        return await db.Set<SimulatedDelivery>().AnyAsync(d => d.MessageId == messageId, cancellationToken);
    }
}

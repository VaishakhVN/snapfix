using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Conversations.Domain;

/// <summary>A reply that reached a simulated customer. One row per message, so a repeated hand-over does nothing.</summary>
public sealed class SimulatedDelivery : ITenantOwned
{
    private SimulatedDelivery()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid MessageId { get; private set; }

    public DateTimeOffset DeliveredAt { get; private set; }
}

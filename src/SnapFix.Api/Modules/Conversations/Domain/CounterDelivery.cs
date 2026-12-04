using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Conversations.Domain;

/// <summary>
/// A message for a counter customer, recorded as handed over. The counter shows no messages: a session shows its own
/// request's outcome only, so a message that arrives after the session closed reaches no later customer (ADR 0013).
/// </summary>
public sealed class CounterDelivery : ITenantOwned
{
    private CounterDelivery()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid MessageId { get; private set; }

    public DateTimeOffset DeliveredAt { get; private set; }
}

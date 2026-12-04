namespace SnapFix.Api.Modules.Conversations.Domain;

/// <summary>How customers reach a shop. Remote ones are added with their providers' authentication (Milestone 8).</summary>
public enum ChannelType
{
    Simulated,

    /// <summary>
    /// The shop's own counter device (ADR 0013). It has no endpoint: its shop is the signed-in device's. A contact's address is
    /// the session's display reference, which never authorizes anything.
    /// </summary>
    Counter,
}

/// <summary>
/// A shop's receiving address. Platform-level (no row-level security), because an inbound message arrives
/// before its shop is known. Only <see cref="ChannelEndpointDirectory"/> may read it.
/// </summary>
public sealed class ChannelEndpoint
{
    private ChannelEndpoint(Guid id, Guid tenantId, ChannelType channel, string address)
    {
        Id = id;
        TenantId = tenantId;
        Channel = channel;
        Address = address;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public ChannelType Channel { get; private set; }

    public string Address { get; private set; }

    /// <summary>The endpoint every shop has. The migration and the E2E shops use the same address.</summary>
    public static ChannelEndpoint CreateSimulated(Guid tenantId) =>
        new(Guid.CreateVersion7(), tenantId, ChannelType.Simulated, $"sim-{tenantId}");
}

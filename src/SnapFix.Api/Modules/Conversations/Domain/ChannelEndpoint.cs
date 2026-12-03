namespace SnapFix.Api.Modules.Conversations.Domain;

/// <summary>How customers reach a shop. Others are added with their providers' authentication (Milestone 8).</summary>
public enum ChannelType
{
    Simulated,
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

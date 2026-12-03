namespace SnapFix.Api.Modules.Conversations.Contracts;

public sealed record SimulatorEndpointResponse(string Address);

public sealed record SimulatorContactResponse(Guid Id, string Address);

public sealed record SimulatorDeliveryResponse(Guid MessageId, string Text, DateTimeOffset DeliveredAt);

/// <param name="MessageId">Null if another contact used the provider ID first.</param>
/// <param name="IsDuplicate">Whether the provider ID was used before, so that nothing was stored.</param>
public sealed record SimulatorMessageResponse(Guid? MessageId, bool IsDuplicate);

/// <summary>Describes the multipart body, which the route reads itself.</summary>
public sealed class SimulatorMessageForm
{
    public required string ProviderMessageId { get; init; }

    /// <summary>The customer's address, E.164.</summary>
    public required string From { get; init; }

    /// <summary>One of the shop's endpoints.</summary>
    public required string To { get; init; }

    public string? Text { get; init; }

    /// <summary>At most 3, of 10 MB each.</summary>
    public IFormFileCollection? Photos { get; init; }
}

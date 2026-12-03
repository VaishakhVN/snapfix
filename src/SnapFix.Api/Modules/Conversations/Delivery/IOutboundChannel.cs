using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations.Delivery;

/// <param name="SupportsMedia">Whether it can carry photos.</param>
/// <param name="MaxTextLength">In UTF-16 units.</param>
/// <param name="RequiresTemplateOutsideSession">Whether only templates can be sent some time after the customer wrote.</param>
public sealed record ChannelCapabilities(bool SupportsMedia, int MaxTextLength, bool RequiresTemplateOutsideSession);

/// <param name="Id">The idempotency key.</param>
/// <param name="To">The customer's address.</param>
/// <param name="Text">What to send.</param>
public sealed record OutboundMessage(Guid Id, string To, string Text)
{
    /// <summary>Leaves out the address and text, so that logging a message cannot leak them.</summary>
    public override string ToString() => $"{nameof(OutboundMessage)} {Id}";
}

/// <summary>
/// Delivers replies. Called without an open transaction. Must honour the cancellation token, and must never put the
/// address or text in an exception, because exceptions are logged.
/// </summary>
public interface IOutboundChannel
{
    ChannelType Channel { get; }

    ChannelCapabilities Capabilities { get; }

    /// <summary>Must do nothing if a message with this ID was handed over before.</summary>
    Task HandOverAsync(OutboundMessage message, CancellationToken cancellationToken);

    /// <summary>Whether a message was handed over, even by a process that then died.</summary>
    Task<bool> WasHandedOverAsync(Guid messageId, CancellationToken cancellationToken);
}

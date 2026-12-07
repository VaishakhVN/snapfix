using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.Api.Modules.Conversations;

/// <summary>What every channel's adapter produces.</summary>
/// <param name="Channel">Where it arrived.</param>
/// <param name="ProviderMessageId">The channel's ID for it, unique per shop and channel.</param>
/// <param name="From">The customer's address, already E.164.</param>
/// <param name="To">The shop's endpoint.</param>
/// <param name="Text">As sent. May be blank if there are photos.</param>
/// <param name="ReceivedAt">When the adapter received it.</param>
/// <param name="Photos">The files as sent, untrusted.</param>
public sealed record InboundMessage(
    ChannelType Channel, string ProviderMessageId, string From, string To, string Text, DateTimeOffset ReceivedAt,
    IReadOnlyList<byte[]> Photos)
{
    /// <summary>Leaves out everything a customer sent, so that logging a message cannot leak it.</summary>
    public override string ToString() => $"{nameof(InboundMessage)} on {Channel}";
}

public enum IngestOutcome
{
    Stored,

    /// <summary>The provider ID was used before in this shop and channel. The first message stays as it was.</summary>
    Duplicate,

    /// <summary>No endpoint of the current shop has this address, whether or not another shop's does.</summary>
    UnknownEndpoint,

    /// <summary>The shop is inactive: nothing was stored. An opt-out is stored even then (ADR 0021).</summary>
    ShopInactive,

    Invalid,

    /// <summary>The photos could not be stored, so nothing was. Sending the message again may work.</summary>
    StorageUnavailable,
}

/// <summary>Never carries message content.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="MessageId">
/// The stored message. For a duplicate, only if the same contact sent it: a reused provider ID must not lead to
/// another customer's message.
/// </param>
/// <param name="Errors">By field, when invalid.</param>
public sealed record IngestResult(
    IngestOutcome Outcome, Guid? MessageId = null, IReadOnlyDictionary<string, string[]>? Errors = null);

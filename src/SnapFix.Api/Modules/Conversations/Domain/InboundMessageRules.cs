using System.Text;
using System.Text.RegularExpressions;
using SnapFix.Api.Modules.Conversations.Photos;

namespace SnapFix.Api.Modules.Conversations.Domain;

public static partial class InboundMessageRules
{
    public const int TextMaxLength = 4000;
    public const int ProviderMessageIdMaxLength = 200;
    public const int EndpointAddressMaxLength = 200;

    /// <summary>For PostgreSQL. <see cref="ContactAddress"/> is the same rule.</summary>
    public const string ContactAddressPattern = "^\\+[1-9][0-9]{1,14}$";

    /// <summary>Empty when the message is valid. Values are never repeated in the errors, which may be logged.</summary>
    public static Dictionary<string, string[]> Validate(
        ChannelType channel, string providerMessageId, string from, string text, int photos, DateTimeOffset receivedAt)
    {
        var errors = new Dictionary<string, string[]>();
        if (channel != ChannelType.Simulated)
        {
            errors["channel"] = ["This channel is not supported."];
        }

        if (string.IsNullOrWhiteSpace(providerMessageId)
            || providerMessageId.Length > ProviderMessageIdMaxLength
            || !IsStorable(providerMessageId))
        {
            errors["providerMessageId"] = [$"A provider ID of at most {ProviderMessageIdMaxLength} characters is required."];
        }

        if (!ContactAddress().IsMatch(from))
        {
            errors["from"] = ["The address must be E.164: + and 2 to 15 digits, not starting with 0, without formatting."];
        }

        if (photos > PhotoRules.MaxPerMessage)
        {
            errors["photos"] = [$"At most {PhotoRules.MaxPerMessage} photos can be sent with a message."];
        }

        if ((string.IsNullOrWhiteSpace(text) && photos == 0) || text.Length > TextMaxLength || !IsStorable(text))
        {
            errors["text"] = [$"Valid text of at most {TextMaxLength} characters, or a photo, is required."];
        }

        if (receivedAt == default)
        {
            errors["receivedAt"] = ["The time of receipt is required."];
        }

        return errors;
    }

    /// <summary>False for what PostgreSQL cannot hold: NUL, and broken surrogate pairs.</summary>
    public static bool IsStorable(string value)
    {
        if (value.Contains('\0'))
        {
            return false;
        }

        try
        {
            _ = StrictUtf8.GetByteCount(value);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    // \z, not $: in .NET, $ also matches before a final line break.
    [GeneratedRegex(@"^\+[1-9][0-9]{1,14}\z")]
    private static partial Regex ContactAddress();
}

namespace SnapFix.Api.Modules.Conversations.Domain;

public static class ReplyRules
{
    public const int TextMaxLength = 2000;

    public static Dictionary<string, string[]> Validate(Guid clientMessageId, string? text, int channelMaxLength)
    {
        var errors = new Dictionary<string, string[]>();
        if (clientMessageId == Guid.Empty)
        {
            errors["clientMessageId"] = ["An ID for the reply is required."];
        }

        var max = Math.Min(TextMaxLength, channelMaxLength);
        if (string.IsNullOrWhiteSpace(text) || text.Length > max || !InboundMessageRules.IsStorable(text))
        {
            errors["text"] = [$"Valid text of at most {max} characters is required."];
        }

        return errors;
    }
}

namespace SnapFix.Api.Modules.Conversations.Domain;

/// <summary>The keywords, as a whole message. English only for now, whatever the shop's locale (ADR 0005).</summary>
public static class OptOutKeywords
{
    /// <summary>The change the text asks for, or null for an ordinary message.</summary>
    public static ConsentChange? Parse(string text) => text.Trim().ToUpperInvariant() switch
    {
        "STOP" or "STOPALL" or "UNSUBSCRIBE" => ConsentChange.OptedOut,
        "START" => ConsentChange.OptedIn,
        _ => null,
    };
}

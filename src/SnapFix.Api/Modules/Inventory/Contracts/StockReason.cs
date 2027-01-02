namespace SnapFix.Api.Modules.Inventory.Contracts;

/// <summary>The reason a person gives for a change of stock. It stays in the movement history for good.</summary>
public static class StockReason
{
    public const int MaxLength = 200;

    /// <summary>Some text within the length, without control characters: PostgreSQL stores no NUL, and the history shows it on one line.</summary>
    public static bool IsValid(string? reason) =>
        reason?.Trim() is { Length: > 0 and <= MaxLength } text && !text.Any(char.IsControl);
}

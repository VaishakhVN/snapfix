using System.Text.RegularExpressions;

namespace SnapFix.Api.Infrastructure.Web;

public static partial class OpenApiText
{
    /// <summary>Collapses line breaks and runs of whitespace into single spaces.</summary>
    public static string? Normalize(string? text) =>
        text is null ? null : Whitespace().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

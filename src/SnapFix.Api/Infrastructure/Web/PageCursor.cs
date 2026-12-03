using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace SnapFix.Api.Infrastructure.Web;

/// <summary>
/// Opaque positions for paging, made of numbers and an ID. They are not secret and grant nothing: every query is
/// still limited to the shop. Anything not made here is refused.
/// </summary>
public static class PageCursor
{
    private const int MaxLength = 128;

    /// <summary>One problem for every kind of bad cursor.</summary>
    public static Dictionary<string, string[]> Invalid => new() { ["cursor"] = ["The cursor is not valid."] };

    public static string Encode(long value) => ToText(value.ToString(CultureInfo.InvariantCulture));

    public static string Encode(DateTimeOffset time, Guid id) =>
        ToText(string.Create(CultureInfo.InvariantCulture, $"{time.UtcTicks}.{id:N}"));

    public static bool TryDecode(string cursor, out long value)
    {
        value = 0;
        return FromText(cursor) is { } text
            && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && Encode(value) == cursor;
    }

    public static bool TryDecode(string cursor, out DateTimeOffset time, out Guid id)
    {
        time = default;
        id = default;
        if (FromText(cursor)?.Split('.') is not [var ticksText, var idText]
            || !long.TryParse(ticksText, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !Guid.TryParseExact(idText, "N", out id))
        {
            return false;
        }

        time = new DateTimeOffset(ticks, TimeSpan.Zero);
        return Encode(time, id) == cursor;
    }

    private static string ToText(string value) => Base64Url.EncodeToString(Encoding.ASCII.GetBytes(value));

    private static string? FromText(string cursor)
    {
        if (cursor.Length is 0 or > MaxLength || !Base64Url.IsValid(cursor))
        {
            return null;
        }

        return Encoding.ASCII.GetString(Base64Url.DecodeFromChars(cursor));
    }
}

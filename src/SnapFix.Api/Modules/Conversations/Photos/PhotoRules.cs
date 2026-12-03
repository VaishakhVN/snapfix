namespace SnapFix.Api.Modules.Conversations.Photos;

public static class PhotoRules
{
    public const int MaxPerMessage = 3;
    public const int MaxBytes = 10 * 1024 * 1024;
    public const long MaxPixels = 40_000_000;

    /// <summary>A small file can grow when it is re-encoded.</summary>
    public const int MaxStoredBytes = 20 * 1024 * 1024;

    public const int Quality = 90;
}

public enum PhotoError
{
    None,
    TooManyBytes,
    TooManyPixels,

    /// <summary>The iPhone's default format.</summary>
    Heic,

    UnsupportedType,

    /// <summary>Damaged, incomplete, or not what its first bytes claim.</summary>
    Unreadable,

    /// <summary>Within the limits as sent, but not once cleaned.</summary>
    TooLargeToStore,
}

public static class PhotoErrors
{
    public static string Describe(this PhotoError error) => error switch
    {
        PhotoError.TooManyBytes => "A photo can be at most 10 MB.",
        PhotoError.TooManyPixels => "A photo can have at most 40 megapixels.",
        PhotoError.Heic => "HEIC photos are not supported. Send a JPEG, PNG or WebP photo.",
        PhotoError.UnsupportedType => "Only JPEG, PNG and WebP photos are supported.",
        PhotoError.Unreadable => "The photo is damaged or incomplete.",
        PhotoError.TooLargeToStore => "The photo is too large to store. Send it as a JPEG.",
        _ => throw new ArgumentOutOfRangeException(nameof(error)),
    };
}

/// <summary>A cleaned photo. Its pixels are all that is left of what was sent.</summary>
public sealed record CleanPhoto(byte[] Content, string ContentType, int Width, int Height);

public sealed record PhotoResult(CleanPhoto? Photo, PhotoError Error);

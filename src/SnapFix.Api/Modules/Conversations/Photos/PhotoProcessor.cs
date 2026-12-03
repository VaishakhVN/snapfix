using SkiaSharp;

namespace SnapFix.Api.Modules.Conversations.Photos;

/// <summary>
/// Turns untrusted bytes into a clean photo: decoded, upright, sRGB and re-encoded in the same format. Nothing else
/// survives, so location, device and text metadata cannot (ADR 0005, section 7).
/// </summary>
public sealed class PhotoProcessor(PhotoDecodeGate gate, int maxStoredBytes = PhotoRules.MaxStoredBytes)
{
    public async Task<PhotoResult> ProcessAsync(byte[] input, CancellationToken cancellationToken)
    {
        if (input.Length > PhotoRules.MaxBytes)
        {
            return Fail(PhotoError.TooManyBytes);
        }

        if (IsHeic(input))
        {
            return Fail(PhotoError.Heic);
        }

        if (FormatOf(input) is not { } format)
        {
            return Fail(PhotoError.UnsupportedType);
        }

        using var data = SKData.CreateCopy(input);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat != format || codec.Info.Width <= 0 || codec.Info.Height <= 0)
        {
            return Fail(PhotoError.Unreadable);
        }

        // Only the header has been read so far.
        if ((long)codec.Info.Width * codec.Info.Height > PhotoRules.MaxPixels)
        {
            return Fail(PhotoError.TooManyPixels);
        }

        using var slot = await gate.EnterAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var origin = format == SKEncodedImageFormat.Png ? (SKEncodedOrigin)PngOrientation.Read(input) : codec.EncodedOrigin;
        return Clean(codec, format, origin, maxStoredBytes);
    }

    private static PhotoResult Clean(SKCodec codec, SKEncodedImageFormat format, SKEncodedOrigin origin, int maxStoredBytes)
    {
        using var upright = DecodeUpright(codec, origin);
        if (upright is null)
        {
            return Fail(PhotoError.Unreadable);
        }

        using var output = new BoundedStream(maxStoredBytes);
        using (var stream = new SKManagedWStream(output))
        using (var pixels = upright.PeekPixels())
        {
            if (!pixels.Encode(stream, format, PhotoRules.Quality))
            {
                return Fail(PhotoError.Unreadable);
            }
        }

        return output.IsExceeded
            ? Fail(PhotoError.TooLargeToStore)
            : new PhotoResult(new CleanPhoto(output.ToArray(), ContentTypeOf(format), upright.Width, upright.Height), PhotoError.None);
    }

    /// <summary>Null if the pixels are not all there.</summary>
    private static SKBitmap? DecodeUpright(SKCodec codec, SKEncodedOrigin origin)
    {
        using var colors = SKColorSpace.CreateSrgb();
        var alpha = codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, alpha, colors);
        var decoded = new SKBitmap(info);
        try
        {
            // An animation's first frame, which is the default. An incomplete file is not a success.
            if (decoded.GetPixels() == IntPtr.Zero || codec.GetPixels(info, decoded.GetPixels()) != SKCodecResult.Success)
            {
                return null;
            }

            if (origin == SKEncodedOrigin.TopLeft)
            {
                var result = decoded;
                decoded = null;
                return result;
            }

            return Rotate(decoded, origin);
        }
        finally
        {
            decoded?.Dispose();
        }
    }

    private static SKBitmap Rotate(SKBitmap source, SKEncodedOrigin origin)
    {
        float w = source.Width;
        float h = source.Height;
        var swapsSides = origin >= SKEncodedOrigin.LeftTop;

        // Where each source pixel goes: x' = a x + b y + c, y' = d x + e y + f.
        var (a, b, c, d, e, f) = origin switch
        {
            SKEncodedOrigin.TopRight => (-1f, 0f, w, 0f, 1f, 0f),
            SKEncodedOrigin.BottomRight => (-1f, 0f, w, 0f, -1f, h),
            SKEncodedOrigin.BottomLeft => (1f, 0f, 0f, 0f, -1f, h),
            SKEncodedOrigin.LeftTop => (0f, 1f, 0f, 1f, 0f, 0f),
            SKEncodedOrigin.RightTop => (0f, -1f, h, 1f, 0f, 0f),
            SKEncodedOrigin.RightBottom => (0f, -1f, h, -1f, 0f, w),
            SKEncodedOrigin.LeftBottom => (0f, 1f, 0f, -1f, 0f, w),
            _ => (1f, 0f, 0f, 0f, 1f, 0f),
        };
        var info = swapsSides ? source.Info.WithSize(source.Height, source.Width) : source.Info;
        var target = new SKBitmap(info);
        using var canvas = new SKCanvas(target);
        using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
        canvas.SetMatrix(new SKMatrix(a, b, c, d, e, f, 0, 0, 1));
        canvas.DrawBitmap(source, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest), paint);
        canvas.Flush();
        return target;
    }

    private static PhotoResult Fail(PhotoError error) => new(null, error);

    private static SKEncodedImageFormat? FormatOf(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? SKEncodedImageFormat.Jpeg
        : bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? SKEncodedImageFormat.Png
        : bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8) ? SKEncodedImageFormat.Webp
        : null;

    private static bool IsHeic(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12 || !bytes[4..8].SequenceEqual("ftyp"u8))
        {
            return false;
        }

        var brand = bytes[8..12];
        return brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8) || brand.SequenceEqual("hevc"u8)
            || brand.SequenceEqual("heim"u8) || brand.SequenceEqual("heis"u8) || brand.SequenceEqual("mif1"u8)
            || brand.SequenceEqual("msf1"u8);
    }

    private static string ContentTypeOf(SKEncodedImageFormat format) => format switch
    {
        SKEncodedImageFormat.Jpeg => "image/jpeg",
        SKEncodedImageFormat.Png => "image/png",
        SKEncodedImageFormat.Webp => "image/webp",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>Stops keeping bytes at the limit. It cannot throw, because native code is writing.</summary>
    private sealed class BoundedStream(int limit) : MemoryStream
    {
        public bool IsExceeded { get; private set; }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            IsExceeded |= Length + buffer.Length > limit;
            if (!IsExceeded)
            {
                base.Write(buffer.ToArray(), 0, buffer.Length);
            }
        }
    }
}

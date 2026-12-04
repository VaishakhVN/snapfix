using SkiaSharp;
using SnapFix.Api.Modules.Conversations.Contracts;

namespace SnapFix.Api.Modules.Conversations.Photos;

/// <summary>
/// Makes a stored photo ready for a model (ADR 0010): scaled down to fit the limits, flattened onto white and re-encoded as
/// JPEG. Stored photos are already clean, upright and sRGB. Decoding takes the process-wide decode slot that ingestion uses,
/// so at most one photo is decoded at a time in this process, whatever the number of turns.
/// </summary>
public sealed class ModelImagePreparer(PhotoDecodeGate gate)
{
    public const string MediaType = "image/jpeg";

    /// <summary>Tried in order until the image fits its byte limit.</summary>
    public static IReadOnlyList<int> Qualities { get; } = [85, 70, 55];

    /// <summary>Null if the photo cannot be decoded or does not fit the limits at any quality.</summary>
    public async Task<PreparedImage?> PrepareAsync(byte[] stored, ImageLimits limits, CancellationToken cancellationToken)
    {
        using var data = SKData.CreateCopy(stored);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0
            || (long)codec.Info.Width * codec.Info.Height > PhotoRules.MaxPixels)
        {
            return null;
        }

        var (width, height) = Fit(codec.Info.Width, codec.Info.Height, limits);
        using var slot = await gate.EnterAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        using var colors = SKColorSpace.CreateSrgb();
        using var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque, colors));
        using (var decoded = Decode(codec, width, height, colors))
        {
            if (decoded is null)
            {
                return null;
            }

            using var image = SKImage.FromBitmap(decoded);
            using var canvas = new SKCanvas(target);
            canvas.Clear(SKColors.White);
            canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKCubicResampler.Mitchell));
            canvas.Flush();
        }

        using var pixels = target.PeekPixels();
        foreach (var quality in Qualities)
        {
            using var encoded = pixels.Encode(SKEncodedImageFormat.Jpeg, quality);
            if (encoded is not null && encoded.Size <= limits.BytesPerImage)
            {
                return new PreparedImage(encoded.ToArray(), MediaType, width, height);
            }
        }

        return null;
    }

    /// <summary>The largest size within both the long edge and the pixel limit, never larger than the photo.</summary>
    public static (int Width, int Height) Fit(int width, int height, ImageLimits limits)
    {
        var scale = Math.Min(
            1.0,
            Math.Min((double)limits.LongEdge / Math.Max(width, height), Math.Sqrt(limits.Pixels / ((double)width * height))));
        return (Math.Max(1, (int)Math.Floor(width * scale)), Math.Max(1, (int)Math.Floor(height * scale)));
    }

    /// <summary>
    /// At the smallest size the codec can produce that is not below the target (JPEG scales while decoding, which keeps the
    /// decoded image small), else at full size. Null if the pixels are not all there.
    /// </summary>
    private static SKBitmap? Decode(SKCodec codec, int width, int height, SKColorSpace colors)
    {
        var alpha = codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
        var scaled = codec.GetScaledDimensions((float)width / codec.Info.Width);
        var sizes = scaled.Width >= width && scaled.Height >= height && scaled != codec.Info.Size
            ? new[] { scaled, codec.Info.Size }
            : [codec.Info.Size];
        foreach (var size in sizes)
        {
            var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, alpha, colors);
            var bitmap = new SKBitmap(info);
            var result = bitmap.GetPixels() == IntPtr.Zero ? SKCodecResult.InternalError : codec.GetPixels(info, bitmap.GetPixels());
            if (result == SKCodecResult.Success)
            {
                return bitmap;
            }

            bitmap.Dispose();
            if (result != SKCodecResult.InvalidScale)
            {
                return null;
            }
        }

        return null;
    }
}

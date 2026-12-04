using SkiaSharp;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Photos;

namespace SnapFix.UnitTests.Conversations;

/// <summary>A stored photo made ready for a model (ADR 0010), with photos built here.</summary>
public sealed class ModelImagePreparerTests : IDisposable
{
    private static readonly ImageLimits Limits = new TurnLimits().Images;

    private readonly PhotoDecodeGate _gate = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_stated_limits_are_those_of_the_ADR()
    {
        Assert.Equal(new ImageLimits(1568, 1_150_000, 1024 * 1024, 3 * 1024 * 1024), Limits);
        Assert.Equal(3, new TurnLimits().MaxImages);
    }

    [Theory]
    [InlineData(100, 50, 100, 50)]
    [InlineData(1568, 700, 1568, 700)]
    [InlineData(7296, 5472, 1238, 928)]
    [InlineData(5472, 7296, 928, 1238)]
    [InlineData(4000, 1000, 1568, 392)]
    [InlineData(40000, 10, 1568, 1)]
    public void A_photo_is_scaled_down_to_both_limits_and_never_up(int width, int height, int expectedWidth, int expectedHeight)
    {
        var (w, h) = ModelImagePreparer.Fit(width, height, Limits);

        Assert.Equal((expectedWidth, expectedHeight), (w, h));
        Assert.True(Math.Max(w, h) <= Limits.LongEdge && (long)w * h <= Limits.Pixels);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public async Task A_large_photo_becomes_a_JPEG_within_every_limit(SKEncodedImageFormat format)
    {
        var image = await Preparer().PrepareAsync(Noise(format, 3000, 2000), Limits, Ct);

        Assert.NotNull(image);
        Assert.Equal("image/jpeg", image.MediaType);
        Assert.Equal((1313, 875), (image.Width, image.Height));
        Assert.InRange(image.Content.Length, 1, Limits.BytesPerImage);
        using var codec = SKCodec.Create(SKData.CreateCopy(image.Content));
        Assert.Equal(SKEncodedImageFormat.Jpeg, codec.EncodedFormat);
        Assert.Equal((1313, 875), (codec.Info.Width, codec.Info.Height));
    }

    [Fact]
    public async Task A_small_photo_keeps_its_size_and_its_colours()
    {
        var image = await Preparer().PrepareAsync(TestPhotos.Create(SKEncodedImageFormat.Png, 64, 32), Limits, Ct);

        Assert.NotNull(image);
        Assert.Equal((64, 32), (image.Width, image.Height));
        using var bitmap = SKBitmap.Decode(image.Content);
        AssertNear(SKColors.Red, bitmap.GetPixel(8, 4));
        AssertNear(SKColors.Blue, bitmap.GetPixel(8, 28));
    }

    [Fact]
    public async Task Transparency_becomes_white()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(40, 20, SKColorType.Rgba8888, SKAlphaType.Premul));
        bitmap.Erase(SKColors.Transparent);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);

        var image = await Preparer().PrepareAsync(data.ToArray(), Limits, Ct);

        using var prepared = SKBitmap.Decode(image!.Content);
        AssertNear(SKColors.White, prepared.GetPixel(20, 10));
    }

    [Fact]
    public async Task An_unreadable_photo_or_one_that_never_fits_its_bytes_is_refused()
    {
        Assert.Null(await Preparer().PrepareAsync([0xFF, 0xD8, 0xFF, 0x00, 0x01], Limits, Ct));
        Assert.Null(await Preparer().PrepareAsync(Noise(SKEncodedImageFormat.Png, 600, 400), Limits with { BytesPerImage = 4096 }, Ct));
    }

    [Fact]
    public async Task Preparing_waits_for_the_decode_slot_that_ingestion_uses()
    {
        var photo = TestPhotos.Create(SKEncodedImageFormat.Png, 64, 32);
        var held = await _gate.EnterAsync(Ct);

        var waiting = Preparer().PrepareAsync(photo, Limits, Ct);
        await Task.Delay(200, Ct);
        Assert.False(waiting.IsCompleted);

        held.Dispose();
        Assert.NotNull(await waiting);
    }

    public void Dispose() => _gate.Dispose();

    private ModelImagePreparer Preparer() => new(_gate);

    private static void AssertNear(SKColor expected, SKColor actual)
    {
        Assert.InRange(Math.Abs(expected.Red - actual.Red), 0, 24);
        Assert.InRange(Math.Abs(expected.Green - actual.Green), 0, 24);
        Assert.InRange(Math.Abs(expected.Blue - actual.Blue), 0, 24);
    }

    /// <summary>Random pixels, the hardest case for the encoder.</summary>
    private static byte[] Noise(SKEncodedImageFormat format, int width, int height)
    {
        var random = new Random(7);
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(bitmap.GetPixelSpan());
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = 0xFF000000 | (uint)random.Next(1 << 24);
        }

        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }
}

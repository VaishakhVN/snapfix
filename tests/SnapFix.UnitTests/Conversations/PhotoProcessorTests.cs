using System.Text;
using SkiaSharp;
using SnapFix.Api.Modules.Conversations.Photos;

namespace SnapFix.UnitTests.Conversations;

public sealed class PhotoProcessorTests : IDisposable
{
    private readonly PhotoDecodeGate _gate = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<SKEncodedImageFormat> Formats =>
        [SKEncodedImageFormat.Jpeg, SKEncodedImageFormat.Png, SKEncodedImageFormat.Webp];

    public void Dispose() => _gate.Dispose();

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Only_the_pixels_survive(SKEncodedImageFormat format)
    {
        var sent = TestPhotos.WithMetadata(format, TestPhotos.Create(format));
        Assert.Contains(TestPhotos.Marker, Latin1(sent), StringComparison.Ordinal);

        var photo = await CleanAsync(sent);

        Assert.Equal($"image/{format.ToString().ToLowerInvariant()}", photo.ContentType);
        Assert.Equal((64, 32), (photo.Width, photo.Height));
        Assert.DoesNotContain(TestPhotos.Marker, Latin1(photo.Content), StringComparison.Ordinal);
        // Colour profiles and structure only. JPEG's are APP0 (JFIF) and APP2 (ICC), tables and the frame.
        HashSet<string> allowed =
        [
            "E0", "E2", "DB", "C0", "C2", "C4", "DD",
            "IHDR", "sRGB", "gAMA", "cHRM", "iCCP", "cICP", "sBIT", "IDAT", "IEND",
            "VP8 ", "VP8L", "VP8X", "ICCP", "ALPH",
        ];
        Assert.Empty(TestPhotos.Parts(photo.Content).Except(allowed));
        AssertCorners(photo.Content, "0123");
    }

    [Theory]
    [InlineData(1, "0123")]
    [InlineData(2, "1032")]
    [InlineData(3, "3210")]
    [InlineData(4, "2301")]
    [InlineData(5, "0213")]
    [InlineData(6, "2031")]
    [InlineData(7, "3120")]
    [InlineData(8, "1302")]
    public async Task Every_orientation_becomes_upright(ushort orientation, string corners)
    {
        foreach (var format in Formats.Select(f => f.Data))
        {
            var photo = await CleanAsync(TestPhotos.WithMetadata(format, TestPhotos.Create(format), orientation));

            Assert.Equal((format, orientation < 5 ? (64, 32) : (32, 64)), (format, (photo.Width, photo.Height)));
            AssertCorners(photo.Content, corners);
        }
    }

    /// <summary>Every byte of a photo's EXIF changed and every length cut: no crash, whatever the result.</summary>
    [Fact]
    public void Damaged_orientation_data_is_harmless()
    {
        var png = TestPhotos.WithMetadata(SKEncodedImageFormat.Png, TestPhotos.Create(SKEncodedImageFormat.Png), 6);
        Assert.Equal(6, PngOrientation.Read(png));
        for (var i = 0; i < png.Length; i++)
        {
            foreach (byte value in (byte[])[0, 1, 0x7F, 0x80, 0xFF])
            {
                var damaged = (byte[])png.Clone();
                damaged[i] = value;
                Assert.InRange(PngOrientation.Read(damaged), 1, 8);
            }

            Assert.InRange(PngOrientation.Read(png.AsSpan(0, i)), 1, 8);
        }
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task An_incomplete_photo_is_refused(SKEncodedImageFormat format)
    {
        var sent = TestPhotos.Create(format, 400, 400);

        Assert.Equal(PhotoError.Unreadable, await FailAsync(sent[..(sent.Length / 2)]));
        Assert.Equal(PhotoError.Unreadable, await FailAsync(sent[..16]));
    }

    [Fact]
    public async Task The_bytes_decide_the_type()
    {
        byte[] jpegThenPng = [0xFF, 0xD8, 0xFF, .. TestPhotos.Create(SKEncodedImageFormat.Png)];

        Assert.Equal(PhotoError.Unreadable, await FailAsync(jpegThenPng));
        Assert.Equal(PhotoError.UnsupportedType, await FailAsync([]));
        Assert.Equal(PhotoError.UnsupportedType, await FailAsync(Encoding.ASCII.GetBytes("<svg onload='x()'/>")));
        Assert.Equal(PhotoError.UnsupportedType, await FailAsync(Encoding.ASCII.GetBytes("GIF89a..........")));
        Assert.Equal(PhotoError.UnsupportedType, await FailAsync(Encoding.ASCII.GetBytes("\0\0\0\u0018ftypmp42....")));
        Assert.Equal(PhotoError.Heic, await FailAsync(Encoding.ASCII.GetBytes("\0\0\0\u0018ftypheic....")));
        Assert.Equal(PhotoError.Heic, await FailAsync(Encoding.ASCII.GetBytes("\0\0\0\u0018ftypmif1....")));
    }

    [Fact]
    public async Task Bytes_are_limited_at_exactly_10_MB()
    {
        var photo = TestPhotos.Create(SKEncodedImageFormat.Jpeg);
        var padded = new byte[10 * 1024 * 1024];
        photo.CopyTo(padded, 0); // trailing data is ignored

        Assert.Equal((64, 32), ((await CleanAsync(padded)).Width, 32));
        Assert.Equal(PhotoError.TooManyBytes, await FailAsync([.. padded, 0]));
    }

    [Fact]
    public async Task Pixels_are_limited_at_exactly_40_million_before_anything_is_decoded()
    {
        Assert.Equal(8000, (await CleanAsync(TestPhotos.Create(SKEncodedImageFormat.Png, 8000, 5000))).Width);

        // With no slot free, only a refusal that decodes nothing can finish.
        using var slot = await _gate.EnterAsync(Ct);
        Assert.Equal(PhotoError.TooManyPixels, await FailAsync(TestPhotos.PngClaiming(8001, 5000)).WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Equal(PhotoError.TooManyPixels, await FailAsync(TestPhotos.PngClaiming(65535, 65535)).WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    [Fact]
    public async Task A_photo_that_grows_too_much_is_refused()
    {
        var processor = new PhotoProcessor(_gate, maxStoredBytes: 100);

        Assert.Equal(PhotoError.TooLargeToStore, (await processor.ProcessAsync(TestPhotos.Create(SKEncodedImageFormat.Png), Ct)).Error);
    }

    [Fact]
    public async Task A_photo_waits_for_the_only_decode_slot()
    {
        var first = await _gate.EnterAsync(Ct);

        var waiting = CleanAsync(TestPhotos.Create(SKEncodedImageFormat.Png));
        await Task.Delay(200, Ct);
        Assert.False(waiting.IsCompleted);
        first.Dispose();
        first.Dispose(); // gives back one slot, not two
        await waiting;

        using var second = await _gate.EnterAsync(Ct);
        Assert.False(_gate.EnterAsync(Ct).IsCompleted);
    }

    [Fact]
    public async Task Slots_are_returned_after_success_failure_and_cancellation()
    {
        var bad = TestPhotos.Create(SKEncodedImageFormat.Png, 400, 400)[..200];
        for (var i = 0; i < 5; i++)
        {
            await CleanAsync(TestPhotos.Create(SKEncodedImageFormat.Webp));
            await FailAsync(bad);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PhotoProcessor(_gate)
                .ProcessAsync(TestPhotos.Create(SKEncodedImageFormat.Png), new CancellationToken(canceled: true)));
        }

        using var slot = await _gate.EnterAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    private async Task<CleanPhoto> CleanAsync(byte[] input)
    {
        var result = await new PhotoProcessor(_gate).ProcessAsync(input, Ct);
        Assert.Equal(PhotoError.None, result.Error);
        return result.Photo!;
    }

    private async Task<PhotoError> FailAsync(byte[] input)
    {
        var result = await new PhotoProcessor(_gate).ProcessAsync(input, Ct);
        Assert.Null(result.Photo);
        Assert.NotEmpty(result.Error.Describe());
        return result.Error;
    }

    /// <summary>Which original quadrant is at the top left, top right, bottom left and bottom right.</summary>
    private static void AssertCorners(byte[] content, string expected)
    {
        using var bitmap = SKBitmap.Decode(content);
        var actual = string.Concat(new[] { (1, 1), (3, 1), (1, 3), (3, 3) }.Select(p =>
        {
            var c = bitmap.GetPixel(bitmap.Width * p.Item1 / 4, bitmap.Height * p.Item2 / 4);
            return Array.FindIndex(TestPhotos.Quadrants, q =>
                Math.Abs(q.Red - c.Red) + Math.Abs(q.Green - c.Green) + Math.Abs(q.Blue - c.Blue) < 90);
        }));
        Assert.Equal(expected, actual);
    }

    private static string Latin1(byte[] bytes) => Encoding.Latin1.GetString(bytes);
}

using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;
using SkiaSharp;

namespace SnapFix.UnitTests.Conversations;

/// <summary>Photos built here, with invented metadata: nothing comes from a real device or place.</summary>
internal static class TestPhotos
{
    public const string Marker = "SECRET";

    public static readonly SKColor[] Quadrants = [SKColors.Red, SKColors.Lime, SKColors.Blue, SKColors.White];

    /// <summary>Red, green over blue, white.</summary>
    public static byte[] Create(SKEncodedImageFormat format, int width = 64, int height = 32)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        {
            for (var i = 0; i < 4; i++)
            {
                using var paint = new SKPaint { Color = Quadrants[i] };
                canvas.DrawRect(i % 2 * width / 2f, i / 2 * height / 2f, width / 2f, height / 2f, paint);
            }
        }

        using var pixels = bitmap.PeekPixels();
        using var data = pixels.Encode(format, 95);
        return data!.ToArray();
    }

    /// <summary>Adds what cameras and editors add: EXIF with GPS and orientation, XMP, comments, trailing data.</summary>
    public static byte[] WithMetadata(SKEncodedImageFormat format, byte[] photo, ushort orientation = 1) => format switch
    {
        SKEncodedImageFormat.Jpeg => Jpeg(photo, orientation),
        SKEncodedImageFormat.Png => Png(photo, orientation),
        _ => Webp(photo, orientation),
    };

    /// <summary>The names of a file's parts, to find any that should not be there.</summary>
    public static HashSet<string> Parts(byte[] file)
    {
        var parts = new HashSet<string>();
        if (file[0] == 0xFF)
        {
            for (var i = 2; file[i + 1] != 0xDA; i += 2 + BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(i + 2)))
            {
                parts.Add($"{file[i + 1]:X2}");
            }
        }
        else if (file[0] == 0x89)
        {
            for (var i = 8; i < file.Length; i += 12 + (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(i)))
            {
                parts.Add(Encoding.ASCII.GetString(file, i + 4, 4));
            }
        }
        else
        {
            for (var i = 12; i < file.Length;)
            {
                parts.Add(Encoding.ASCII.GetString(file, i, 4));
                var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(i + 4));
                i += 8 + size + (size % 2);
            }
        }

        return parts;
    }

    /// <summary>A PNG that claims these dimensions but has none of the pixels.</summary>
    public static byte[] PngClaiming(int width, int height)
    {
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;
        return [.. PngSignature, .. Chunk("IHDR", header), .. Chunk("IDAT", []), .. Chunk("IEND", [])];
    }

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] Xmp => Ascii($"<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">{Marker}-XMP</x:xmpmeta>");

    private static byte[] Jpeg(byte[] photo, ushort orientation)
    {
        byte[] Segment(byte marker, byte[] body)
        {
            var length = body.Length + 2;
            return [0xFF, marker, (byte)(length >> 8), (byte)length, .. body];
        }

        return
        [
            0xFF, 0xD8,
            .. Segment(0xE1, [.. Ascii("Exif\0\0"), .. Exif(orientation)]),
            .. Segment(0xE1, [.. Ascii("http://ns.adobe.com/xap/1.0/\0"), .. Xmp]),
            .. Segment(0xED, Ascii($"Photoshop 3.0\0{Marker}-IPTC")),
            .. Segment(0xFE, Ascii($"{Marker}-COMMENT")),
            .. photo.AsSpan(2),
            .. Ascii($"{Marker}-TRAILER"),
        ];
    }

    private static byte[] Png(byte[] photo, ushort orientation)
    {
        const int afterHeader = 8 + 25;
        return
        [
            .. photo.AsSpan(0, afterHeader),
            .. Chunk("eXIf", Exif(orientation)),
            .. Chunk("tEXt", Ascii($"Comment\0{Marker}-TEXT")),
            .. Chunk("iTXt", [.. Ascii("XML:com.adobe.xmp\0\0\0\0\0"), .. Xmp]),
            .. Chunk("tIME", [7, 234, 12, 3, 1, 2, 3]),
            .. photo.AsSpan(afterHeader),
            .. Ascii($"{Marker}-TRAILER"),
        ];
    }

    private static byte[] Webp(byte[] photo, ushort orientation)
    {
        static byte[] Riff(string name, byte[] body)
        {
            var size = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(size, body.Length);
            return [.. Ascii(name), .. size, .. body, .. new byte[body.Length % 2]];
        }

        using var codec = SKCodec.Create(new MemoryStream(photo));
        var (w, h) = (codec.Info.Width - 1, codec.Info.Height - 1);
        // Flags: EXIF and XMP. Then the size, less one, in three bytes each.
        byte[] extended = [0x0C, 0, 0, 0, (byte)w, (byte)(w >> 8), 0, (byte)h, (byte)(h >> 8), 0];
        byte[] body =
        [
            .. Ascii("WEBP"), .. Riff("VP8X", extended), .. photo.AsSpan(12),
            .. Riff("EXIF", Exif(orientation)), .. Riff("XMP ", Xmp),
        ];
        return Riff("RIFF", body);
    }

    private static byte[] Chunk(string name, byte[] body)
    {
        byte[] named = [.. Ascii(name), .. body];
        var length = new byte[4];
        var crc = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, body.Length);
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32.HashToUInt32(named));
        return [.. length, .. named, .. crc];
    }

    /// <summary>IFD0 with make, orientation and GPS; a GPS directory with latitude and longitude.</summary>
    private static byte[] Exif(ushort orientation)
    {
        using var stream = new MemoryStream();
        void U16(int value) => stream.Write([(byte)(value >> 8), (byte)value]);
        void U32(int value) => stream.Write([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
        void Entry(int tag, int type, int count)
        {
            U16(tag);
            U16(type);
            U32(count);
        }

        var make = Ascii($"{Marker}-MAKE\0\0");
        const int gps = 8 + 2 + (3 * 12) + 4;
        const int values = gps + 2 + (4 * 12) + 4;
        stream.Write(Ascii("MM\0*"));
        U32(8);
        U16(3);
        Entry(0x010F, 2, make.Length);
        U32(values);
        Entry(0x0112, 3, 1);
        U16(orientation);
        U16(0);
        Entry(0x8825, 4, 1);
        U32(gps);
        U32(0);
        U16(4);
        Entry(1, 2, 2);
        stream.Write(Ascii("N\0\0\0"));
        Entry(2, 5, 3);
        U32(values + make.Length);
        Entry(3, 2, 2);
        stream.Write(Ascii("E\0\0\0"));
        Entry(4, 5, 3);
        U32(values + make.Length + 24);
        U32(0);
        stream.Write(make);
        foreach (var value in (int[])[12, 34, 56, 78, 9, 10])
        {
            U32(value);
            U32(1);
        }

        return stream.ToArray();
    }
}

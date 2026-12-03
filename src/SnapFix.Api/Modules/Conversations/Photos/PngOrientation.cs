using System.Buffers.Binary;

namespace SnapFix.Api.Modules.Conversations.Photos;

/// <summary>
/// Reads the orientation from a PNG's eXIf chunk, which the decoder ignores. Anything unexpected means upright; it
/// never throws, because the bytes are untrusted.
/// </summary>
internal static class PngOrientation
{
    private const int Upright = 1;

    /// <summary>1 to 8, as in EXIF.</summary>
    public static int Read(ReadOnlySpan<byte> png)
    {
        var rest = png.Length < 8 ? [] : png[8..];
        while (rest.Length >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(rest);
            if (length > (uint)(rest.Length - 12))
            {
                return Upright;
            }

            if (rest[4..8].SequenceEqual("eXIf"u8))
            {
                return ReadTiff(rest.Slice(8, (int)length));
            }

            rest = rest[(12 + (int)length)..];
        }

        return Upright;
    }

    private static int ReadTiff(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8)
        {
            return Upright;
        }

        var isBigEndian = tiff[..4].SequenceEqual("MM\0*"u8);
        if (!isBigEndian && !tiff[..4].SequenceEqual("II*\0"u8))
        {
            return Upright;
        }

        var directory = isBigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(tiff[4..])
            : BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]);
        if (directory > (uint)(tiff.Length - 2))
        {
            return Upright;
        }

        var entries = tiff[((int)directory + 2)..];
        var count = U16(tiff[(int)directory..], isBigEndian);
        for (var i = 0; i < count && entries.Length >= 12; i++, entries = entries[12..])
        {
            // Tag 0x0112, one 16-bit value.
            if (U16(entries, isBigEndian) == 0x0112 && U16(entries[2..], isBigEndian) == 3)
            {
                var value = U16(entries[8..], isBigEndian);
                return value is >= 1 and <= 8 ? value : Upright;
            }
        }

        return Upright;
    }

    private static int U16(ReadOnlySpan<byte> bytes, bool isBigEndian) =>
        isBigEndian ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);
}

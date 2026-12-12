using System.Buffers.Binary;

namespace Arcadary.Core;

/// <summary>Bound the encoded file and the raster before passing the same bytes to the image decoder.</summary>
public static class ArtworkFile
{
    internal const int MaxBytes = 16 * 1024 * 1024;

    public static byte[]? Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            long length = file.Length;
            if (length is < 24 or > MaxBytes)
                return null;
            var bytes = new byte[(int)length];
            file.ReadExactly(bytes);
            return Fits(bytes, Path.GetExtension(path)) ? bytes : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static bool Fits(ReadOnlySpan<byte> data, string extension)
    {
        if (extension == ".png")
            return data.Length >= 24 && data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
                data[12..16].SequenceEqual("IHDR"u8) &&
                Allowed(BinaryPrimitives.ReadUInt32BigEndian(data[16..]), BinaryPrimitives.ReadUInt32BigEndian(data[20..]));

        if (extension != ".webp" || data.Length < 30 || !data.StartsWith("RIFF"u8) || !data[8..12].SequenceEqual("WEBP"u8))
            return false;
        // Check the extended canvas as well as the actual still image. Animated files aren't tile artwork.
        for (var chunks = data[12..]; chunks.Length >= 8;)
        {
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(chunks[4..]);
            if (length > chunks.Length - 8)
                return false;
            var payload = chunks.Slice(8, (int)length);
            if (chunks.StartsWith("VP8X"u8))
            {
                if (length != 10 || (payload[0] & 2) != 0 ||
                    !Allowed(1 + Uint24(payload[4..]), 1 + Uint24(payload[7..])))
                    return false;
            }
            else if (chunks.StartsWith("VP8L"u8))
            {
                if (length < 5 || payload[0] != 0x2f)
                    return false;
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(payload[1..]);
                return Allowed(1 + (bits & 0x3fff), 1 + ((bits >> 14) & 0x3fff));
            }
            else if (chunks.StartsWith("VP8 "u8))
            {
                return length >= 10 && Allowed(BinaryPrimitives.ReadUInt16LittleEndian(payload[6..]) & 0x3fffu,
                    BinaryPrimitives.ReadUInt16LittleEndian(payload[8..]) & 0x3fffu);
            }
            int next = 8 + (int)length + (int)(length & 1);
            if (next >= chunks.Length)
                return false;
            chunks = chunks[next..];
        }
        return false;
    }

    private static uint Uint24(ReadOnlySpan<byte> bytes) => (uint)(bytes[0] | bytes[1] << 8 | bytes[2] << 16);
    private static bool Allowed(uint width, uint height) =>
        width is > 0 and <= 4096 && height is > 0 and <= 4096 && width * height <= 4096 * 2160;
}

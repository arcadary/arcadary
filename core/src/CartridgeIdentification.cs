using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Arcadary.Core;

internal static class CartridgeIdentification
{
    internal const int MaxCartridgeBytes = 16 * 1024 * 1024;
    internal const int MaxN64CartridgeBytes = 64 * 1024 * 1024;
    internal const int MaxGameBoyCartridgeBytes = 8 * 1024 * 1024;
    private const int A78HeaderBytes = 128;
    private const int MaxAtariPayloadBytes = 1024 * 1024;
    private const int MaxAtari2600Bytes = 512 * 1024;
    private const int SmdHeaderBytes = 512;

    internal static NesIdentity IdentifyNes(ReadOnlySpan<byte> image)
    {
        if (image.Length < 16 || image.Length > MaxCartridgeBytes || !image.StartsWith("NES\u001a"u8))
            throw new InvalidDataException("Expected an iNES or NES 2.0 cartridge image.");

        bool nes2 = (image[7] & 0x0c) == 8;
        int prgHigh = nes2 ? image[9] & 15 : 0;
        int chrHigh = nes2 ? image[9] >> 4 : 0;
        ulong prgSize = CartridgeDataSize(image[4], prgHigh, 16 * 1024);
        ulong chrSize = CartridgeDataSize(image[5], chrHigh, 8 * 1024);
        int start = (image[6] & 4) != 0 ? 528 : 16;
        // Check separately so even a bogus NES 2.0 exponent cannot overflow a sum.
        if (prgSize == 0 || image.Length < start || prgSize > (ulong)(image.Length - start) ||
            chrSize > (ulong)(image.Length - start) - prgSize)
            throw new InvalidDataException("The NES cartridge image is truncated or has an invalid size.");

        return new NesIdentity(GameChecksum.Sha1(image), GameChecksum.Sha1(image[16..]));
    }

    private static ulong CartridgeDataSize(byte low, int high, int unit)
    {
        if (high != 15)
            return (ulong)((high << 8) | low) * (ulong)unit;
        int exponent = low >> 2;
        return exponent > 24 ? MaxCartridgeBytes + 1UL : (1UL << exponent) * (ulong)((low & 3) * 2 + 1);
    }

    internal static NesIdentity Identify(ReadOnlySpan<byte> image, string extension)
    {
        if (extension == ".nes")
            return IdentifyNes(image);

        var system = GameSystems.ForExtension(extension);
        if (system == GameSystem.MegaDrive)
            return IdentifyMegaDrive(image, extension);
        if (system == GameSystem.Snes)
            return IdentifySnes(image);
        if (system == GameSystem.N64)
            return IdentifyN64(image);
        if (system is GameSystem.GameBoy or GameSystem.GameBoyColor)
            return IdentifyGameBoy(image, system);
        if (system is GameSystem.C64 or GameSystem.Amiga)
        {
            if (system == GameSystem.Amiga)
                AmigaDisk.Validate(image.Length);
            else
                C64Media.Validate(image, extension);
            string sha1 = GameChecksum.Sha1(image);
            return new NesIdentity(sha1, sha1) { System = system };
        }

        bool headered = image.Length >= A78HeaderBytes && image[1..10].SequenceEqual("ATARI7800"u8);
        bool expectsHeader = extension == ".a78";
        int headerBytes = expectsHeader ? A78HeaderBytes : 0;
        int payloadBytes = image.Length - headerBytes;
        if (headered != expectsHeader || payloadBytes <= 0 || image.Length > (extension == ".bin" ? MaxAtariPayloadBytes : MaxBytesFor(extension)) ||
            (!expectsHeader && image.StartsWith("ProSystem"u8)) ||
            (extension == ".a26" && image.StartsWith("NES\u001a"u8)))
            throw new InvalidDataException("Expected a complete Atari cartridge.");
        if (headered)
        {
            uint declared = BinaryPrimitives.ReadUInt32BigEndian(image[49..53]);
            if (declared == 0 || declared > (uint)payloadBytes)
                throw new InvalidDataException("The Atari 7800 cartridge is truncated or its header size is invalid.");
        }

        string full = GameChecksum.Sha1(image);
        return new NesIdentity(full, headered ? GameChecksum.Sha1(image[headerBytes..]) : full)
        {
            System = system,
        };
    }

    internal static bool HasMegaDriveHeader(ReadOnlySpan<byte> image)
    {
        if (image.Length < 0x200 || image[1..10].SequenceEqual("ATARI7800"u8) ||
            image.StartsWith("SEGADISCSYSTEM"u8))
            return false;

        var header = image[0x100..];
        return header.StartsWith("SEGA"u8) && !header.StartsWith("SEGA 32X"u8) &&
            !header.StartsWith("SEGA PICO"u8) && !header.StartsWith("SEGATOYS PICO"u8) &&
            !header.StartsWith("SEGA TOYS PICO"u8) && !header.StartsWith("SEGA IAC"u8) &&
            (image.Length <= 0x512 || !image[0x512..].StartsWith("MARS Initial & Security Program"u8));
    }

    private static NesIdentity IdentifyMegaDrive(ReadOnlySpan<byte> image, string extension)
    {
        const int blockBytes = 16 * 1024;
        if (image.Length > MaxBytesFor(extension))
            throw new InvalidDataException("The Mega Drive cartridge exceeds the size limit.");

        ReadOnlySpan<byte> rom = image;
        if (extension == ".smd")
        {
            if (image.Length < SmdHeaderBytes + blockBytes || (image.Length - SmdHeaderBytes) % blockBytes != 0 ||
                image[1] != 3 || image[2..8].ContainsAnyExcept((byte)0) || image[8] != 0xaa || image[9] != 0xbb)
                throw new InvalidDataException("Expected a complete, single-file SMD cartridge.");

            var decoded = GC.AllocateUninitializedArray<byte>(image.Length - SmdHeaderBytes);
            for (int offset = 0; offset < decoded.Length; offset += blockBytes)
            {
                var block = image.Slice(SmdHeaderBytes + offset, blockBytes);
                for (int i = 0; i < blockBytes / 2; i++)
                {
                    decoded[offset + 2 * i] = block[blockBytes / 2 + i];
                    decoded[offset + 2 * i + 1] = block[i];
                }
            }
            rom = decoded;
        }

        if (rom.Length % 2 != 0 || !HasMegaDriveHeader(rom))
            throw new InvalidDataException("Expected a Mega Drive cartridge with a SEGA header.");

        string full = GameChecksum.Sha1(image);
        return new NesIdentity(full, extension == ".smd" ? GameChecksum.Sha1(rom) : full) { System = GameSystem.MegaDrive };
    }

    private static NesIdentity IdentifyN64(ReadOnlySpan<byte> image)
    {
        if (image.Length < 4096 || image.Length > MaxN64CartridgeBytes || image.Length % sizeof(uint) != 0)
            throw new InvalidDataException("Expected a complete Nintendo 64 cartridge image.");

        uint byteOrder = BinaryPrimitives.ReadUInt32BigEndian(image);
        string full = GameChecksum.Sha1(image);
        if (byteOrder == 0x80371240)
            return new NesIdentity(full, full) { System = GameSystem.N64 };

        int swap = byteOrder switch
        {
            0x37804012 => 1,
            0x40123780 => 3,
            _ => throw new InvalidDataException("The Nintendo 64 cartridge has an unrecognized header."),
        };
        using var normalized = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        Span<byte> block = stackalloc byte[4096];
        for (int offset = 0; offset < image.Length; offset += block.Length)
        {
            int count = Math.Min(block.Length, image.Length - offset);
            for (int i = 0; i < count; i++)
                block[i] = image[offset + (i ^ swap)];
            normalized.AppendData(block[..count]);
        }
        return new NesIdentity(full, Convert.ToHexStringLower(normalized.GetHashAndReset())) { System = GameSystem.N64 };
    }

    private static NesIdentity IdentifySnes(ReadOnlySpan<byte> image)
    {
        const int cartridgeBank = 32 * 1024;
        const int copierHeader = 512;
        int headerBytes = image.Length % cartridgeBank == copierHeader ? copierHeader : 0;
        var rom = image[headerBytes..];
        if (rom.Length < cartridgeBank || image.Length > MaxCartridgeBytes ||
            image.StartsWith("NES\u001a"u8) || image[1..10].SequenceEqual("ATARI7800"u8))
            throw new InvalidDataException("Expected a complete SNES cartridge image.");

        string full = GameChecksum.Sha1(image);
        return new NesIdentity(full, headerBytes == 0 ? full : GameChecksum.Sha1(rom)) { System = GameSystem.Snes };
    }

    private static NesIdentity IdentifyGameBoy(ReadOnlySpan<byte> image, GameSystem system)
    {
        const int bankBytes = 16 * 1024;
        if (image.Length < 2 * bankBytes || image.Length > MaxGameBoyCartridgeBytes || image.Length % bankBytes != 0)
            throw new InvalidDataException("Expected a complete Game Boy cartridge image.");

        int banks = image[0x148] switch
        {
            <= 8 and var shift => 2 << shift,
            0x52 => 72,
            0x53 => 80,
            0x54 => 96,
            _ => 0,
        };
        if (banks == 0 || banks * bankBytes > image.Length)
            throw new InvalidDataException("The Game Boy cartridge is truncated or its header size is invalid.");

        byte checksum = 0;
        foreach (byte value in image[0x134..0x14d])
            checksum = unchecked((byte)(checksum - value - 1));
        if (image[0x14d] != checksum)
            throw new InvalidDataException("The Game Boy cartridge header checksum is invalid.");

        if (image[0x143] == 0xc0)
            system = GameSystem.GameBoyColor;
        if (system == GameSystem.GameBoyColor && image[0x143] is not (0x80 or 0xc0))
            throw new InvalidDataException("Expected a Game Boy Color cartridge. Use .gb for original Game Boy cartridges.");

        string full = GameChecksum.Sha1(image);
        return new NesIdentity(full, full) { System = system };
    }

    internal static int MaxBytesFor(string extension) => extension switch
    {
        ".a78" => MaxAtariPayloadBytes + A78HeaderBytes,
        ".a26" => MaxAtari2600Bytes,
        ".smd" => MaxCartridgeBytes + SmdHeaderBytes,
        ".z64" or ".v64" or ".n64" => MaxN64CartridgeBytes,
        ".gb" or ".gbc" => MaxGameBoyCartridgeBytes,
        ".crt" => C64Media.MaxCartridgeBytes,
        ".d64" or ".t64" or ".g64" => C64Media.MaxBytes,
        ".nib" => C64Media.MaxNibBytes,
        ".adf" => AmigaDisk.Bytes,
        ".tap" => C64Media.MaxTapBytes,
        _ => MaxCartridgeBytes,
    };

    internal static void ValidateIdentifiedRawSize(int length, string extension)
    {
        if (length > (extension == ".bin" ? MaxAtariPayloadBytes : MaxBytesFor(extension)) ||
            (extension == ".bin" && length <= A78HeaderBytes))
            throw new InvalidDataException("The file is outside the Atari cartridge size limit.");
    }
}

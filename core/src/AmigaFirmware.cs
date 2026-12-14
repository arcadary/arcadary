using System.IO.Compression;

namespace Arcadary.Core;

internal sealed class AmigaFirmwareUploadException(string message, Exception? inner = null) : IOException(message, inner)
{
}

internal static class AmigaFirmware
{
    internal const string A500BootRom = "kick34005.A500";
    internal const int MaximumRomBytes = 1024 * 1024;
    private const int MaximumArchiveBytes = 32 * MaximumRomBytes;
    private const int MaximumArchiveEntries = 64;
    private const string UnsupportedRom = "Choose a recognized, unencrypted Amiga Kickstart ROM.";

    internal sealed record Rom(string FileName, string Label, int Size);
    internal sealed record Upload(Rom Rom, ReadOnlyMemory<byte> Image);

    // Full-image SHA-1 values for production ROMs in the pinned PUAE rommgr.c table.
    private static readonly Dictionary<string, Rom> Roms = new(StringComparer.Ordinal)
    {
        ["00c15406beb4b8ab1a16aa66c05860e1a7c1ad79"] = new("kick100.A1000", "A1000 Kickstart 1.0", 262_144),
        ["4192c505d130f446b2ada6bdc91dae730acafb4c"] = new("kick31034.A1000", "A1000 Kickstart 1.1 NTSC", 262_144),
        ["16df8b5fd524c5a1c7584b2457ac15aff9e3ad6d"] = new("kick32034.A1000", "A1000 Kickstart 1.1 PAL", 262_144),
        ["6a7bfb5dbd6b8f179f03da84d8d9528267b6273b"] = new("kick33166.A1000", "A1000 Kickstart 1.2", 262_144),
        ["11f9e62cf299f72184835b7b2a70a16333fc0d88"] = new("kick33180.A500", "A500 Kickstart 1.2", 262_144),
        ["891e9a547772fe0c6c19b610baf8bc4ea7fcb785"] = new(A500BootRom, "A500 Kickstart 1.3", 262_144),
        ["c5839f5cb98a7a8947065c3ed2f14f5f42e334a1"] = new("kick37175.A500", "A500+ Kickstart 2.04", 524_288),
        ["87508de834dc7eb47359cede72d2e3c8a2e5d8db"] = new("kick37299.A600", "A600 Kickstart 2.05 (37.299)", 524_288),
        ["f72d89148dac39c696e30b10859ebc859226637b"] = new("kick37300.A600", "A600 Kickstart 2.05 (37.300)", 524_288),
        ["02843c4253bbd29aba535b0aa3bd9a85034ecde4"] = new("kick37350.A600", "A600 Kickstart 2.05 (37.350)", 524_288),
        ["d82ebb59afc53540ddf2d7187ecf239b7ea91590"] = new("kick37175.A3000", "A3000 Kickstart 2.04", 524_288),
        ["70033828182fffc7ed106e5373a8b89dda76faa5"] = new("kick39106.A1200", "A1200 Kickstart 3.0", 524_288),
        ["f0b4e9e29e12218c2d5bd7020e4e785297d91fd7"] = new("kick39106.A4000", "A4000 Kickstart 3.0", 524_288),
        ["3b7f1493b27e212830f989f26ca76c02049f09ca"] = new("kick40063.A600", "A500/A600/A2000 Kickstart 3.1", 524_288),
        ["e21545723fe8374e91342617604f1b3d703094f1"] = new("kick40068.A1200", "A1200 Kickstart 3.1", 524_288),
        ["f8e210d72b4c4853e0c9b85d223ba20e3d1b36ee"] = new("kick40068.A3000", "A3000 Kickstart 3.1", 524_288),
        ["5fe04842d04a489720f0f4bb0e46948199406f49"] = new("kick40068.A4000", "A4000 Kickstart 3.1", 524_288),
        ["c3c481160866e60d085e436a24db3617ff60b5f9"] = new("kick40068-cloanto.A4000", "A4000 Kickstart 3.1 (Cloanto)", 524_288),
        ["81c631dd096bbb31d2af90299c76b774db74076c"] = new("kick40070.A4000", "A4000 Kickstart 3.1 (40.70)", 524_288),
        ["b0ec8b84d6768321e01209f11e6248f2f5281a21"] = new("kick40070.A4000T", "A4000T Kickstart 3.1", 524_288),
        ["3cbfc9e1fe396360157bd161de74fc901abee7ec"] = new("kick45057.A4000", "A4000 Kickstart 3.X", 524_288),
        ["7ba40ffa17e500ed9fed041f3424bd81d9c907be"] = new("kick34005.CDTV", "CDTV extended ROM 1.0", 262_144),
        ["3525be8887f79b5929e017b42380a79edfee542d"] = new("kick40060.CD32", "CD32 Kickstart 3.1", 524_288),
        ["5bef3d628ce59cc02a66e6e4ae0da48f60e78f7f"] = new("kick40060.CD32.ext", "CD32 extended ROM", 524_288),
        ["9fa14825c40a2475a2eba5cf325bd483c447e7c1"] = new("kick40060-combined.CD32", "CD32 Kickstart 3.1 and extended ROM", 1_048_576),
        ["6355a9ed5dc840422f9b73308a91be0d0bb506bd"] = new("kick46143-v1.A1200", "A1200 Kickstart 3.1.4", 524_288),
        ["1a34b25a25e260e38e879172850143c80b461a64"] = new("kick46143-v1.A3000", "A3000 Kickstart 3.1.4", 524_288),
        ["bad0ae388442db02eaeb6a5363ef43eb4e308ae6"] = new("kick46143-v1.A4000", "A4000 Kickstart 3.1.4", 524_288),
        ["938a60a1d2c0d411f64bb27e5af40258b8decbf3"] = new("kick46143-v1.A4000T", "A4000T Kickstart 3.1.4", 524_288),
        ["8a2405087ce182225656dd0b93069c45743f9e34"] = new("kick46143-v1.A500", "A500 Kickstart 3.1.4", 524_288),
        ["ef36c4638ee45de6bb93701761216c958cd0d57b"] = new("kick46143-v2.A1200", "A1200 Kickstart 3.1.4", 524_288),
        ["d73ae3a36f12bb49bbf6ba04a890ff7aac419015"] = new("kick46143-v2.A3000", "A3000 Kickstart 3.1.4", 524_288),
        ["aab44cd651e6b6f81a3effd8e0ba6b37ab322f32"] = new("kick46143-v2.A4000", "A4000 Kickstart 3.1.4", 524_288),
        ["cd73aefe9cbfc258e7966cd14a7b2f4647c9ba45"] = new("kick46143-v2.A4000T", "A4000T Kickstart 3.1.4", 524_288),
        ["d81cd6f131040895843d9dfa95a45bc95edd9704"] = new("kick46143-v2.A500", "A500 Kickstart 3.1.4", 524_288),
        ["5b2982876fec2166673be447643881262c84090e"] = new("kick4796.A1200", "A1200 Kickstart 3.2", 524_288),
        ["7bc0e75622d7254e11ea708e5d149007866c93ab"] = new("kick4796.A3000", "A3000 Kickstart 3.2", 524_288),
        ["37a8aa0b83782d75ce0b4a80631ff3459e91dc63"] = new("kick4796.A4000", "A4000 Kickstart 3.2", 524_288),
        ["ede1748eb2cbb1e86ac5bf7dc9b97246a4a54358"] = new("kick4796.A4000T", "A4000T Kickstart 3.2", 524_288),
        ["b88e364daf23c9c9920e548b0d3d944e65b1031d"] = new("kick4796.A500", "A500 Kickstart 3.2", 524_288),
        ["0984fc0df07dc0585db0923d580629f70fca420d"] = new("kick47102.A1200", "A1200 Kickstart 3.2.1", 524_288),
        ["eb93508f0bb0cde81d88bf22d05045565d66ef74"] = new("kick47102.A3000", "A3000 Kickstart 3.2.1", 524_288),
        ["7db3c3226acc0bfe548c788cf1bc7c4c8774d66f"] = new("kick47102.A4000", "A4000 Kickstart 3.2.1", 524_288),
        ["a75fcd349680cedeab06e496c6338394e81788d7"] = new("kick47102.A4000T", "A4000T Kickstart 3.2.1", 524_288),
        ["8f64ada68a7f128ba782e8dc9fa583344171590a"] = new("kick47102.A500", "A500 Kickstart 3.2.1", 524_288),
        ["d9622547d84741b52c5472607f9aca75565cbba3"] = new("kick47111.A1200", "A1200 Kickstart 3.2.2", 524_288),
        ["443d98369aca3ba51ab2d4789d14fa9a26379c0b"] = new("kick47111.A3000", "A3000 Kickstart 3.2.2", 524_288),
        ["a3207bd5b5a3ca629010f3159ac793040fa813ef"] = new("kick47111.A4000", "A4000 Kickstart 3.2.2", 524_288),
        ["8e3fff2675cc1b97b4f072b63fd4de7093f7c627"] = new("kick47111.A4000T", "A4000T Kickstart 3.2.2", 524_288),
        ["7d5ebe686b69d59a863cc77a36b2cd60359a9ed2"] = new("kick47111.A500", "A500 Kickstart 3.2.2", 524_288),
    };

    internal static Rom? Identify(ReadOnlySpan<byte> image) =>
        IsRomSize(image.Length) && Roms.TryGetValue(GameChecksum.Sha1(image), out var rom) && image.Length == rom.Size
            ? rom : null;

    internal static bool IsExplicitExtension(string extension) => extension is
        ".rom" or ".kick" or ".kickstart" or ".a1000" or ".a500" or ".a500+" or ".a600" or ".a1200" or
        ".a2000" or ".a3000" or ".a4000" or ".a4000t" or ".cdtv" or ".cd32" or ".ext" or ".gz";

    internal static bool IsRomSize(long length) => length is 262_144 or 524_288 or MaximumRomBytes;

    internal static List<Upload> ReadUpload(ReadOnlyMemory<byte> image, string extension)
    {
        if (extension == ".zip")
            return ReadZip(image);
        if (extension == ".gz")
            return [ReadGzip(image)];
        if (Identify(image.Span) is { } rom)
            return [new(rom, image)];
        if (IsExplicitExtension(extension))
            throw new AmigaFirmwareUploadException(UnsupportedRom);
        return [];
    }

    private static Upload ReadGzip(ReadOnlyMemory<byte> image)
    {
        try
        {
            using var compressed = new MemoryStream(image.ToArray(), writable: false);
            using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
            byte[] data = new byte[MaximumRomBytes + 1];
            int length = gzip.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
            var contents = data.AsMemory(0, length);
            return new(Identify(contents.Span) ?? throw new AmigaFirmwareUploadException(UnsupportedRom), contents);
        }
        catch (InvalidDataException error)
        {
            throw new AmigaFirmwareUploadException("The GZip firmware file is damaged.", error);
        }
    }

    private static List<Upload> ReadZip(ReadOnlyMemory<byte> image)
    {
        if (image.Length > MaximumArchiveBytes)
            return []; // The game importer has its own limit for larger ZIP files.
        using var compressed = new MemoryStream(image.ToArray(), writable: false);
        using var archive = new ZipArchive(compressed, ZipArchiveMode.Read);
        Dictionary<string, Upload> uploads = new(StringComparer.Ordinal);
        bool hasUnrecognizedRom = false, hasOtherFiles = false;
        int scanned = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string path = entry.FullName.Replace('\\', '/');
            string name = Path.GetFileName(path);
            if (name.Length == 0 || name == ".DS_Store" || path.StartsWith("__MACOSX/", StringComparison.Ordinal))
                continue;
            string extension = Path.GetExtension(name).ToLowerInvariant();
            if (extension is ".txt" or ".nfo" or ".md" || name.Equals("README", StringComparison.OrdinalIgnoreCase))
                continue;

            bool explicitRom = extension != ".gz" && IsExplicitExtension(extension);
            if (!explicitRom && extension != ".bin")
            {
                hasOtherFiles = true;
                continue;
            }
            if (!IsRomSize(entry.Length))
            {
                hasUnrecognizedRom |= explicitRom;
                hasOtherFiles |= !explicitRom;
                continue;
            }
            if (++scanned > MaximumArchiveEntries)
                throw new AmigaFirmwareUploadException("Choose a ZIP containing at most 64 ROM files.");
            if ((entry.ExternalAttributes >> 16 & 0xf000) is not (0 or 0x8000))
                throw new AmigaFirmwareUploadException("Choose a ZIP containing regular ROM files.");
            byte[] data = new byte[entry.Length];
            using var input = entry.Open();
            if (input.ReadAtLeast(data, data.Length, throwOnEndOfStream: false) != data.Length ||
                input.ReadByte() != -1 || NesCore.ZipCrc32(data) != entry.Crc32)
                throw new AmigaFirmwareUploadException("A ROM inside the ZIP is damaged.");
            if (Identify(data) is { } rom)
                uploads.TryAdd(rom.FileName, new(rom, data));
            else
            {
                hasUnrecognizedRom |= explicitRom;
                hasOtherFiles |= !explicitRom;
            }
        }
        if (hasUnrecognizedRom)
            throw new AmigaFirmwareUploadException(UnsupportedRom);
        if (uploads.Count != 0 && hasOtherFiles)
            throw new AmigaFirmwareUploadException("Upload Kickstart ROMs and game files in separate ZIPs.");
        return [.. uploads.Values];
    }
}

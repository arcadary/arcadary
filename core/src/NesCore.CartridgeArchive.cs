using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Arcadary.Core;

public sealed partial class NesCore
{
    // Include room for ZIP metadata and Deflate overhead on an incompressible 64 MiB image.
    private const int MaxCartridgeArchiveBytes = CartridgeIdentification.MaxN64CartridgeBytes + 1024 * 1024;
    private static readonly uint[] ZipCrcTable = CreateZipCrcTable();

    private readonly record struct CartridgeUpload(ReadOnlyMemory<byte> Image, string? FileName,
        string Extension, ReadOnlyMemory<byte> Archive = default, ReadOnlyMemory<byte> Compressed = default, bool Optimize = false)
    {
        private bool KeepsArchive => !Archive.IsEmpty &&
            (!Optimize || CartridgeCompression.BlocksBytes(Archive.Length) < CartridgeCompression.BlocksBytes(Image.Length));

        internal string StoredExtension(string extension, GameSystem system) =>
            (system == GameSystem.GameBoyColor ? ".gbc" : extension) +
            (!Compressed.IsEmpty ? CartridgeCompression.Extension : KeepsArchive ? GameSystems.CartridgeArchiveExtension : "");

        internal ReadOnlySpan<byte> StoredBytes => !Compressed.IsEmpty ? Compressed.Span
            : KeepsArchive ? Archive.Span : Image.Span;

        internal CartridgeUpload WithCompression(bool enabled)
        {
            if (enabled == Optimize)
                return this;
            var upload = this with { Optimize = enabled, Compressed = default };
            return enabled
                ? upload with { Compressed = CartridgeCompression.Compress(Image.Span, upload.StoredBytes.Length) }
                : upload;
        }
    }

    private CartridgeUpload ChooseCartridgeStorage(CartridgeUpload upload) =>
        upload.WithCompression(CompressGameFiles && CanCompressGameFiles);

    private NesIdentity? ResolveCartridgeIdentity(CartridgeUpload upload, string extension, NesIdentity identity,
        out string resolvedExtension)
    {
        resolvedExtension = extension;
        if (extension != ".bin")
            return identity;
        if (RawAtariStorageExtension(identity.FileSha1) is not { } identified)
            return null;

        resolvedExtension = identified;
        CartridgeIdentification.ValidateIdentifiedRawSize(upload.Image.Length, identified);
        return identified == ".a26" ? CartridgeIdentification.Identify(upload.Image.Span, identified) : identity;
    }

    private (CartridgeUpload Upload, string Extension, string Path, bool KeepsInstalledFormat)
        PrepareCartridgeStorage(CartridgeUpload upload, NesIdentity identity, string extension)
    {
        // Both callers hold the library and settings locks. Recheck the compression preference here.
        upload = ChooseCartridgeStorage(upload);
        string requested = upload.StoredExtension(extension, identity.System);
        string stored = StoredCartridgeExtension(identity.FileSha1) ?? requested;
        string path = GamePath(identity.FileSha1, stored);
        LibraryPath.RejectLink(path);
        return (upload, stored, path, stored != requested);
    }

    private static CartridgeUpload ReadCartridgeUpload(ReadOnlyMemory<byte> content, string? fileName)
    {
        string extension = Path.GetExtension(fileName)?.ToLowerInvariant() ?? string.Empty;
        ReadOnlyMemory<byte> image = content;
        ReadOnlyMemory<byte> archive = default;
        if (extension == GameSystems.CartridgeArchiveExtension)
        {
            using var stream = MemoryMarshal.TryGetArray(content, out var buffer)
                ? new MemoryStream(buffer.Array!, buffer.Offset, buffer.Count, writable: false)
                : new MemoryStream(content.ToArray(), writable: false);
            var (decoded, name, innerExtension) = ReadCartridgeArchive(stream);
            (image, fileName, extension, archive) = (decoded, name, innerExtension, content);
        }
        if (extension == ".bin" && CartridgeIdentification.HasMegaDriveHeader(image.Span))
            extension = ".md";
        return new CartridgeUpload(image, fileName, extension, archive);
    }

    private static (byte[] Image, string Name, string Extension) ReadCartridgeArchive(Stream source)
    {
        if (source.Length > MaxCartridgeArchiveBytes)
            throw new InvalidDataException("The ZIP file exceeds the cartridge upload limit.");

        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        ZipArchiveEntry? cartridge = null;
        string name = string.Empty;
        string extension = string.Empty;
        foreach (var entry in archive.Entries)
        {
            string entryName = entry.FullName.Replace('\\', '/');
            string leaf = Path.GetFileName(entryName);
            if (leaf.Length == 0 || leaf == ".DS_Store" || entryName.StartsWith("__MACOSX/", StringComparison.Ordinal))
                continue;
            string format = Path.GetExtension(leaf).ToLowerInvariant();
            if (cartridge is not null || !GameSystems.CartridgeFileExtensions.Contains(format) || leaf.Any(char.IsControl) ||
                (entry.ExternalAttributes >> 16 & 0xf000) is not (0 or 0x8000))
                throw new InvalidDataException("Use a ZIP with one supported game or a known arcade set.");
            cartridge = entry;
            name = leaf;
            extension = format;
        }
        if (cartridge is null)
            throw new InvalidDataException("Use a ZIP with one supported game or a known arcade set.");
        if (cartridge.Length <= 0 || cartridge.Length > CartridgeIdentification.MaxBytesFor(extension))
            throw new InvalidDataException("The cartridge inside the ZIP exceeds its system's size limit or is empty.");

        byte[] image = new byte[cartridge.Length];
        using var input = cartridge.Open();
        if (input.ReadAtLeast(image, image.Length, throwOnEndOfStream: false) != image.Length ||
            input.ReadByte() != -1 || ZipCrc32(image) != cartridge.Crc32)
            throw new InvalidDataException("The cartridge inside the ZIP is damaged.");
        return (image, name, extension);
    }

    // .NET 10 exposes the stored CRC but does not check it when reading a ZIP entry.
    internal static uint ZipCrc32(byte[] image)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in image)
            crc = ZipCrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] CreateZipCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            table[i] = crc;
        }
        return table;
    }
}

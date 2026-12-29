using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Arcadary.Core;

public sealed partial class NesCore
{
    private const int MaxOpticalDiscBytes = 1024 * 1024 * 1024;
    private const int ChdHeaderBytes = 124;
    private const uint CdFrameBytes = 2448;
    private const string OpticalDiscExtension = ".chd";

    internal async Task<GameImportResult> ImportOpticalDiscForBrowserAsync(Stream source, string fileName,
        long length, CancellationToken cancellationToken)
    {
        var (identity, title, alreadyStored) =
            await ImportOpticalDiscAsync(source, fileName, length, cancellationToken).ConfigureAwait(false);
        string system = identity.System.Label();
        return alreadyStored ? new GameImportResult(title, GameImportStatus.AlreadyInLibrary, system)
            : new GameImportResult(title, GameImportStatus.Added, system, identity.FileSha1);
    }

    private async Task<(NesIdentity Identity, string Title, bool AlreadyStored)> ImportOpticalDiscAsync(
        Stream source, string fileName, long? expectedLength, CancellationToken cancellationToken)
    {
        var header = new byte[ChdHeaderBytes];
        int headerLength = await source.ReadAtLeastAsync(header, header.Length, false, cancellationToken)
            .AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
        if (headerLength < header.Length)
        {
            if (expectedLength >= header.Length)
                throw new EndOfStreamException();
            throw InvalidOpticalDisc();
        }
        ValidateChdHeader(header, expectedLength ?? MaxOpticalDiscBytes);

        lock (_libraryLock)
        {
            CheckLibraryDirectory();
            Directory.CreateDirectory(LibraryDirectory);
        }

        string temporary = Path.Combine(LibraryDirectory, $".disc-{Guid.NewGuid():N}.tmp");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            long length = header.Length;
            GameSystem system;
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                bufferSize: 64 * 1024, useAsync: true))
            {
                hash.AppendData(header);
                await file.WriteAsync(header, cancellationToken).ConfigureAwait(false);
                var buffer = new byte[64 * 1024];
                int count;
                while ((count = await source.ReadAsync(buffer.AsMemory(), cancellationToken).AsTask()
                    .WaitAsync(cancellationToken).ConfigureAwait(false)) != 0)
                {
                    length += count;
                    if (length > MaxOpticalDiscBytes)
                        throw new InvalidDataException("Disc files may be up to 1 GiB.");
                    hash.AppendData(buffer.AsSpan(0, count));
                    await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                }
                if (expectedLength.HasValue && length != expectedLength)
                    throw new EndOfStreamException();
                ValidateChdHeader(header, length);
                file.Flush(flushToDisk: true);
                system = ReadChdSystem(file, header);
            }

            string sha1 = Convert.ToHexStringLower(hash.GetHashAndReset());
            var identity = new NesIdentity(sha1, sha1) { System = system };
            lock (_libraryLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CheckLibraryDirectory();
                string path = GamePath(identity.FileSha1, system == GameSystem.Dreamcast ? GameSystems.DreamcastDiscExtension : OpticalDiscExtension);
                LibraryPath.RejectLink(path);
                bool alreadyStored = File.Exists(path);
                if (!alreadyStored)
                {
                    File.Move(temporary, path);
                    CacheCatalogIdentity(identity.FileSha1, OpticalDiscStamp(path, identity.FileSha1), overwrite: true);
                }
                StoreGameTitle(path, fileName);
                return (identity, ReadTitle(path) ?? Path.GetFileNameWithoutExtension(fileName), alreadyStored);
            }
        }
        finally { File.Delete(temporary); }
    }

    private NesIdentity ReadOpticalDisc(FileStream file, string path, string expectedSha1, GameSystem system)
    {
        Span<byte> header = stackalloc byte[ChdHeaderBytes];
        if (file.ReadAtLeast(header, header.Length, false) < header.Length)
            throw InvalidOpticalDisc();
        ValidateChdHeader(header, file.Length);
        if (system == GameSystem.Dreamcast && ReadChdSystem(file, header) != system)
            throw InvalidOpticalDisc();
        var identity = new NesIdentity(expectedSha1, expectedSha1) { System = system };
        string stamp = OpticalDiscStamp(path, expectedSha1);
        string sidecar = CatalogSha1Path(expectedSha1);
        LibraryPath.RejectLink(sidecar);
        try
        {
            if (File.ReadAllText(sidecar) == stamp)
                return identity;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        file.Position = 0;
        string sha1 = Convert.ToHexStringLower(SHA1.HashData(file));
        if (sha1 != expectedSha1 || stamp != OpticalDiscStamp(path, expectedSha1))
            throw new InvalidDataException("The stored disc does not match its library checksum.");
        CacheCatalogIdentity(sha1, stamp, overwrite: true);
        return identity;
    }

    private static string OpticalDiscStamp(string path, string sha1)
    {
        var file = new FileInfo(path);
        return FormattableString.Invariant($"{sha1} {file.Length} {file.LastWriteTimeUtc.Ticks}");
    }

    private static GameSystem ReadChdSystem(Stream file, ReadOnlySpan<byte> header)
    {
        ulong offset = BinaryPrimitives.ReadUInt64BigEndian(header[48..]);
        bool gdRom = false;
        Span<byte> metadata = stackalloc byte[16];
        // The metadata list is linked by absolute offsets. Bound traversal even on malformed discs.
        for (int count = 0; offset != 0; count++)
        {
            if (count >= 4096 || offset < ChdHeaderBytes || offset > (ulong)file.Length - 16)
                throw InvalidOpticalDisc();
            file.Position = (long)offset;
            file.ReadExactly(metadata);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(metadata[4..]) & 0x00ffffff;
            if (length > (ulong)file.Length - offset - 16)
                throw InvalidOpticalDisc();
            gdRom |= metadata[..4].SequenceEqual("CHGD"u8) || metadata[..4].SequenceEqual("CHGT"u8);
            offset = BinaryPrimitives.ReadUInt64BigEndian(metadata[8..]);
        }

        ulong logicalBytes = BinaryPrimitives.ReadUInt64BigEndian(header[32..]);
        if (!gdRom && logicalBytes > MaxOpticalDiscBytes)
            throw InvalidOpticalDisc();
        return gdRom ? GameSystem.Dreamcast : GameSystem.PlayStation;
    }

    private static void ValidateChdHeader(ReadOnlySpan<byte> header, long length)
    {
        // CHD v5 uses big-endian fields and a 2,448-byte CD frame, including subchannel data.
        if (length is <= ChdHeaderBytes or > MaxOpticalDiscBytes || !header[..8].SequenceEqual("MComprHD"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != ChdHeaderBytes ||
            BinaryPrimitives.ReadUInt32BigEndian(header[12..]) != 5 ||
            BinaryPrimitives.ReadUInt32BigEndian(header[60..]) != CdFrameBytes || header[104..].ContainsAnyExcept((byte)0))
            throw InvalidOpticalDisc();

        ulong logicalBytes = BinaryPrimitives.ReadUInt64BigEndian(header[32..]);
        ulong mapOffset = BinaryPrimitives.ReadUInt64BigEndian(header[40..]);
        ulong metadataOffset = BinaryPrimitives.ReadUInt64BigEndian(header[48..]);
        uint hunkBytes = BinaryPrimitives.ReadUInt32BigEndian(header[56..]);
        if (logicalBytes == 0 || logicalBytes > 2UL * MaxOpticalDiscBytes || logicalBytes % CdFrameBytes != 0 ||
            mapOffset < ChdHeaderBytes || mapOffset >= (ulong)length ||
            metadataOffset < ChdHeaderBytes || metadataOffset > (ulong)length - 16 ||
            hunkBytes == 0 || hunkBytes % CdFrameBytes != 0)
            throw InvalidOpticalDisc();
    }

    private static InvalidDataException InvalidOpticalDisc() =>
        new("Use a self-contained PlayStation or Dreamcast disc in CHD v5 format.");
}

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Arcadary.Core;

public sealed partial class NesCore
{
    private const int MaxPlayStationDiscBytes = 1024 * 1024 * 1024;
    private const int ChdHeaderBytes = 124;
    private const uint CdFrameBytes = 2448;
    private const string PlayStationDiscExtension = ".chd";

    internal async Task<GameImportResult> ImportPlayStationForBrowserAsync(Stream source, string fileName,
        long length, CancellationToken cancellationToken)
    {
        var (identity, title, alreadyStored) =
            await ImportPlayStationDiscAsync(source, fileName, length, cancellationToken).ConfigureAwait(false);
        string system = GameSystem.PlayStation.Label();
        return alreadyStored ? new GameImportResult(title, GameImportStatus.AlreadyInLibrary, system)
            : new GameImportResult(title, GameImportStatus.Added, system, identity.FileSha1);
    }

    private async Task<(NesIdentity Identity, string Title, bool AlreadyStored)> ImportPlayStationDiscAsync(
        Stream source, string fileName, long? expectedLength, CancellationToken cancellationToken)
    {
        var header = new byte[ChdHeaderBytes];
        int headerLength = await source.ReadAtLeastAsync(header, header.Length, false, cancellationToken)
            .AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
        if (headerLength < header.Length)
        {
            if (expectedLength >= header.Length)
                throw new EndOfStreamException();
            throw InvalidPlayStationDisc();
        }
        ValidatePlayStationHeader(header, expectedLength ?? MaxPlayStationDiscBytes);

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
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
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
                    if (length > MaxPlayStationDiscBytes)
                        throw new InvalidDataException("PlayStation disc files may be up to 1 GiB.");
                    hash.AppendData(buffer.AsSpan(0, count));
                    await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                }
                if (expectedLength.HasValue && length != expectedLength)
                    throw new EndOfStreamException();
                ValidatePlayStationHeader(header, length);
                file.Flush(flushToDisk: true);
            }

            var identity = PlayStationIdentity(Convert.ToHexStringLower(hash.GetHashAndReset()));
            lock (_libraryLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CheckLibraryDirectory();
                string path = GamePath(identity.FileSha1, PlayStationDiscExtension);
                LibraryPath.RejectLink(path);
                bool alreadyStored = File.Exists(path);
                if (!alreadyStored)
                {
                    File.Move(temporary, path);
                    CacheCatalogIdentity(identity.FileSha1, PlayStationDiscStamp(path, identity.FileSha1), overwrite: true);
                }
                StoreGameTitle(path, fileName);
                return (identity, ReadTitle(path) ?? Path.GetFileNameWithoutExtension(fileName), alreadyStored);
            }
        }
        finally { File.Delete(temporary); }
    }

    private NesIdentity ReadPlayStationDisc(FileStream file, string path, string expectedSha1)
    {
        Span<byte> header = stackalloc byte[ChdHeaderBytes];
        if (file.ReadAtLeast(header, header.Length, false) < header.Length)
            throw InvalidPlayStationDisc();
        ValidatePlayStationHeader(header, file.Length);
        string stamp = PlayStationDiscStamp(path, expectedSha1);
        string sidecar = CatalogSha1Path(expectedSha1);
        LibraryPath.RejectLink(sidecar);
        try
        {
            if (File.ReadAllText(sidecar) == stamp)
                return PlayStationIdentity(expectedSha1);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        file.Position = 0;
        string sha1 = Convert.ToHexStringLower(SHA1.HashData(file));
        if (sha1 != expectedSha1 || stamp != PlayStationDiscStamp(path, expectedSha1))
            throw new InvalidDataException("The stored disc does not match its library checksum.");
        CacheCatalogIdentity(sha1, stamp, overwrite: true);
        return PlayStationIdentity(sha1);
    }

    private static string PlayStationDiscStamp(string path, string sha1)
    {
        var file = new FileInfo(path);
        return FormattableString.Invariant($"{sha1} {file.Length} {file.LastWriteTimeUtc.Ticks}");
    }

    private static NesIdentity PlayStationIdentity(string sha1) =>
        new(sha1, sha1) { System = GameSystem.PlayStation };

    private static void ValidatePlayStationHeader(ReadOnlySpan<byte> header, long length)
    {
        // CHD v5 uses big-endian fields and a 2,448-byte CD frame, including subchannel data.
        if (length is <= ChdHeaderBytes or > MaxPlayStationDiscBytes || !header[..8].SequenceEqual("MComprHD"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != ChdHeaderBytes ||
            BinaryPrimitives.ReadUInt32BigEndian(header[12..]) != 5 ||
            BinaryPrimitives.ReadUInt32BigEndian(header[60..]) != CdFrameBytes || header[104..].ContainsAnyExcept((byte)0))
            throw InvalidPlayStationDisc();

        ulong logicalBytes = BinaryPrimitives.ReadUInt64BigEndian(header[32..]);
        ulong mapOffset = BinaryPrimitives.ReadUInt64BigEndian(header[40..]);
        ulong metadataOffset = BinaryPrimitives.ReadUInt64BigEndian(header[48..]);
        uint hunkBytes = BinaryPrimitives.ReadUInt32BigEndian(header[56..]);
        if (logicalBytes == 0 || logicalBytes > MaxPlayStationDiscBytes || logicalBytes % CdFrameBytes != 0 ||
            mapOffset < ChdHeaderBytes || mapOffset >= (ulong)length ||
            metadataOffset < ChdHeaderBytes || metadataOffset > (ulong)length - 16 ||
            hunkBytes == 0 || hunkBytes % CdFrameBytes != 0)
            throw InvalidPlayStationDisc();
    }

    private static InvalidDataException InvalidPlayStationDisc() =>
        new("Use a self-contained PlayStation CD in CHD v5 format.");
}

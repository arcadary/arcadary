using System.Text;

namespace Arcadary.Core;

public sealed record GameCompressionStatus(bool Enabled, bool Complete, int Checked, int Total, long SavedBytes, int Failed);
public sealed record GameCompressionResult(long SavedBytes, int Compressed, int Skipped, int Failed);

public sealed partial class NesCore
{
    private sealed record CompressionCheckpoint(Guid Id = default, string? LastFile = null,
        int Checked = 0, int Total = 0, long SavedBytes = 0, int Failed = 0, bool Complete = false);

    private readonly SemaphoreSlim _compressionGate = new(1, 1);

    public bool CanCompressGameFiles => CartridgeCompression.IsAvailable;

    public bool CompressGameFiles
    {
        get => ReadSettings().CompressGameFiles;
        set
        {
            if (value && !CanCompressGameFiles)
                throw new InvalidOperationException("Zstandard is unavailable on this device.");
            lock (_settingsLock)
            {
                var settings = ReadSettings();
                if (settings.CompressGameFiles == value)
                    return;
                WriteSettings(settings with
                {
                    CompressGameFiles = value,
                    Compression = value ? new CompressionCheckpoint(Guid.NewGuid()) : null,
                });
            }
        }
    }

    public GameCompressionStatus GetGameCompressionStatus()
    {
        var settings = ReadSettings();
        var progress = settings.Compression ?? new CompressionCheckpoint();
        return new GameCompressionStatus(settings.CompressGameFiles, progress.Complete, progress.Checked,
            progress.Total, progress.SavedBytes, progress.Failed);
    }

    /// <summary>Continue the opted-in library pass while the launcher permits background work.</summary>
    public bool ContinueGameCompression(CancellationToken cancellationToken)
    {
        if (!CanCompressGameFiles || !_compressionGate.Wait(0))
            return false;

        try
        {
            var settings = ReadSettings();
            var progress = settings.Compression ?? new CompressionCheckpoint();
            if (!settings.CompressGameFiles || progress.Complete)
                return true;

            NesLibraryGame[] files;
            lock (_libraryLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                files = ReadLibrary()
                    .Where(file => IsUncompressedCartridge(file) &&
                        string.CompareOrdinal(file.FileSha1, progress.LastFile) > 0)
                    .OrderBy(file => file.FileSha1, StringComparer.Ordinal)
                    .ToArray();
            }

            progress = progress with { Total = progress.Checked + files.Length };
            if (!SaveCompressionCheckpoint(progress, cancellationToken))
                return false;

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int failed = 0;
                long? recovered;
                try
                {
                    recovered = CompressInstalledCartridge(file, progress.Id, cancellationToken);
                    if (recovered is null)
                        return false;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    failed = 1;
                    recovered = 0;
                }

                progress = progress with
                {
                    LastFile = file.FileSha1,
                    Checked = progress.Checked + 1,
                    SavedBytes = progress.SavedBytes + recovered.Value,
                    Failed = progress.Failed + failed,
                };
                // Record a completed cartridge even if the launcher just became busy.
                if (!SaveCompressionCheckpoint(progress))
                    return false;
            }
            return SaveCompressionCheckpoint(progress with { Complete = true }, cancellationToken);
        }
        finally { _compressionGate.Release(); }
    }

    /// <summary>Compress installed cartridges without changing the automatic compression preference.</summary>
    public GameCompressionResult CompressExistingGames()
    {
        if (!CanCompressGameFiles)
            throw new InvalidOperationException("Zstandard is unavailable on this device.");
        _compressionGate.Wait();
        try
        {
            NesLibraryGame[] files;
            lock (_libraryLock)
                files = ReadLibrary().Where(IsUncompressedCartridge).ToArray();

            long saved = 0;
            int compressed = 0, skipped = 0, failed = 0;
            foreach (var file in files)
            {
                try
                {
                    long? recovered = CompressInstalledCartridge(file, null, CancellationToken.None);
                    if (recovered is null)
                        skipped++;
                    else if (recovered > 0)
                    {
                        compressed++;
                        saved += recovered.Value;
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    failed++;
                }
            }
            return new GameCompressionResult(saved, compressed, skipped, failed);
        }
        finally { _compressionGate.Release(); }
    }

    private static bool IsUncompressedCartridge(NesLibraryGame file) =>
        file.System is not (GameSystem.PlayStation or GameSystem.Arcade or GameSystem.Dreamcast) &&
        Path.GetExtension(file.Extension) != CartridgeCompression.Extension;

    private static bool IsCurrentCompressionPass(Settings settings, Guid id) =>
        settings.CompressGameFiles && (settings.Compression?.Id ?? Guid.Empty) == id;

    private bool SaveCompressionCheckpoint(CompressionCheckpoint progress, CancellationToken cancellationToken = default)
    {
        lock (_settingsLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var settings = ReadSettings();
            if (!IsCurrentCompressionPass(settings, progress.Id))
                return false;
            WriteSettings(settings with { Compression = progress });
            return true;
        }
    }

    private long? CompressInstalledCartridge(NesLibraryGame file, Guid? passId, CancellationToken cancellationToken)
    {
        string source = GamePath(file.FileSha1, file.Extension);
        FileInfo original;
        byte[] image;
        lock (_libraryLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_playing is not null)
                return null;

            CheckLibraryDirectory();
            LibraryPath.RejectLink(source);
            original = new FileInfo(source);
            if (GamePath(file.FileSha1) != source || !original.Exists ||
                CartridgeCompression.BlocksBytes(original.Length) <= 4096)
                return 0;
            image = ReadInstalledGame(source, file.FileSha1).Image!;
        }

        // Encoding can take time for large cartridges. Let other library operations run while it works.
        cancellationToken.ThrowIfCancellationRequested();
        var encoded = CartridgeCompression.Compress(image, original.Length);
        cancellationToken.ThrowIfCancellationRequested();
        if (encoded.IsEmpty)
            return 0;

        lock (_libraryLock)
        lock (_settingsLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_playing is not null || (passId is { } id && !IsCurrentCompressionPass(ReadSettings(), id)))
                return null;
            if (GamePath(file.FileSha1) != source)
                return 0;
            CheckLibraryDirectory();
            LibraryPath.RejectLink(source);
            var current = new FileInfo(source);
            if (!current.Exists || current.Length != original.Length || current.LastWriteTimeUtc != original.LastWriteTimeUtc)
                return null;

            string extension = GameSystems.WithoutArchiveExtension(file.Extension) + CartridgeCompression.Extension;
            string target = GamePath(file.FileSha1, extension);
            LibraryPath.RejectLink(target);
            LibraryPath.RejectLink(source + ".title");
            LibraryPath.RejectLink(target + ".title");
            string? title = ReadTitle(source);
            try
            {
                AtomicFile.Write(target, encoded.Span);
                if (!ReadInstalledGame(target, file.FileSha1).Image!.AsSpan().SequenceEqual(image))
                    throw new InvalidDataException("The compressed cartridge did not reproduce the original bytes.");
                File.SetLastWriteTimeUtc(target, original.LastWriteTimeUtc);
                if (title is null)
                    File.Delete(target + ".title");
                else
                    AtomicFile.Write(target + ".title", Encoding.UTF8.GetBytes(title));
                cancellationToken.ThrowIfCancellationRequested();
                File.Delete(source);
            }
            catch
            {
                // A failed or paused conversion leaves the original as the library entry.
                DeleteCartridgeCopy(target);
                DeleteCartridgeCopy(target + ".title");
                throw;
            }
            DeleteCartridgeCopy(source + ".title");
            return CartridgeCompression.BlocksBytes(original.Length) - CartridgeCompression.BlocksBytes(encoded.Length);
        }
    }

    private static void DeleteCartridgeCopy(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

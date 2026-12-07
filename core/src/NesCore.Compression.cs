using System.Text;

namespace Arcadary.Core;

public sealed record GameCompressionResult(long SavedBytes, int Compressed, int Skipped, int Failed);

public sealed partial class NesCore
{
    private int _compressingLibrary;

    public bool CanCompressGameFiles => CartridgeCompression.IsAvailable;

    public bool CompressGameFiles
    {
        get => ReadSettings().CompressGameFiles;
        set
        {
            if (value && !CanCompressGameFiles)
                throw new InvalidOperationException("Zstandard is unavailable on this device.");
            lock (_settingsLock)
                WriteSettings(ReadSettings() with { CompressGameFiles = value });
        }
    }

    /// <summary>Compress installed cartridges and return the estimated space recovered in 4 KiB blocks.</summary>
    public GameCompressionResult CompressExistingGames()
    {
        if (!CanCompressGameFiles)
            throw new InvalidOperationException("Zstandard is unavailable on this device.");
        if (Interlocked.Exchange(ref _compressingLibrary, 1) != 0)
            throw new InvalidOperationException("Games are already being compressed.");

        try
        {
            NesLibraryGame[] files;
            lock (_libraryLock)
                files = ReadLibrary();
            long saved = 0;
            int compressed = 0, skipped = 0, failed = 0;
            foreach (var file in files)
            {
                if (file.Extension == PlayStationDiscExtension || Path.GetExtension(file.Extension) == CartridgeCompression.Extension)
                    continue;

                try
                {
                    long? recovered = CompressInstalledCartridge(file);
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
        finally { Volatile.Write(ref _compressingLibrary, 0); }
    }

    private long? CompressInstalledCartridge(NesLibraryGame file)
    {
        string source = GamePath(file.FileSha1, file.Extension);
        FileInfo original;
        byte[] image;
        lock (_libraryLock)
        {
            if (_playing?.File == file.FileSha1 || GamePath(file.FileSha1) != source || !File.Exists(source))
                return null;

            CheckLibraryDirectory();
            RejectLink(source);
            original = new FileInfo(source);
            if (CartridgeCompression.BlocksBytes(original.Length) <= 4096)
                return 0;
            image = ReadInstalledGame(source, file.FileSha1).Image!;
        }

        // Encoding can take time for large cartridges. Let other library operations run while it works.
        var encoded = CartridgeCompression.Compress(image, original.Length);
        if (encoded.IsEmpty)
            return 0;

        lock (_libraryLock)
        {
            if (_playing?.File == file.FileSha1 || GamePath(file.FileSha1) != source)
                return null;
            CheckLibraryDirectory();
            RejectLink(source);
            var current = new FileInfo(source);
            if (!current.Exists || current.Length != original.Length || current.LastWriteTimeUtc != original.LastWriteTimeUtc)
                return null;

            string extension = GameSystems.WithoutArchiveExtension(file.Extension) + CartridgeCompression.Extension;
            string target = GamePath(file.FileSha1, extension);
            RejectLink(target);
            RejectLink(source + ".title");
            RejectLink(target + ".title");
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
                File.Delete(source);
            }
            catch
            {
                // A failed conversion leaves the original as the library entry.
                DeleteCartridgeCopy(target);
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

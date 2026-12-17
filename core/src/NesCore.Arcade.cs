using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Arcadary.Core;

public sealed partial class NesCore
{
    internal const int MaxArcadeZipBytes = 128 * 1024 * 1024;
    private const int MaxArcadeExpandedBytes = 512 * 1024 * 1024;

    internal async Task<GameImportResult> ImportArcadeForBrowserAsync(MemoryStream content, string fileName,
        CancellationToken cancellationToken)
    {
        ValidateArcadeZip(content, cancellationToken);
        var image = content.GetBuffer().AsMemory(0, (int)content.Length);
        string sha1 = Convert.ToHexStringLower(SHA1.HashData(image.Span));
        var identity = new NesIdentity(sha1, sha1) { System = GameSystem.Arcade };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        try { await LookupCatalogAsync(() => identity, deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidDataException or System.Text.Json.JsonException) { }

        cancellationToken.ThrowIfCancellationRequested();
        lock (_libraryLock)
        {
            CheckLibraryDirectory();
            if (StoredCartridgeExtension(sha1) is { } stored && stored != GameSystems.ArcadeZipExtension)
                throw new InvalidDataException("This file is already installed in another format.");
            string path = GamePath(sha1, GameSystems.ArcadeZipExtension);
            RejectLink(path);
            RejectLink(path + ".title");
            bool installed = File.Exists(path);
            var catalog = CachedArcadeRelease(identity);
            string? saved = ValidMameShortname(ReadTitle(path));
            // A new filename corrects a saved name, unless the catalog supplied it before lookup was turned off.
            string? confirmed = saved is not null && saved == ExactArcadeRelease(_catalog.GetCached, identity)?.MatchedRelease?.MameShortname
                ? saved : null;
            string? shortname = ValidMameShortname(catalog?.MatchedRelease?.MameShortname) ?? confirmed ??
                ValidMameShortname(Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant()) ?? saved;
            if (!installed && catalog is not null &&
                FindInstalledEquivalent(ReadLibrary(), GameSystem.Arcade, catalog) is { } equivalent)
                return new GameImportResult(equivalent.Title, GameImportStatus.AlreadyInLibrary, GameSystem.Arcade.Label());

            StoreCartridge(image.Span, identity, GameSystems.ArcadeZipExtension, shortname is null ? fileName : shortname + ".zip");
            if (shortname is not null)
                SaveArcadeShortname(path, shortname);
            return new GameImportResult(shortname ?? ReadTitle(path) ?? sha1, installed ? GameImportStatus.AlreadyInLibrary : GameImportStatus.Added,
                GameSystem.Arcade.Label(), installed ? null : sha1);
        }
    }

    internal static bool LooksLikeArcadeSet(Stream content)
    {
        content.Position = 0;
        using var archive = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
        int chips = 0;
        bool hasChip = false;
        foreach (var entry in archive.Entries)
        {
            if (entry.Name.Length == 0 || entry.Length == 0)
                continue;
            string ext = Path.GetExtension(entry.Name).ToLowerInvariant();
            if (ext is ".txt" or ".nfo" or ".md")
                continue;
            if (ext is not (".bin" or ".rom") && (GameSystems.GameFileExtensions.Contains(ext) ||
                AmigaFirmware.IsExplicitExtension(ext) || ext is ".cue" or ".iso" or ".gz"))
                return false;
            // Arcade chips often have board positions as suffixes (45f, b1), or no suffix.
            if (ext is ".bin" or ".rom" or ".key" or ".prom" ||
                ext.Length is >= 2 and <= 6 && ext.Any(char.IsAsciiDigit) && ext.Skip(1).All(char.IsAsciiLetterOrDigit))
            {
                chips++;
                hasChip |= ext is not (".rom" or ".bin") || !AmigaFirmware.IsRomSize(entry.Length);
            }
        }
        return chips >= 2 && hasChip;
    }

    private static void ValidateArcadeZip(Stream content, CancellationToken cancellationToken)
    {
        if (content.Length is <= 0 or > MaxArcadeZipBytes)
            throw new InvalidDataException("The Arcade ZIP exceeds the upload limit or is empty.");

        content.Position = 0;
        using var archive = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count is 0 or > 4096)
            throw new InvalidDataException("Choose a single MAME game ZIP.");

        long expanded = 0;
        byte[] buffer = new byte[64 * 1024];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = entry.FullName;
            if (name.AsSpan().ContainsAny('\\', ':') || name.Any(char.IsControl) ||
                name.TrimEnd('/').Split('/').Any(part => part is "" or "." or "..") || !names.Add(name) ||
                (entry.ExternalAttributes >> 16 & 0xf000) is not (0 or 0x4000 or 0x8000))
                throw new InvalidDataException("The Arcade ZIP contains an invalid entry.");
            if (name.EndsWith('/') && entry.Length == 0)
                continue;
            if (entry.Length > MaxArcadeExpandedBytes - expanded || name.EndsWith('/') ||
                Path.GetExtension(name).Equals(".chd", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a MAME game ZIP without CHD files and within the expanded size limit.");
            expanded += entry.Length;
            using var input = entry.Open();
            uint crc = uint.MaxValue;
            long remaining = entry.Length;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = input.Read(buffer.AsSpan(0, (int)Math.Min(buffer.Length, remaining)));
                if (count == 0)
                    throw new InvalidDataException("The Arcade ZIP contains a truncated entry.");
                for (int i = 0; i < count; i++)
                    crc = ZipCrcTable[(byte)(crc ^ buffer[i])] ^ (crc >> 8);
                remaining -= count;
            }
            if (input.ReadByte() != -1 || ~crc != entry.Crc32)
                throw new InvalidDataException("The Arcade ZIP contains a damaged entry.");
        }
        if (expanded == 0)
            throw new InvalidDataException("The Arcade ZIP contains no ROM data.");
    }

    private static NesIdentity ReadArcadeIdentity(Stream content, string fileSha1)
    {
        if (content.Length is <= 0 or > MaxArcadeZipBytes || Convert.ToHexStringLower(SHA1.HashData(content)) != fileSha1)
            throw new InvalidDataException("The stored Arcade ZIP does not match its library checksum.");
        return new NesIdentity(fileSha1, fileSha1) { System = GameSystem.Arcade };
    }

    private static string? ValidMameShortname(string? name) => name is { Length: >= 1 and <= 16 } &&
        name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_') ? name : null;

    private static void SaveArcadeShortname(string path, string shortname)
    {
        if (ReadTitle(path) != shortname)
            AtomicFile.Write(path + ".title", Encoding.UTF8.GetBytes(shortname));
    }

    private NesCatalogLookup? CachedArcadeRelease(NesIdentity identity) => ExactArcadeRelease(GetCachedGame, identity);

    private static NesCatalogLookup? ExactArcadeRelease(Func<NesIdentity, NesCatalogLookup?> read, NesIdentity identity)
    {
        try
        {
            return read(identity) is { IsExactFile: true, MatchedRelease.System: "arcade" } exact ? exact : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    internal string StageArcadeZip(string path, NesIdentity identity, string scratch)
    {
        RejectLink(path + ".title");
        string shortname = ValidMameShortname(CachedArcadeRelease(identity)?.MatchedRelease?.MameShortname) ??
            ValidMameShortname(ReadTitle(path)) ??
            throw EmulatorLoadException.For(GameSystem.Arcade, "The Arcade game is missing its MAME set shortname.");
        // Keep a catalog name for launches after lookup is turned off.
        SaveArcadeShortname(path, shortname);
        // MAME 0.289 builds a semicolon-separated search path in a fixed 512-byte argument.
        string searchPath = $"{scratch};{scratch}/mame/bios;{scratch}/mame/roms";
        if (scratch.AsSpan().ContainsAny(';', '"') || Encoding.UTF8.GetByteCount(searchPath) >= 512)
            throw EmulatorLoadException.For(GameSystem.Arcade, "Move Arcadary data to a shorter path without semicolons or quotation marks for MAME.");
        RejectLink(Path.Combine(_data, "cache"));
        RejectLink(Path.GetDirectoryName(scratch)!);
        Directory.CreateDirectory(scratch);
        string staged = Path.Combine(scratch, shortname + ".zip");
        File.Copy(path, staged);
        return staged;
    }
}

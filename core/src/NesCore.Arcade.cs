using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Arcadary.Core;

public sealed partial class NesCore
{
    internal const int MaxArcadeZipBytes = 128 * 1024 * 1024;
    internal const int MaxArcadeEntries = 4096;
    private const int MaxArcadeExpandedBytes = 512 * 1024 * 1024;

    internal async Task<GameImportResult?> TryImportArcadeForBrowserAsync(MemoryStream content, string fileName,
        CancellationToken cancellationToken)
    {
        var (known, detected, problem) = InspectArcadeZip(content, cancellationToken);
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
        if (!known && CachedArcadeRelease(identity) is null && !File.Exists(GamePath(sha1, GameSystems.ArcadeZipExtension)))
            return null;
        if (problem is not null)
            throw new InvalidDataException(problem);
        lock (_libraryLock)
        {
            CheckLibraryDirectory();
            if (StoredCartridgeExtension(sha1) is { } stored && stored != GameSystems.ArcadeZipExtension)
                throw new InvalidDataException("This file is already installed in another format.");
            string path = GamePath(sha1, GameSystems.ArcadeZipExtension);
            LibraryPath.RejectLink(path);
            LibraryPath.RejectLink(path + ".title");
            bool installed = File.Exists(path);
            var catalog = CachedArcadeRelease(identity);
            string? saved = ValidMameShortname(ReadTitle(path));
            // A new filename corrects a saved name, unless the catalog supplied it before lookup was turned off.
            string? confirmed = saved is not null && saved == ExactArcadeRelease(_catalog.GetCached, identity)?.MatchedRelease?.MameShortname
                ? saved : null;
            string? shortname = ValidMameShortname(catalog?.MatchedRelease?.MameShortname) ?? confirmed ?? ValidMameShortname(detected) ??
                ValidMameShortname(Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant()) ?? saved;
            if (shortname is null)
                throw new InvalidDataException("Several arcade games use these ROMs. Name the ZIP after its MAME set.");
            if (!installed && catalog is not null &&
                FindInstalledEquivalent(ReadLibrary(), GameSystem.Arcade, catalog) is { } equivalent)
                return new GameImportResult(equivalent.Title, GameImportStatus.AlreadyInLibrary, GameSystem.Arcade.Label());

            StoreCartridge(image.Span, identity, GameSystems.ArcadeZipExtension, shortname + ".zip");
            SaveArcadeShortname(path, shortname);
            return new GameImportResult(shortname, installed ? GameImportStatus.AlreadyInLibrary : GameImportStatus.Added,
                GameSystem.Arcade.Label(), installed ? null : sha1);
        }
    }

    internal static bool IgnoreEntry(ZipArchiveEntry entry) =>
        entry.Name is "" or ".DS_Store" || entry.FullName.Replace('\\', '/').StartsWith("__MACOSX/", StringComparison.Ordinal) ||
        Path.GetExtension(entry.Name).ToLowerInvariant() is ".txt" or ".nfo" or ".md";

    /// <summary>
    /// Whether the chip index knows this set, its driver unless several share the ROMs, and why a known set cannot be used.
    /// </summary>
    private static (bool Known, string? Driver, string? Problem) InspectArcadeZip(Stream content, CancellationToken cancellationToken)
    {
        if (content.Length is <= 0 or > MaxArcadeZipBytes)
            return (false, null, "The Arcade ZIP exceeds the upload limit or is empty.");

        content.Position = 0;
        ZipArchive archive;
        try { archive = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true); }
        catch (InvalidDataException) { return (false, null, "The Arcade ZIP is damaged."); }
        using var opened = archive;
        if (archive.Entries.Count is 0 or > MaxArcadeEntries)
            return (false, null, "Choose a single MAME game ZIP.");

        string? problem = null;
        var chips = new List<string>();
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
                problem ??= "The Arcade ZIP contains an invalid entry.";
            if (name.EndsWith('/') && entry.Length == 0)
                continue;
            if (entry.Length > MaxArcadeExpandedBytes - expanded || name.EndsWith('/') ||
                Path.GetExtension(name).Equals(".chd", StringComparison.OrdinalIgnoreCase))
                return (false, null, "Choose a MAME game ZIP without CHD files and within the expanded size limit.");
            expanded += entry.Length;
            using var chip = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            uint crc = uint.MaxValue;
            long read = 0;
            try
            {
                using var input = entry.Open();
                while (input.Read(buffer) is > 0 and var count)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((read += count) > entry.Length)
                        break;
                    chip.AppendData(buffer, 0, count);
                    for (int i = 0; i < count; i++)
                        crc = ZipCrcTable[(byte)(crc ^ buffer[i])] ^ (crc >> 8);
                }
            }
            catch (InvalidDataException) { read = -1; }
            if (read != entry.Length || ~crc != entry.Crc32)
                problem ??= "The Arcade ZIP contains a damaged entry.";
            if (!IgnoreEntry(entry) && !name.Contains('/'))
                chips.Add(Convert.ToHexStringLower(chip.GetHashAndReset()));
        }
        bool known = ArcadeChipIndex.TryMatch(chips, out string? driver);
        return (known, driver, problem);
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
        LibraryPath.RejectLink(path + ".title");
        string shortname = ValidMameShortname(CachedArcadeRelease(identity)?.MatchedRelease?.MameShortname) ??
            ValidMameShortname(ReadTitle(path)) ??
            throw EmulatorLoadException.For(GameSystem.Arcade, "The Arcade game is missing its MAME set shortname.");
        // Keep a catalog name for launches after lookup is turned off.
        SaveArcadeShortname(path, shortname);
        // MAME 0.289 builds a semicolon-separated search path in a fixed 512-byte argument.
        string searchPath = $"{scratch};{scratch}/mame/bios;{scratch}/mame/roms";
        if (scratch.AsSpan().ContainsAny(';', '"') || Encoding.UTF8.GetByteCount(searchPath) >= 512)
            throw EmulatorLoadException.For(GameSystem.Arcade, "Move Arcadary data to a shorter path without semicolons or quotation marks for MAME.");
        LibraryPath.RejectLink(Path.Combine(_data, "cache"));
        LibraryPath.RejectLink(Path.GetDirectoryName(scratch)!);
        Directory.CreateDirectory(scratch);
        string staged = Path.Combine(scratch, shortname + ".zip");
        File.Copy(path, staged);
        StageArcadeParts(shortname, staged, scratch);
        if (ArcadeDrivingControls.Supports(shortname))
            ArcadeDrivingControls.Configure(scratch);
        return staged;
    }

    /// <summary>Keeps the shared chips found in an uploaded ZIP, one file per chip. The ZIP itself is left as it is.</summary>
    internal (IReadOnlyList<string> Zips, bool NothingElse) ImportArcadeParts(Stream content)
    {
        Dictionary<string, byte[]> chips;
        int others;
        try { (chips, others) = ArcadeParts.Read(content); }
        catch (InvalidDataException) { return ([], false); } // The game importers report a damaged ZIP.
        foreach (var (sha1, bytes) in chips)
            AtomicFile.Write(ArcadePartPath(sha1), bytes);
        return (ArcadeParts.ZipsOf(chips.Keys), chips.Count != 0 && others == 0);
    }

    /// <summary>The ZIPs whose shared chips this game still needs: neither stored nor in the game's own ZIP.</summary>
    internal IReadOnlyList<string> MissingArcadeParts(string shortname, Stream game)
    {
        var missing = ArcadeParts.Needs.Value.GetValueOrDefault(shortname, []).Where(chip => !File.Exists(ArcadePartPath(chip.Sha1))).ToArray();
        if (missing.Length == 0)
            return [];
        var own = ArcadeParts.Read(game).Chips;
        return [.. missing.Where(chip => !own.ContainsKey(chip.Sha1)).Select(chip => chip.Zip + ".zip").Distinct()];
    }

    private string ArcadePartPath(string sha1) => FirmwarePath(CoreSaveDirectory(GameSystem.Arcade), sha1 + ".chip");

    /// <summary>Puts the game's shared chips where MAME looks for them: a folder named after their ZIP, beside the game.</summary>
    private void StageArcadeParts(string shortname, string staged, string scratch)
    {
        using (var game = File.OpenRead(staged))
        {
            if (MissingArcadeParts(shortname, game) is { Count: > 0 } missing)
                throw new ArcadePartsException(ArcadeParts.Missing(missing));
        }
        foreach (var chip in ArcadeParts.Needs.Value.GetValueOrDefault(shortname, []))
        {
            string stored = ArcadePartPath(chip.Sha1);
            if (!File.Exists(stored))
                continue; // The game's own ZIP has it.
            byte[] bytes = File.ReadAllBytes(stored);
            if (GameChecksum.Sha1(bytes) != chip.Sha1)
                throw new ArcadePartsException($"A shared arcade chip is damaged. Add {chip.Zip}.zip again in Add games.");
            string folder = Directory.CreateDirectory(Path.Combine(scratch, chip.Zip)).FullName;
            File.WriteAllBytes(Path.Combine(folder, chip.Name), bytes);
        }
    }
}

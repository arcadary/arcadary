using System.Diagnostics;

namespace Arcadary.Core;

public sealed class LibraryFileMissingException() : IOException("The game file is no longer in the library.");

public sealed class LibraryPathRedirectedException() : IOException(
    "Arcadary cannot use symbolic links for the library or its data. Use a folder without symbolic links.");

internal sealed class GameRunningException() : InvalidOperationException(
    "Close the game on the launcher before removing it.");

public sealed partial class NesCore
{
    // When both locks are needed, acquire the library lock before the settings lock.
    private readonly object _libraryLock = new();
    private (NesSession Session, string File, string? Scratch)? _playing;
    private Task<bool> _catalogRefresh = Task.FromResult(false);
    private readonly HashSet<string> _catalogMisses = new(StringComparer.Ordinal);

    public static string DeviceName(bool steamDeck) => steamDeck ? "Steam Deck" : "Steam Machine";

    /// <summary>Refresh catalog data and library artwork in the background.</summary>
    public Task<bool> RefreshLibraryCatalogAsync(IReadOnlyList<NesLibraryGame> files)
    {
        lock (_libraryLock)
        {
            if (files.Count != 0 && _catalogRefresh.IsCompleted && CatalogConsent is true)
                _catalogRefresh = Task.Run(() => RefreshCatalogForLibraryAsync(files));
            return _catalogRefresh;
        }
    }

    private async Task<bool> RefreshCatalogForLibraryAsync(IReadOnlyList<NesLibraryGame> files)
    {
        using var refresh = BeginCatalogOperation(CancellationToken.None, out _);
        if (refresh is null)
            return false;
        bool changed = false;
        var checkedGames = new Dictionary<string, NesGamePage>(StringComparer.Ordinal);
        var checkedPictures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (refresh.IsCancellationRequested)
                return changed;
            if (_catalogMisses.Contains(file.FileSha1))
                continue;
            try
            {
                var identity = ReadLibraryIdentity(file.FileSha1);
                if (identity is null)
                    continue;

                var cached = GetCachedGame(identity)?.Game;
                NesGamePage? game;
                if (cached?.Id is { } gameId)
                {
                    if (!checkedGames.TryGetValue(gameId, out game))
                    {
                        await _catalogGate.WaitAsync(refresh.Token).ConfigureAwait(false);
                        try
                        {
                            var result = await _catalog.RefreshGameAsync(gameId, refresh.Token).ConfigureAwait(false);
                            game = result.Game;
                            changed |= result.Changed;
                        }
                        finally { _catalogGate.Release(); }
                    }
                }
                else
                {
                    var result = await LookupCatalogAsync(() => identity, refresh.Token).ConfigureAwait(false);
                    if (result?.FileNotFound == true)
                        _catalogMisses.Add(file.FileSha1);
                    game = result?.Lookup?.Game;
                    changed |= result?.Lookup is not null;
                }

                if (game?.Id is not { } checkedId)
                    continue;
                checkedGames[checkedId] = game;
                if (game.LibraryPictureFor(file.System)?.Url is { } picture && checkedPictures.Add(picture) &&
                    _catalog.GetCachedScreenshotPath(picture) is null)
                {
                    await _catalog.GetScreenshotPathAsync(picture, refresh.Token).ConfigureAwait(false);
                    changed = true;
                }
            }
            catch (OperationCanceledException) when (refresh.IsCancellationRequested) { return changed; }
            catch (Exception)
            {
                Trace.TraceWarning("The launcher could not refresh a catalog entry.");
            }
        }
        return changed;
    }

    internal async Task<GameImportResult> ImportForBrowserAsync(ReadOnlyMemory<byte> content, string fileName,
        CancellationToken cancellationToken)
    {
        var upload = ReadCartridgeUpload(content, fileName);
        string extension = upload.Extension;
        if (!GameSystems.CartridgeFileExtensions.Contains(extension))
            throw new InvalidDataException("Expected a supported cartridge.");
        var identity = CartridgeIdentification.Identify(upload.Image.Span, extension);
        cancellationToken.ThrowIfCancellationRequested();
        upload = ChooseCartridgeStorage(upload);
        if (TryImportBrowserImage(upload, identity, checkOnline: true) is { } result)
            return result;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        NesCatalog.LookupResult? exactLookup = null;
        try
        {
            if (extension == ".bin")
                exactLookup = await WithCatalogConsentAsync((token, _) => _catalog.FindExactFileAsync(identity.FileSha1, token), deadline.Token)
                    .ConfigureAwait(false);
            else
                await LookupCatalogAsync(() => identity, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidDataException or System.Text.Json.JsonException) { }

        cancellationToken.ThrowIfCancellationRequested();
        return TryImportBrowserImage(upload, identity, checkOnline: false,
            lookupUnavailable: exactLookup is null or { Lookup: null, FileNotFound: false })!;
    }

    private GameImportResult? TryImportBrowserImage(CartridgeUpload upload, NesIdentity identity,
        bool checkOnline, bool lookupUnavailable = false)
    {
        string extension = upload.Extension;
        string fileName = upload.FileName!;
        lock (_libraryLock)
        lock (_settingsLock)
        {
            CheckLibraryDirectory();
            if (extension == ".bin")
            {
                if (RawAtariStorageExtension(identity.FileSha1) is not { } identified)
                {
                    if (checkOnline && CatalogConsent is true)
                        return null;
                    string reason = CatalogConsent is not true ? "Catalog lookup is required to identify an Atari .bin" :
                        lookupUnavailable ? "Atari catalog lookup failed. Try adding this .bin again." :
                        "No Atari cartridge catalog match for this .bin";
                    return new GameImportResult(fileName, GameImportStatus.NotSupported, reason);
                }
                CartridgeIdentification.ValidateIdentifiedRawSize(upload.Image.Length, identified);
                extension = identified;
                identity = extension == ".a26" ? CartridgeIdentification.Identify(upload.Image.Span, extension) : identity;
            }
            // The preference may have changed while the upload was checked or compressed.
            upload = ChooseCartridgeStorage(upload);
            extension = upload.StoredExtension(extension, identity.System);
            if (StoredCartridgeExtension(identity.FileSha1) is { } stored && extension != stored)
            {
                string storedPath = GamePath(identity.FileSha1, stored);
                RejectLink(storedPath);
                string storedTitle = ReadTitle(storedPath) ?? Path.GetFileNameWithoutExtension(fileName);
                string storedSystem = GameSystems.ForExtension(stored).Label();
                return RestoreRetainedAmigaDisk(identity)
                    ? new GameImportResult(storedTitle, GameImportStatus.Added, storedSystem, identity.FileSha1)
                    : new GameImportResult(storedTitle, GameImportStatus.AlreadyInLibrary, storedSystem);
            }
            string path = GamePath(identity.FileSha1, extension);
            RejectLink(path);
            bool alreadyStored = File.Exists(path) &&
                !(identity.System == GameSystem.Amiga && File.Exists(RetainedAmigaDiskPath(identity.FileSha1)));
            if (!alreadyStored && identity.System == GameSystem.Nes && CatalogConsent is true)
            {
                var installed = ReadLibrary();
                if (FindInstalledEquivalent(installed, identity.System, _catalog.GetCached(identity)) is { } equivalent)
                    return new GameImportResult(equivalent.Title, GameImportStatus.AlreadyInLibrary, "NES");
                if (checkOnline && installed.Length > 0)
                    return null;
            }

            StoreCartridge(upload.StoredBytes, identity, extension, fileName);
            string title = ReadTitle(path) ?? Path.GetFileNameWithoutExtension(fileName);
            string system = identity.System.Label();
            return alreadyStored ? new GameImportResult(title, GameImportStatus.AlreadyInLibrary, system)
                : new GameImportResult(title, GameImportStatus.Added, system, identity.FileSha1);
        }
    }

    private string? RawAtariStorageExtension(string sha1)
    {
        if (StoredCartridgeExtension(sha1) is { } stored)
        {
            string extension = GameSystems.WithoutArchiveExtension(stored);
            return extension is ".a26" or ".bin" ? extension : null;
        }
        if (CatalogConsent is not true)
            return null;
        return _catalog.GetCachedExactSystem(sha1) switch
        {
            "atari2600" => ".a26",
            "atari7800" => ".bin",
            _ => null,
        };
    }

    private NesLibraryGame? FindInstalledEquivalent(IEnumerable<NesLibraryGame> installed, GameSystem system, NesCatalogLookup? lookup)
    {
        if (lookup?.MatchedRelease?.Files is not { } files || lookup.Game?.Releases is not { } releases)
            return null;

        var equivalentChecksums = files.Select(file => file?.Sha1).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var knownChecksums = NesGameDetails.ReleaseChecksums(releases, system);
        foreach (var game in installed)
        {
            if (game.System == system && ReadIdentity(game.FileSha1) is { } identity &&
                equivalentChecksums.Contains(NesGameDetails.ReleaseChecksum(identity, knownChecksums)))
                return game;
        }
        return null;
    }

    /// <summary>Group local copies using catalog data already on the device, when enabled.</summary>
    public IReadOnlyList<NesGameDetails> ListLibraryGames(bool steamDeck)
    {
        lock (_libraryLock)
        lock (_settingsLock)
        {
            var files = ReadLibrary();
            if (CatalogConsent is not true)
                return files.Where(file => !file.IsRetainedAmigaDisk).Select(game => NesGameDetails.Local(game)).ToArray();

            var copies = files.Select(game =>
            {
                var identity = ReadIdentity(game.FileSha1);
                var lookup = identity is null ? null : _catalog.GetCached(identity);
                return new LibraryCopy(game, identity, lookup?.File, lookup?.Game);
            }).ToArray();
            var claimed = new HashSet<string>(StringComparer.Ordinal);
            var games = new List<NesGameDetails>();
            foreach (var group in copies.Where(copy => copy.GameId is not null)
                .GroupBy(copy => copy.GameId!, StringComparer.Ordinal))
            {
                // ReadLibrary orders files by title, then checksum, independently of play history.
                var opened = group.First();
                var catalog = group.Select(copy => copy.Catalog).FirstOrDefault(page => page is not null);
                var details = ResolveOwnedGame(opened.File, opened.Match!, catalog,
                    copies.Where(copy => !claimed.Contains(copy.File.FileSha1)), steamDeck);
                if (details is null)
                    continue;
                foreach (var file in InstalledMedia(details))
                    claimed.Add(file.FileSha1);
                games.Add(details);
            }
            games.AddRange(copies.Where(copy => !copy.File.IsRetainedAmigaDisk && !claimed.Contains(copy.File.FileSha1))
                .Select(copy => NesGameDetails.Local(copy.File, match: copy.Match)));
            return games;
        }
    }

    private sealed record LibraryCopy(NesLibraryGame File, NesIdentity? Identity, NesCatalogMatch? Match, NesGamePage? Catalog = null)
    {
        public string? GameId => CatalogGameId(Match);
    }

    private static string? CatalogGameId(NesCatalogMatch? match) =>
        string.IsNullOrWhiteSpace(match?.GameId) ? null : match.GameId;

    private NesGameDetails? ResolveOwnedGame(NesLibraryGame opened, NesCatalogMatch match, NesGamePage? catalog,
        IEnumerable<LibraryCopy> copies, bool steamDeck)
    {
        string gameId = match.GameId!;
        string? savedDefault = ReadDefaultRelease(gameId);
        var candidates = copies.Where(copy => copy.GameId is null || copy.GameId == gameId).ToArray();
        var fallback = candidates.FirstOrDefault(copy => copy.GameId == gameId && !copy.File.IsRetainedAmigaDisk);
        if (fallback is not null && fallback.File.FileSha1 != opened.FileSha1)
        {
            opened = fallback.File;
            match = fallback.Match!;
        }
        var details = catalog is null
            ? opened.IsRetainedAmigaDisk ? null : NesGameDetails.Local(opened, NesCatalogState.Unavailable, match)
            : NesGameDetails.Resolve(opened, catalog, gameId, candidates.Select(copy => (copy.File, copy.Identity)),
                savedDefault, steamDeck, match.Status == "verified" &&
                    (opened.System != GameSystem.Atari7800 || opened.FileSha1 == match.Sha1),
                catalog.Releases?.Any(AmigaDiskSet.HasDiskLayout) is true ? ReadPreferredAmigaDisks(gameId) : new HashSet<string>());
        if (details is null)
            return null;
        var listed = OwnedFiles(details).Select(file => file.FileSha1).ToHashSet(StringComparer.Ordinal);
        // File matches can survive a missing or older game page. Keep their exact copies accessible.
        var extra = candidates.Where(copy => copy.Match?.GameId == gameId && !copy.File.IsRetainedAmigaDisk &&
            !listed.Contains(copy.File.FileSha1))
            .Select(copy => NesGameDetails.Local(copy.File, match: copy.Match).Default).ToArray();
        var preferred = extra.FirstOrDefault(release => release.LocalGame?.FileSha1 == savedDefault) ?? details.Default;
        return details with
        {
            Releases = extra.Length == 0 ? details.Releases : details.Releases.Concat(extra)
                .OrderByDescending(release => release.LocalGame is not null).ToArray(),
            Default = preferred,
            HasExplicitDefault = preferred.OwnedFiles.Any(file => file.FileSha1 == savedDefault),
        };
    }

    public static IEnumerable<NesLibraryGame> OwnedFiles(NesGameDetails game) =>
        game.Releases.SelectMany(release => release.OwnedFiles).DistinctBy(file => file.FileSha1);

    public static IEnumerable<NesLibraryGame> InstalledMedia(NesGameDetails game) =>
        OwnedFiles(game).Concat(game.Releases.Where(release => release.LocalGame is not null)
            .SelectMany(CompatibleAmigaMedia).Where(file => file.IsRetainedAmigaDisk)).DistinctBy(file => file.FileSha1);

    private static IEnumerable<NesLibraryGame> CompatibleAmigaMedia(NesReleaseDetails release) =>
        release.AmigaDisks?.Slots.SelectMany(slot => slot.SharedFiles) ?? [];

    public bool IsFavorite(NesGameDetails game) => IsFavorite(game, ReadSettings().FavoriteGames);

    public IReadOnlyList<NesGameDetails> ListFavorites(IReadOnlyList<NesGameDetails> games)
    {
        var favorites = ReadFavorites(games);
        return favorites is { Count: > 0 } ? games.Where(game => IsFavorite(game, favorites)).ToArray() : [];
    }

    internal static bool IsFavorite(NesGameDetails game, HashSet<string>? favorites) =>
        favorites is not null && OwnedFiles(game).Any(file => favorites.Contains(file.FileSha1));

    internal HashSet<string>? ReadFavorites(IEnumerable<NesGameDetails> games)
    {
        lock (_settingsLock)
        {
            var settings = ReadSettings();
            var favorites = settings.FavoriteGames;
            if (favorites is not { Count: > 0 })
                return favorites;

            // A copy can be starred before the catalog identifies its other owned releases.
            int count = favorites.Count;
            foreach (var game in games.Where(game => game.GameId is not null && IsFavorite(game, favorites)))
                favorites.UnionWith(OwnedFiles(game).Select(file => file.FileSha1));
            if (favorites.Count != count)
                WriteSettings(settings);
            return favorites;
        }
    }

    public void SetFavorite(NesGameDetails game, bool favorite) => SetFavorites([game], favorite);

    internal void SetFavorites(IEnumerable<NesGameDetails> games, bool favorite)
    {
        lock (_settingsLock)
        {
            var settings = ReadSettings();
            var favorites = settings.FavoriteGames ?? [];
            var keys = games.SelectMany(OwnedFiles).Select(file => ValidateSha1(file.FileSha1));
            if (favorite)
                favorites.UnionWith(keys);
            else
                favorites.ExceptWith(keys);
            WriteSettings(settings with { FavoriteGames = favorites });
        }
    }

    internal DateTimeOffset AddedAt(NesLibraryGame file) => File.GetLastWriteTimeUtc(GamePath(file.FileSha1));

    internal long LibraryFileSize(NesLibraryGame file)
    {
        lock (_libraryLock)
        {
            try
            {
                var info = new FileInfo(GamePath(file.FileSha1));
                return info.LinkTarget is null ? info.Length : 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 0; }
        }
    }

    /// <summary>Remove one release's installed files while keeping its progress and any media used by other releases.</summary>
    public bool RemoveInstalledRelease(NesGameDetails game, NesReleaseDetails release)
    {
        lock (_libraryLock)
        lock (_settingsLock)
        {
            var owned = release.OwnedFiles.Select(file => ValidateSha1(file.FileSha1)).ToHashSet(StringComparer.Ordinal);
            if (owned.Count == 0 || !game.Releases.Contains(release))
                return false;

            CheckRemovalPaths();
            var current = ListLibraryGames(steamDeck: false).FirstOrDefault(candidate =>
                (game.GameId is null || candidate.GameId == game.GameId) &&
                OwnedFiles(candidate).Any(file => owned.Contains(file.FileSha1)));
            if (current?.Releases.FirstOrDefault(candidate => owned.SetEquals(candidate.OwnedFiles.Select(file => file.FileSha1)))
                is not { } target)
                return false;

            var otherReleases = current.Releases.Where(candidate => candidate != target && candidate.LocalGame is not null).ToArray();
            var otherOwned = otherReleases.SelectMany(candidate => candidate.OwnedFiles)
                .Select(file => file.FileSha1).ToHashSet(StringComparer.Ordinal);
            var otherShared = otherReleases.SelectMany(CompatibleAmigaMedia)
                .Select(file => file.FileSha1).ToHashSet(StringComparer.Ordinal);
            var kept = owned.Where(hash => otherShared.Contains(hash) && !otherOwned.Contains(hash)).ToArray();
            var removed = owned.Concat(CompatibleAmigaMedia(target).Where(file => file.IsRetainedAmigaDisk)
                    .Select(file => file.FileSha1))
                .Where(hash => !otherOwned.Contains(hash) && !otherShared.Contains(hash)).ToHashSet(StringComparer.Ordinal);
            CheckPlayingMedia(removed);
            var paths = removed.SelectMany(LibraryMediaPaths).Distinct().ToArray();
            foreach (string path in paths)
                RejectLink(path);

            ReadFavorites([current]);
            StageRemoval([], paths, kept);
            return true;
        }
    }

    private void CheckPlayingMedia(HashSet<string> files)
    {
        if (_playing is { } playing && (files.Contains(playing.File) || files.Any(playing.Session.UsesExtraDisk)))
            throw new GameRunningException();
    }

    /// <summary>Delete an imported copy and the progress stored for that exact file.</summary>
    public bool RemoveLibraryFile(string fileSha1) => RemoveLibraryFiles([fileSha1]);

    /// <summary>Delete imported copies and the progress stored for those exact files.</summary>
    public bool RemoveLibraryFiles(IEnumerable<string> fileSha1s)
    {
        lock (_libraryLock)
        {
            var files = fileSha1s.Select(ValidateSha1).ToHashSet(StringComparer.Ordinal);
            CheckPlayingMedia(files);

            CheckRemovalPaths();
            if (!files.Any(file => File.Exists(GamePath(file))))
                return false;

            var paths = DefaultReleasesFor(files).Concat(files.SelectMany(DeletionPaths)).Distinct().ToArray();
            foreach (string path in paths)
                RejectLink(path);

            lock (_settingsLock)
                StageRemoval(files, paths);
            return true;
        }
    }

    private IEnumerable<string> DefaultReleasesFor(HashSet<string> files)
    {
        if (!Directory.Exists(DefaultReleaseDirectory))
            yield break;
        foreach (string path in Directory.EnumerateFiles(DefaultReleaseDirectory))
        {
            string key = Path.GetFileName(path);
            if (key.Length != 64 || key.AsSpan().ContainsAnyExcept("0123456789abcdef"))
                continue;
            RejectLink(path);
            if (files.Contains(File.ReadAllText(path)))
                yield return path;
        }
    }

    private string[] DeletionPaths(string sha1)
    {
        string game = GamePath(sha1);
        var progress = new ResumeSave(SavePrefix(sha1));
        var d64 = new ResumeSave(SavePrefix(sha1), ".d64");
        var g64 = new ResumeSave(SavePrefix(sha1), ".g64");
        var adf = new ResumeSave(SavePrefix(sha1), ".adf");
        // The core names mapper-specific saves after the cartridge basename.
        string corePath = CoreSaveDirectory(GameSystems.ForExtension(LibraryFileInfo(game)?.Extension ?? ".nes"));
        var coreSaves = Directory.Exists(corePath) ? Directory.EnumerateFiles(corePath, sha1 + ".*") : [];
        var sharedDiskSaves = Directory.Exists(SaveDirectory) ? Directory.EnumerateFiles(SaveDirectory, sha1 + ".*.adf") : [];
        // The resume picture is stored inside the state file.
        return [.. coreSaves, .. sharedDiskSaves, d64.Backup, d64.Battery, g64.Backup, g64.Battery, adf.Backup, adf.Battery,
            progress.Backup, progress.Staged, progress.Battery, progress.State, PlayHistoryPath(sha1), .. LibraryMediaPaths(sha1)];
    }

    private IEnumerable<string> LibraryMediaPaths(string sha1) => GameSystems.LibraryFileExtensions
        .Select(extension => GamePath(sha1, extension)).SelectMany(path => new[] { path + ".title", path })
        .Append(CatalogSha1Path(sha1)).Append(RetainedAmigaDiskPath(sha1));

    internal static void RejectLink(string path)
    {
        if (new FileInfo(path).LinkTarget is not null)
            throw new LibraryPathRedirectedException();
    }

    private string SaveDirectory => Path.Combine(_data, "saves");
    private string SavePrefix(string sha1) => Path.Combine(SaveDirectory, ValidateSha1(sha1));
    private string CoreSaveDirectory(GameSystem system) => Path.Combine(SaveDirectory, system.CoreName().ToLowerInvariant());

    /// <summary>Where a system keeps a ROM that several of its games need.</summary>
    internal static string FirmwarePath(string coreSaveDirectory, string fileName)
    {
        string systemDirectory = Path.Combine(coreSaveDirectory, "system");
        string path = Path.Combine(systemDirectory, fileName);
        RejectLink(Path.GetDirectoryName(coreSaveDirectory)!);
        RejectLink(coreSaveDirectory);
        RejectLink(systemDirectory);
        RejectLink(path);
        return path;
    }

    internal void ImportAmigaFirmware(IReadOnlyList<AmigaFirmware.Upload> uploads) =>
        AmigaDisk.InstallFirmware(CoreSaveDirectory(GameSystem.Amiga), uploads);

    private void CheckLibraryDirectory()
    {
        RejectLink(_data);
        RejectLink(LibraryDirectory);
        if (Directory.Exists(PendingRemoval))
            throw new IOException("Restart Arcadary to finish recovering the library.");
    }

    private void ReleasePlayingFile(NesSession session, bool keepScratch)
    {
        lock (_libraryLock)
        {
            if (_playing is not { } playing || playing.Session != session)
                return;
            if (!keepScratch)
                DeleteScratch(playing.Scratch);
            _playing = null;
        }
    }

    internal static void DeleteScratch(string? directory)
    {
        try
        {
            if (directory is not null)
                Directory.Delete(directory, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Arcadary.Core;

public sealed record NesIdentity(string FileSha1, string CatalogSha1)
{
    public GameSystem System { get; internal init; }
}
public sealed record NesLibraryGame(string FileSha1, string Title, DateTimeOffset? LastPlayed = null)
{
    public AllTimeRank? AllTimeRank { get; internal init; }
    public string? CachedCoverPath { get; internal init; }
    public string Extension { get; internal init; } = ".nes";
    internal bool IsRetainedAmigaDisk { get; init; }
    public GameSystem System => GameSystems.ForExtension(Extension);
    internal string DisplayExtension => Extension == GameSystems.DreamcastDiscExtension ? ".chd" : Extension;
    public C64MediaType? C64MediaType => C64Media.TypeFor(GameSystems.WithoutArchiveExtension(Extension));
}

public sealed partial class NesCore : IDisposable
{
    private readonly string _data;
    private readonly NesCatalog _catalog;
    private readonly SemaphoreSlim _catalogGate = new(1);
    private readonly object _settingsLock = new();
    private CancellationTokenSource _consentLifetime = new();

    public NesCore(string appDataDirectory, Uri? service = null, HttpMessageHandler? transport = null)
    {
        _data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDataDirectory));
        RecoverRemoval();
        _catalog = new NesCatalog(service ?? new Uri("https://api.arcadary.org/"), Path.Combine(_data, "cache"), transport);
    }

    public static NesIdentity Identify(ReadOnlySpan<byte> image) => CartridgeIdentification.IdentifyNes(image);

    internal static int UploadLimitFor(string extension) => extension switch
    {
        GameSystems.CartridgeArchiveExtension => MaxCartridgeArchiveBytes,
        ".z64" or ".v64" or ".n64" => CartridgeIdentification.MaxN64CartridgeBytes,
        ".gb" or ".gbc" => CartridgeIdentification.MaxGameBoyCartridgeBytes,
        ".crt" or ".d64" or ".t64" or ".tap" or ".g64" or ".nib" or ".adf" or ".smd" => CartridgeIdentification.MaxBytesFor(extension),
        OpticalDiscExtension => MaxOpticalDiscBytes,
        _ => CartridgeIdentification.MaxCartridgeBytes,
    };

    public NesIdentity Import(Stream source, string? fileName = null)
    {
        string extension = Path.GetExtension(fileName)?.ToLowerInvariant() ?? string.Empty;
        if (extension == ".chd")
            return ImportOpticalDiscAsync(source, fileName!, expectedLength: null, CancellationToken.None)
                .GetAwaiter().GetResult().Identity;

        int uploadLimit = UploadLimitFor(extension);
        using var bytes = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        int count;
        while ((count = source.Read(buffer)) != 0)
        {
            if (bytes.Length + count > uploadLimit)
                throw new InvalidDataException("The cartridge image exceeds the size limit.");
            bytes.Write(buffer, 0, count);
        }

        var upload = ReadCartridgeUpload(bytes.GetBuffer().AsMemory(0, (int)bytes.Length), fileName);
        var image = upload.Image.Span;
        extension = upload.Extension;
        if (upload.Archive.IsEmpty && (!GameSystems.CartridgeFileExtensions.Contains(extension) ||
            (GameSystems.ForExtension(extension) is not (GameSystem.N64 or GameSystem.C64 or GameSystem.Amiga) && image.StartsWith("NES\u001a"u8))))
            extension = ".nes";
        var identity = CartridgeIdentification.Identify(image, extension);
        upload = ChooseCartridgeStorage(upload);
        lock (_libraryLock)
        lock (_settingsLock)
        {
            CheckLibraryDirectory();
            if (extension == ".bin")
            {
                extension = RawAtariStorageExtension(identity.FileSha1) ??
                    throw new InvalidDataException("This .bin file must match an Atari cartridge checksum.");
                CartridgeIdentification.ValidateIdentifiedRawSize(image.Length, extension);
                if (extension == ".a26")
                    identity = CartridgeIdentification.Identify(image, extension);
            }
            // The preference may have changed while the upload was checked or compressed.
            upload = ChooseCartridgeStorage(upload);
            extension = upload.StoredExtension(extension, identity.System);
            if (StoredCartridgeExtension(identity.FileSha1) is { } stored && extension != stored)
            {
                string storedPath = GamePath(identity.FileSha1, stored);
                RejectLink(storedPath);
                var installed = ReadInstalledGame(storedPath, identity.FileSha1).Identity;
                RestoreRetainedAmigaDisk(identity);
                return installed;
            }
            RejectLink(GamePath(identity.FileSha1, extension));
            StoreCartridge(upload.StoredBytes, identity, extension, upload.FileName);
        }
        return identity;
    }

    private void StoreCartridge(ReadOnlySpan<byte> image, NesIdentity identity, string extension, string? fileName)
    {
        string path = GamePath(identity.FileSha1, extension);
        string? sharedMarker = identity.System == GameSystem.Amiga ? RetainedAmigaDiskPath(identity.FileSha1) : null;
        if (sharedMarker is not null)
            RejectLink(sharedMarker);
        AtomicFile.Write(path, image, overwrite: false);
        if (sharedMarker is not null)
            File.Delete(sharedMarker);
        StoreGameTitle(path, fileName);
        CacheCatalogSha1(identity, overwrite: false);
    }

    private static void StoreGameTitle(string path, string? fileName)
    {
        if (fileName is not null)
        {
            string name = Path.GetFileNameWithoutExtension(fileName.Replace('\\', '/'));
            string title = new string(name.Where(c => !char.IsControl(c)).Take(120).ToArray()).Trim();
            if (title.Length > 0)
                AtomicFile.Write(path + ".title", Encoding.UTF8.GetBytes(title), overwrite: false);
        }
    }

    public IReadOnlyList<NesLibraryGame> ListGames()
    {
        lock (_libraryLock)
        lock (_settingsLock)
        {
            var games = ReadLibrary();
            if (games.Length == 0 || CatalogConsent is not true)
                return games;

            for (int i = 0; i < games.Length; i++)
            {
                var game = games[i];
                if (ReadIdentity(game.FileSha1) is not { } identity)
                    continue;

                var cached = _catalog.GetCached(identity);
                games[i] = game with
                {
                    AllTimeRank = AllTimeRanking.Find(_catalog.GetCachedMatch(identity)?.GameId),
                    CachedCoverPath = cached?.Game?.LibraryPictureFor(game.System)?.Url is { } url ? _catalog.GetCachedScreenshotPath(url) : null,
                };
            }
            return games;
        }
    }

    private NesLibraryGame[] ReadLibrary()
    {
        CheckLibraryDirectory();
        if (!Directory.Exists(LibraryDirectory))
            return [];

        return Directory.EnumerateFiles(LibraryDirectory)
            .Select(path => LibraryFileInfo(path) is { } game
                ? new NesLibraryGame(game.Sha1, ReadTitle(path) ?? game.Sha1, LastPlayed(game.Sha1))
                {
                    Extension = game.Extension,
                    IsRetainedAmigaDisk = GameSystems.ForExtension(game.Extension) == GameSystem.Amiga &&
                        File.Exists(RetainedAmigaDiskPath(game.Sha1)),
                }
                : null)
            .OfType<NesLibraryGame>()
            .GroupBy(game => game.FileSha1, StringComparer.Ordinal)
            .Select(files => files.MinBy(file => Array.IndexOf(GameSystems.LibraryFileExtensions, file.Extension))!)
            .OrderBy(game => game.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(game => game.FileSha1, StringComparer.Ordinal)
            .ToArray();
    }

    private static (string Sha1, string Extension)? LibraryFileInfo(string path)
    {
        string extension = Path.GetExtension(path);
        string sha1 = Path.GetFileNameWithoutExtension(path);
        if (GameSystems.IsCartridgeWrapper(extension) || path.EndsWith(GameSystems.DreamcastDiscExtension, StringComparison.Ordinal))
        {
            extension = Path.GetExtension(sha1) + extension;
            sha1 = Path.GetFileNameWithoutExtension(sha1);
        }
        return IsSha1(sha1) && GameSystems.LibraryFileExtensions.Contains(extension) ? (sha1, extension) : null;
    }

    private static string? ReadTitle(string path)
    {
        try { return File.ReadAllText(path + ".title"); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    /// <summary>Persist the player's launch request before loading a core or preparing a playthrough savepoint.</summary>
    public void RecordLaunchAttempt(NesLibraryGame game, string? catalogTitle, bool fromPlaythrough = false)
    {
        try
        {
            lock (_libraryLock)
            {
                string path = Path.Combine(_data, "launches.jsonl");
                RejectLink(_data);
                RejectLink(path);
                Directory.CreateDirectory(_data);
                var log = new FileInfo(path);
                if (log.Exists && log.Length >= 256 * 1024)
                    File.Move(path, path + ".1", overwrite: true);

                var entry = new
                {
                    time = DateTimeOffset.UtcNow,
                    title = game.Title == game.FileSha1 && !string.IsNullOrWhiteSpace(catalogTitle) ? catalogTitle : game.Title,
                    system = game.System.Key(),
                    fileSha1 = game.FileSha1,
                    action = fromPlaythrough ? "play-from-here" : "play",
                };
                using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                file.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry) + "\n"));
                file.Flush(flushToDisk: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Diagnostics must not prevent offline play when the log directory is unwritable.
            Console.Error.WriteLine($"Could not write the game launch log: {error.Message}");
        }
    }

    /// <summary>Record a successfully started game for the local Recently played shelf.</summary>
    public void RecordPlay(string fileSha1) => AtomicFile.Write(PlayHistoryPath(fileSha1), []);

    private DateTimeOffset? LastPlayed(string fileSha1)
    {
        var entry = new FileInfo(PlayHistoryPath(fileSha1));
        return entry.Exists ? entry.LastWriteTimeUtc : null;
    }

    /// <summary>Start a game from power-on or the saved battery, or from a savepoint created for the same file.</summary>
    public NesSession Start(string coreLibrary, string fileSha1, NesSavepoint? savepoint = null)
    {
        if (savepoint is null)
            return Open(coreLibrary, fileSha1);
        if (savepoint.FileSha1 != fileSha1)
            throw new ArgumentException("The savepoint belongs to a different game file.", nameof(savepoint));

        if (savepoint.KeepsLiveSession)
        {
            using var file = File.OpenRead(coreLibrary);
            if (!savepoint.CoreHash.AsSpan().SequenceEqual(SHA256.HashData(file)))
                throw new InvalidOperationException("The savepoint was created with a different emulator core.");
            lock (_libraryLock)
                return savepoint.TakeLiveSession(_playing?.Session);
        }

        // An Amiga savepoint plays on with the recording's Kickstart, disks, drives and button actions.
        var session = savepoint.AmigaSetup is { } amiga
            ? Open(coreLibrary, fileSha1, ownSaveDirectory: true, replay: true, inputOverrides: savepoint.AmigaActions, amigaSetup: amiga,
                amigaDisks: savepoint.AmigaDisks)
            : Open(coreLibrary, fileSha1, ownSaveDirectory: true);
        try
        {
            session.Load(savepoint);
            if (savepoint.AmigaSetup is not null)
                session.ContinueFromSavepoint();
        }
        catch
        {
            session.Dispose();
            throw;
        }
        return session;
    }

    internal NesSession Open(string coreLibrary, string fileSha1, bool ownSaveDirectory = false, bool replay = false,
        IReadOnlyDictionary<string, string>? inputOverrides = null, NesAmigaRecordingSetup? amigaSetup = null,
        IReadOnlyList<byte[]>? amigaDisks = null)
    {
        lock (_libraryLock)
            if (!File.Exists(GamePath(fileSha1, GameSystems.DreamcastDiscExtension)))
                return OpenSession(coreLibrary, fileSha1, ownSaveDirectory, replay, inputOverrides, amigaSetup, amigaDisks);
        if (replay || ownSaveDirectory)
            throw new NesSavepointException(NesSavepointFailure.Unavailable);

        // Flycast keeps its OpenGL context current on an emulator thread separate from Godot.
        var worker = new LiveReplayWorker();
        return worker.Prepare(() =>
        {
            var session = OpenSession(coreLibrary, fileSha1, ownSaveDirectory, replay, inputOverrides, amigaSetup, amigaDisks);
            session.AttachWorker(worker);
            return session;
        }).GetAwaiter().GetResult();
    }

    private NesSession OpenSession(string coreLibrary, string fileSha1, bool ownSaveDirectory, bool replay,
        IReadOnlyDictionary<string, string>? inputOverrides, NesAmigaRecordingSetup? amigaSetup,
        IReadOnlyList<byte[]>? amigaDisks)
    {
        lock (_libraryLock)
        {
            CheckLibraryDirectory();
            string path = GamePath(fileSha1);
            RejectLink(path);
            (byte[]? Image, NesIdentity Identity) game;
            try { game = ReadInstalledGame(path, fileSha1); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new LibraryFileMissingException();
            }
            var system = game.Identity.System;
            bool amigaDisk = system == GameSystem.Amiga;
            bool arcade = system == GameSystem.Arcade;
            if (arcade && (replay || ownSaveDirectory))
                throw new NesSavepointException(NesSavepointFailure.Unavailable);
            if (amigaSetup is not null && (!replay || !amigaDisk || !amigaSetup.IsValid() || amigaSetup.DiskSha1s![0] != fileSha1))
                throw new NesSavepointException(NesSavepointFailure.GameMismatch);
            if (amigaDisk && ownSaveDirectory && amigaSetup is null)
                throw new NesSavepointException(NesSavepointFailure.Unavailable);

            // Recordings replay from power-on with core defaults, except the C64 settings and Amiga button actions a
            // recording names. N64 prepares the release's frontend bindings for live input after replay.
            var recordedAmigaActions = replay && amigaDisk ? inputOverrides : null;
            if (replay && system != GameSystem.C64)
                inputOverrides = null;
            NesCatalogRelease? amigaRelease = null;
            NesCatalogLookup? amigaLookup = null;
            if ((!replay || system == GameSystem.N64) && (amigaDisk || inputOverrides is null))
            {
                try
                {
                    var cached = GetCachedGame(game.Identity);
                    if (system == GameSystem.Amiga)
                    {
                        amigaLookup = cached;
                        amigaRelease = cached is { IsExactFile: true } ? cached.MatchedRelease : null;
                    }
                    else
                        inputOverrides = cached?.MatchedRelease?.InputOverrides;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Optional catalog data must not prevent local play.
                }
            }
            var disks = amigaLookup is null ? null : GetCachedAmigaDiskSet(game.Identity, amigaLookup);
            if (disks is not null)
            {
                if (disks.MissingDiskMessage is { } missing)
                    throw new EmulatorLoadException(missing);
                var boot = disks.BootDisk ?? throw new EmulatorLoadException("Missing Amiga boot disk.");
                if (disks.Slots.Count is < 2 or > 20 ||
                    (disks.DriveCount != 1 && disks.DriveCount != Math.Min(disks.Slots.Count, 4)))
                    throw new EmulatorLoadException("Unsupported Amiga disk or drive count.");
                if (fileSha1 != boot.FileSha1)
                {
                    fileSha1 = boot.FileSha1;
                    path = GamePath(fileSha1);
                    RejectLink(path);
                    game = ReadInstalledGame(path, fileSha1);
                }
            }
            var diskSha1s = amigaSetup?.DiskSha1s ?? disks?.Slots.Select(slot => slot.Preferred!.FileSha1).ToArray();
            if (amigaDisks is not null && (amigaSetup is null || amigaDisks.Count != diskSha1s!.Count))
                throw new InvalidOperationException("The savepoint's Amiga disks do not match its disk set.");
            // Mesen keeps mapper saves in its save directory. Replays and savepoint sessions get an empty one of their own.
            string mediaExtension = Path.GetExtension(GameSystems.WithoutArchiveExtension(path));
            bool c64Disk = system == GameSystem.C64 && C64Media.IsDisk(mediaExtension);
            var amigaActions = recordedAmigaActions ?? amigaRelease?.InputOverrides;
            var amigaProfile = amigaDisk
                ? AmigaDisk.ProfileFor(amigaSetup?.Kickstart ?? amigaRelease?.Kickstart, amigaActions)
                : null;
            string? scratch = ownSaveDirectory || c64Disk || amigaDisk || arcade
                ? Path.Combine(_data, "cache", "sessions", Guid.NewGuid().ToString("N")) : null;
            NesSession session;
            try
            {
                string coreSaveDirectory = CoreSaveDirectory(system);
                string saveDirectory = ownSaveDirectory || amigaDisk || arcade ? scratch! : coreSaveDirectory;
                RejectLink(SaveDirectory);
                RejectLink(saveDirectory);
                if (system is GameSystem.Atari7800 or GameSystem.N64 or GameSystem.PlayStation or GameSystem.Dreamcast)
                    RejectLink(Path.Combine(saveDirectory, "system"));
                if (system == GameSystem.PlayStation && Directory.Exists(Path.Combine(saveDirectory, "system")))
                    foreach (string file in Directory.EnumerateFiles(Path.Combine(saveDirectory, "system")))
                        RejectLink(file);
                if (system == GameSystem.Dreamcast)
                {
                    string firmware = Path.Combine(saveDirectory, "system", "dc");
                    RejectLink(firmware);
                    foreach (string directory in new[] { saveDirectory, firmware })
                        if (Directory.Exists(directory))
                            foreach (string file in Directory.EnumerateFileSystemEntries(directory))
                                RejectLink(file);
                }
                if (system == GameSystem.N64)
                {
                    string mupenData = Path.Combine(saveDirectory, "system", "Mupen64plus");
                    RejectLink(mupenData);
                    RejectLink(Path.Combine(mupenData, "mupen64plus.ini"));
                }
                string cartridgeCache = Path.Combine(_data, "cache", "cartridges");
                string savePrefix = SavePrefix(fileSha1);
                string? diskWorkingCopy = null;
                if (c64Disk || amigaDisk)
                {
                    if (c64Disk && ownSaveDirectory && !replay)
                        throw new InvalidOperationException($"{system.Label()} disk playthrough savepoints are unavailable.");
                    string diskExtension = mediaExtension == ".nib" ? ".g64" : mediaExtension;
                    var disk = new ResumeSave(savePrefix, diskExtension);
                    if (!replay)
                        disk.Recover();
                    RejectLink(Path.Combine(_data, "cache"));
                    RejectLink(Path.GetDirectoryName(scratch!)!);
                    Directory.CreateDirectory(scratch!);
                    if (amigaProfile is not null)
                        AmigaDisk.StageKickstart(coreSaveDirectory, scratch!, amigaProfile);
                    byte[]? image = replay ? null : ReadWritableDisk(disk.Battery);
                    if (image is null && mediaExtension == ".nib")
                    {
                        image = ConvertC64Nib(coreLibrary, game.Image!, scratch!, cartridgeCache);
                        if (!replay)
                            AtomicFile.Write(disk.Battery, image, overwrite: false);
                    }
                    diskWorkingCopy = Path.Combine(scratch!, fileSha1 + diskExtension);
                    // A savepoint session starts from the disks as the replay left them.
                    image ??= amigaDisks?[0] ?? game.Image!;
                    File.WriteAllBytes(diskWorkingCopy, image);
                }
                var extras = disks is null ? [] : PrepareAmigaSecondaryDisks(disks, fileSha1, scratch!);
                string launchPath = arcade ? StageArcadeZip(path, game.Identity, scratch!) : diskWorkingCopy ?? path;
                if (diskSha1s is { Count: > 1 })
                {
                    // Recorded sessions use their exact disk list, independent of current library choices.
                    if (amigaSetup is not null)
                    {
                        for (int i = 1; i < diskSha1s.Count; i++)
                        {
                            string hash = diskSha1s[i];
                            string source = GamePath(hash);
                            RejectLink(source);
                            if (!File.Exists(source))
                                throw new NesSavepointException(NesSavepointFailure.MissingAmigaDisks);
                            var installed = ReadInstalledGame(source, hash);
                            if (installed.Identity.System != GameSystem.Amiga)
                                throw new EmulatorLoadException("Expected an Amiga disk.");
                            extras.Add(new AmigaWorkingDisk(scratch!, hash, SavePrefix(hash), amigaDisks?[i] ?? installed.Image!, isolated: replay));
                        }
                    }
                    launchPath = Path.Combine(scratch!, "disks.m3u");
                    File.WriteAllLines(launchPath, diskSha1s.Select((hash, i) => $"{hash}.adf|Disk {i + 1}"));
                }
                session = new NesSession(coreLibrary, launchPath, game.Image, savePrefix, saveDirectory,
                    cartridgeCache, ReleasePlayingFile, amigaDisk ? amigaActions : inputOverrides, replay, system, diskWorkingCopy,
                    replayC64Recording: replay && system == GameSystem.C64, amigaProfile: amigaProfile,
                    extraDisks: extras, driveCount: amigaSetup?.Drives ?? disks?.DriveCount ?? 1);
            }
            catch
            {
                DeleteScratch(scratch);
                throw;
            }
            _playing = (session, fileSha1, scratch);
            return session;
        }
    }

    private static byte[] ConvertC64Nib(string coreLibrary, byte[] image, string scratch, string cartridgeCache)
    {
        string conversion = Directory.CreateDirectory(Path.Combine(scratch, "convert")).FullName;
        string input = Path.Combine(conversion, "disk.nib");
        try
        {
            File.WriteAllBytes(input, image);
            using var converter = new NesSession(coreLibrary, input, image, Path.Combine(conversion, "disk"), conversion,
                cartridgeCache, static (_, _) => { }, inputOverrides: null, replay: true, system: GameSystem.C64);
            // VICE writes the G64 during load and removes its TEMP directory on deinit.
            return ReadWritableDisk(Path.Combine(conversion, "TEMP", "disk.g64")) ??
                throw EmulatorLoadException.For(GameSystem.C64, "VICE could not convert this NIB disk to G64.");
        }
        finally { DeleteScratch(conversion); }
    }

    internal static byte[]? ReadWritableDisk(string path)
    {
        try
        {
            RejectLink(path);
            using var file = File.OpenRead(path);
            string extension = Path.GetExtension(path);
            bool amiga = extension == ".adf";
            if (amiga)
                AmigaDisk.Validate(file.Length);
            else if (file.Length <= 0 || file.Length > C64Media.MaxBytes)
                throw new InvalidDataException("The private Commodore 64 disk has an unexpected size.");
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            if (!amiga)
                C64Media.ValidateWritableDisk(bytes, extension);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    /// <summary>
    /// Replay a published recording on the player's own file, up to the picture its playthrough video shows at
    /// <paramref name="videoSeconds"/>. A <see cref="NesSavepointException"/> carries a message for the player.
    /// </summary>
    public async Task<NesSavepoint> CreateSavepointAsync(string coreLibrary, string fileSha1, string recordingId,
        double videoSeconds, IProgress<NesSavepointProgress>? progress = null, CancellationToken cancellationToken = default,
        double? videoFramesPerSecond = null)
    {
        NesRecording? recording;
        try
        {
            recording = await WithCatalogConsentAsync((token, _) => _catalog.GetRecordingAsync(recordingId, token),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or
            InvalidDataException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new NesSavepointException(NesSavepointFailure.Unavailable, error);
        }
        if (recording is null)
            throw new NesSavepointException(NesSavepointFailure.Unavailable);

        try
        {
            if (string.Equals(recording.CoreName, GameSystem.N64.CoreName(), StringComparison.OrdinalIgnoreCase))
            {
                if (recording.Timeline is { } timeline &&
                    (videoFramesPerSecond is not { } videoRate || !double.IsFinite(videoRate) ||
                     Math.Abs(timeline.FramesPerSecond - videoRate) >= 0.01))
                    throw new NesSavepointException(NesSavepointFailure.Unavailable);
                return await CreateLiveSavepointAsync(coreLibrary, fileSha1, recordingId, recording,
                    session => recording.TargetFrame(videoSeconds, session.FramesPerSecond), progress, cancellationToken)
                    .ConfigureAwait(false);
            }
            // A session belongs to the thread that creates it, so the replay opens, runs and closes on one thread.
            return await Task.Factory.StartNew(
                () => Replay(coreLibrary, fileSha1, recording, videoSeconds, videoFramesPerSecond, progress, cancellationToken),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
        }
        catch (AmigaFirmwareException error)
        {
            throw new NesSavepointException(NesSavepointFailure.AmigaFirmware, error);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException)
        {
            throw new NesSavepointException(NesSavepointFailure.Failed, error);
        }
    }

    private Task<NesSavepoint> CreateLiveSavepointAsync(string coreLibrary, string fileSha1, string recordingId,
        NesRecording recording, Func<NesSession, int> targetFrame, IProgress<NesSavepointProgress>? progress,
        CancellationToken cancellationToken)
    {
        var worker = new LiveReplayWorker();
        return worker.Prepare(() =>
        {
            for (int limit = int.MaxValue; ;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var session = OpenReplay(coreLibrary, fileSha1, recording);
                N64ReplayAnchors? anchors = null;
                int start = 0;
                bool restored = false;
                try
                {
                    int target = targetFrame(session);
                    Action<NesRecordingRun> step = run => session.Step(run.Buttons, player1Axes: run.Axes);
                    if (session.SupportsN64ReplayCheckpoints && CartridgeCompression.IsAvailable)
                    {
                        anchors = new N64ReplayAnchors(Path.Combine(_data, "cache", N64ReplayAnchors.CacheDirectory), recordingId, recording,
                            fileSha1, session.CoreHash);
                        start = anchors.Latest(Math.Min(target, limit));
                        if (start > 0)
                            anchors.Restore(session, start);
                        restored = true;
                        step = anchors.Capturing(session, start, target);
                    }
                    var clock = Stopwatch.StartNew();
                    recording.ReplayInputs(target, step, session.PictureSha1,
                        frame => progress?.Report(NesSavepointProgress.At(frame - start, target - start, clock.Elapsed)),
                        cancellationToken, start);
                    cancellationToken.ThrowIfCancellationRequested();
                    return session.HoldLiveFrame(fileSha1, worker);
                }
                catch (Exception error) when (start > 0 &&
                    error is NesSavepointException or IOException or InvalidDataException)
                {
                    // Try an earlier anchor when this one is unusable. When it restored and the recording then stopped
                    // matching, an earlier one would most likely fail at the same check: replay from power-on.
                    session.Dispose();
                    anchors!.Remove(start);
                    limit = restored ? 0 : start - 1;
                }
                catch
                {
                    session.Dispose();
                    throw;
                }
            }
        });
    }

    private NesSavepoint Replay(string coreLibrary, string fileSha1, NesRecording recording, double videoSeconds,
        double? videoFramesPerSecond, IProgress<NesSavepointProgress>? progress, CancellationToken cancellationToken)
    {
        using var session = OpenReplay(coreLibrary, fileSha1, recording);
        if (!session.System.CanReplayAtVideoRate(videoFramesPerSecond))
            throw new NesSavepointException(NesSavepointFailure.Unavailable);
        double rate = session.System == GameSystem.Atari2600
            ? Math.Round(videoFramesPerSecond!.Value) : session.FramesPerSecond;
        int target = recording.TargetFrame(videoSeconds, rate);
        var clock = Stopwatch.StartNew();
        NesSavepoint? savepoint = null;
        ReplayToSavepoints(session, fileSha1, recording, [target], created => savepoint = created,
            frame => progress?.Report(NesSavepointProgress.At(frame, target, clock.Elapsed)), cancellationToken);
        return savepoint!;
    }

    /// <summary>Open a replay in the recorded emulator. Nintendo 64 also requires the recorded core version.</summary>
    internal NesSession OpenReplay(string coreLibrary, string fileSha1, NesRecording recording)
    {
        var session = Open(coreLibrary, fileSha1, ownSaveDirectory: true, replay: true,
            inputOverrides: recording.InputOverrides, amigaSetup: recording.AmigaSetup);
        if (!string.Equals(recording.CoreName, session.CoreName, StringComparison.OrdinalIgnoreCase) ||
            (session.System == GameSystem.N64 && recording.CoreVersion != session.CoreVersion))
        {
            session.Dispose();
            throw new NesSavepointException(NesSavepointFailure.CoreMismatch);
        }
        return session;
    }

    /// <summary>Replay up to the last of the ascending target frames and create a savepoint at each of them.</summary>
    internal static void ReplayToSavepoints(NesSession session, string fileSha1, NesRecording recording, IReadOnlyList<int> targets,
        Action<NesSavepoint> created, Action<int> report, CancellationToken cancellationToken)
    {
        int frame = 0, next = 0;
        (byte[] State, NesButtons Input)? beforeFinalFrame = null;
        void Step(NesRecordingRun run)
        {
            if (frame + 1 == targets[next])
            {
                // bsnes omits transient renderer state. Replaying the final input after loading
                // restores it before the first live input, while the verified target picture is shown.
                // Its state may already read the controller for that final frame.
                if (session.System == GameSystem.Snes)
                    beforeFinalFrame = (session.CaptureState(nextInput: run.Buttons), run.Buttons);
                // PUAE captures its exact state during the target frame.
                session.CaptureExactStateOfNextFrame();
            }
            session.Step(run.Buttons, player1Axes: run.Axes);
            if (++frame == targets[next])
            {
                created(session.CreateSavepoint(fileSha1, beforeFinalFrame, recording, run.Buttons));
                beforeFinalFrame = null;
                next++;
            }
        }
        recording.ReplayInputs(targets[^1], Step, session.PictureSha1, report, cancellationToken);
    }

    private (byte[]? Image, NesIdentity Identity) ReadInstalledGame(string path, string fileSha1)
    {
        using var stream = File.OpenRead(path);
        string extension = LibraryFileInfo(path)?.Extension ?? Path.GetExtension(path);
        if (Path.GetExtension(extension) == OpticalDiscExtension)
            return (null, ReadOpticalDisc(stream, path, fileSha1, GameSystems.ForExtension(extension)));
        if (extension == GameSystems.ArcadeZipExtension)
            return (null, ReadArcadeIdentity(stream, fileSha1));

        string format = GameSystems.WithoutArchiveExtension(extension);
        byte[] image;
        if (Path.GetExtension(extension) == GameSystems.CartridgeArchiveExtension)
        {
            var (decoded, _, memberExtension) = ReadCartridgeArchive(stream);
            if (memberExtension != format && (memberExtension, format) is not ((".bin", ".a26") or (".bin", ".md") or (".gb", ".gbc")))
                throw new InvalidDataException("The cartridge inside the ZIP differs from its stored format.");
            image = decoded;
        }
        else
        {
            int limit = CartridgeIdentification.MaxBytesFor(format);
            if (stream.Length > limit)
                throw new InvalidDataException("The cartridge image exceeds the size limit.");
            image = GC.AllocateUninitializedArray<byte>((int)stream.Length);
            stream.ReadExactly(image);
            if (stream.ReadByte() != -1)
                throw new InvalidDataException("The stored cartridge changed while reading it.");
            if (Path.GetExtension(extension) == CartridgeCompression.Extension)
                image = CartridgeCompression.Decompress(image, limit);
        }
        extension = format;
        if (extension == ".bin")
            CartridgeIdentification.ValidateIdentifiedRawSize(image.Length, extension);
        var identity = CartridgeIdentification.Identify(image, extension);
        if (identity.FileSha1 != fileSha1)
            throw new InvalidDataException("The stored cartridge does not match its library checksum.");
        return (image, identity);
    }

    /// <summary>Resolve stored game info without contacting the catalog.</summary>
    public NesGameDetails? GetCachedGameDetails(NesLibraryGame opened, bool steamDeck)
    {
        lock (_libraryLock)
        lock (_settingsLock)
        {
            try
            {
                if (CatalogConsent is not true || ReadIdentity(opened.FileSha1) is not { } identity)
                    return null;
                var details = ResolveGameDetails(opened, identity, _catalog.GetCached(identity), steamDeck, CancellationToken.None);
                return details is { Catalog: null, Releases.Count: 1, HasExplicitDefault: false } ? null : details;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public Task<NesGameDetails> GetGameDetailsAsync(NesLibraryGame opened, bool steamDeck,
        CancellationToken cancellationToken = default) => GetGameDetailsAsync(opened, steamDeck, null, cancellationToken);

    internal async Task<NesGameDetails> GetGameDetailsAsync(NesLibraryGame opened, bool steamDeck,
        TimeSpan? lookupTimeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (CatalogConsent is not true)
            return NesGameDetails.Local(opened);
        if (ReadLibraryIdentity(opened.FileSha1) is not { } identity)
            return NesGameDetails.Local(opened, NesCatalogState.Unavailable);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (lookupTimeout is { } timeout)
            deadline.CancelAfter(timeout);
        NesCatalog.LookupResult? result;
        try
        {
            result = await LookupCatalogAsync(() => identity, deadline.Token).ConfigureAwait(false);
            if (result is null)
                return NesGameDetails.Local(opened);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            result = new NesCatalog.LookupResult(null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidDataException or JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result = new NesCatalog.LookupResult(null);
        }
        lock (_libraryLock)
        lock (_settingsLock)
        {
            if (CatalogConsent is not true)
                return NesGameDetails.Local(opened);
            if (result.FileNotFound)
                return NesGameDetails.Local(opened, NesCatalogState.NotFound);
            var lookup = result.Lookup is { Game: not null } ? result.Lookup : _catalog.GetCached(identity) ?? result.Lookup;
            return ResolveGameDetails(opened, identity, lookup, steamDeck, cancellationToken)
                ?? NesGameDetails.Local(opened, NesCatalogState.Unavailable, lookup?.File);
        }
    }

    private NesGameDetails? ResolveGameDetails(NesLibraryGame opened, NesIdentity identity, NesCatalogLookup? lookup,
        bool steamDeck, CancellationToken cancellationToken)
    {
        if (lookup is null || CatalogGameId(lookup.File) is null)
            return null;

        var copies = ReadLibrary().Select(game =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (game.FileSha1 == identity.FileSha1)
                return new LibraryCopy(game, identity, lookup.File);
            var other = ReadIdentity(game.FileSha1);
            return new LibraryCopy(game, other, other is null ? null : _catalog.GetCachedMatch(other));
        });
        return ResolveOwnedGame(opened, lookup.File, lookup.Game, copies, steamDeck);
    }

    private NesIdentity? ReadLibraryIdentity(string fileSha1)
    {
        lock (_libraryLock)
            return ReadIdentity(fileSha1);
    }

    private NesIdentity? ReadIdentity(string fileSha1)
    {
        string path = GamePath(fileSha1);
        if (!File.Exists(path))
            return null;
        try
        {
            CheckLibraryDirectory();
            RejectLink(path);
            RejectLink(CatalogSha1Path(fileSha1));
        }
        catch (IOException) { return null; }
        try
        {
            string extension = LibraryFileInfo(path)?.Extension ?? Path.GetExtension(path);
            if (Path.GetExtension(extension) == OpticalDiscExtension)
                return ReadInstalledGame(path, fileSha1).Identity;

            string catalogSha1 = File.ReadAllText(CatalogSha1Path(fileSha1));
            if (IsSha1(catalogSha1))
                return new NesIdentity(fileSha1, catalogSha1)
                {
                    System = GameSystems.ForExtension(extension),
                };
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (Path.GetExtension(path) == OpticalDiscExtension)
                return null;
        }

        try
        {
            var (_, identity) = ReadInstalledGame(path, fileSha1);
            CacheCatalogSha1(identity, overwrite: true);
            return identity;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void CacheCatalogSha1(NesIdentity identity, bool overwrite)
        => CacheCatalogIdentity(identity.FileSha1, identity.CatalogSha1, overwrite);

    private void CacheCatalogIdentity(string fileSha1, string content, bool overwrite)
    {
        try
        {
            AtomicFile.Write(CatalogSha1Path(fileSha1), Encoding.UTF8.GetBytes(content), overwrite);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The sidecar can be rebuilt from the game file.
        }
    }

    public void SetDefaultRelease(string gameId, string fileSha1)
    {
        lock (_libraryLock)
        {
            if (!File.Exists(GamePath(fileSha1)))
                throw new LibraryFileMissingException();
            AtomicFile.Write(DefaultReleasePath(gameId), Encoding.UTF8.GetBytes(fileSha1));
        }
    }

    private string? ReadDefaultRelease(string gameId)
    {
        try { return File.ReadAllText(DefaultReleasePath(gameId)); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private string DefaultReleaseDirectory => Path.Combine(_data, "config", "default-releases");
    private string DefaultReleasePath(string gameId) => Path.Combine(DefaultReleaseDirectory,
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(gameId))));

    /// <summary>Null until the player answers whether to use the catalog.</summary>
    public bool? CatalogConsent => ReadSettings().CatalogConsent;

    /// <summary>Parts shipped with Arcadary, with their licence texts. The client passes the engine's own notice.</summary>
    public IReadOnlyList<LauncherLicence> GetLicences(string engineVersion, string engineNotice) =>
        LauncherLicences.Load(engineVersion, engineNotice);

    public bool ShareAnonymousUsageData
    {
        get => ReadSettings().ShareAnonymousUsageData;
        set
        {
            lock (_settingsLock)
                WriteSettings(ReadSettings() with { ShareAnonymousUsageData = value });
        }
    }

    public bool StartAddGamesAutomatically
    {
        get => ReadSettings().StartAddGamesAutomatically;
        set
        {
            lock (_settingsLock)
                WriteSettings(ReadSettings() with { StartAddGamesAutomatically = value });
        }
    }

    private Settings ReadSettings()
    {
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(SettingsPath)) ?? new Settings();
        }
        catch (FileNotFoundException) { return new Settings(); }
        catch (DirectoryNotFoundException) { return new Settings(); }
        catch (JsonException) { return new Settings(); }
    }

    private void WriteSettings(Settings settings) =>
        AtomicFile.Write(SettingsPath, JsonSerializer.SerializeToUtf8Bytes(settings));

    public async Task SetCatalogConsentAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task? stopped = null;
        lock (_settingsLock)
        {
            // Stop lookups before saving, so an opt-out holds for this session even if the save fails.
            if (!enabled)
                stopped = _consentLifetime.CancelAsync();
            WriteSettings(ReadSettings() with { CatalogConsent = enabled });
            if (enabled && _consentLifetime.IsCancellationRequested)
                _consentLifetime = new CancellationTokenSource();
        }
        if (stopped is not null)
            await stopped.ConfigureAwait(false);
    }

    /// <summary>Return stored catalog details without contacting the service, if the player opted in.</summary>
    public NesCatalogLookup? GetCachedGame(NesIdentity identity)
    {
        lock (_settingsLock)
            return CatalogConsent is true ? _catalog.GetCached(identity) : null;
    }

    public NesCatalogLookup? GetCachedGame(string fileSha1)
    {
        lock (_settingsLock)
            return CatalogConsent is true ? _catalog.GetCached(ReadInstalledGame(GamePath(fileSha1), fileSha1).Identity) : null;
    }

    public NesGamePage? GetCachedRankedGame(string gameId)
    {
        lock (_settingsLock)
            return CatalogConsent is true && AllTimeRanking.Find(gameId) is not null
                ? _catalog.GetCachedGamePage(gameId) : null;
    }

    public async Task<NesGamePage?> LookupRankedGameAsync(string gameId, CancellationToken cancellationToken = default)
    {
        if (AllTimeRanking.Find(gameId) is null)
            return null;

        var result = await WithCatalogConsentAsync(async (token, _) =>
            new RankedGameLookup((await _catalog.RefreshGameAsync(gameId, token).ConfigureAwait(false)).Game),
            cancellationToken).ConfigureAwait(false);
        return result?.Game;
    }

    private sealed record RankedGameLookup(NesGamePage? Game);

    public async Task<NesCatalogLookup?> LookupAsync(NesIdentity identity, CancellationToken cancellationToken = default) =>
        (await LookupCatalogAsync(() => identity, cancellationToken).ConfigureAwait(false))?.Lookup;

    public async Task<NesCatalogLookup?> LookupAsync(string fileSha1, CancellationToken cancellationToken = default) =>
        (await LookupCatalogAsync(() => ReadInstalledGame(GamePath(fileSha1), fileSha1).Identity, cancellationToken)
            .ConfigureAwait(false))?.Lookup;

    private Task<NesCatalog.LookupResult?> LookupCatalogAsync(Func<NesIdentity> readIdentity, CancellationToken cancellationToken) =>
        WithCatalogConsentAsync<NesCatalog.LookupResult>(async (token, consent) =>
        {
            var identity = readIdentity();
            await _catalogGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                // The gate can release before cancellation reaches the queued request's linked token.
                consent.ThrowIfCancellationRequested();
                token.ThrowIfCancellationRequested();
                return await _catalog.FindAsync(identity, token).ConfigureAwait(false);
            }
            finally { _catalogGate.Release(); }
        }, cancellationToken);

    /// <summary>Return an already stored screenshot without contacting the catalog.</summary>
    public string? GetCachedScreenshotPath(string url)
    {
        lock (_settingsLock)
            return CatalogConsent is true && new DirectoryInfo(_data).LinkTarget is null
                ? _catalog.GetCachedScreenshotPath(url) : null;
    }

    /// <summary>Get a local copy of a PNG screenshot once the player has opted in.</summary>
    public Task<string?> GetScreenshotPathAsync(string url, CancellationToken cancellationToken = default) =>
        WithCatalogConsentAsync((token, _) => _catalog.GetScreenshotPathAsync(url, token), cancellationToken);

    /// <summary>Get a local copy of immutable catalog media once the player has opted in.</summary>
    public Task<string?> GetMediaPathAsync(string url, CancellationToken cancellationToken = default) =>
        WithCatalogConsentAsync((token, _) => _catalog.GetMediaPathAsync(url, token), cancellationToken);

    public PlaythroughPlayer OpenPlaythrough(string dav1dPath, NesPlaythrough playthrough) =>
        new(dav1dPath, playthrough.Chapters.Select(chapter => new NesCatalogChapter(chapter.Start, chapter.Title, chapter.Url)).ToArray(),
            async (index, token) =>
            {
                var media = await WithCatalogConsentAsync(
                    (request, _) => _catalog.AcquireMediaAsync(playthrough.Chapters[index].Url, request), token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Catalog access is disabled.");
                return (media.Path, media);
            });

    internal string? GetCachedPictureByKey(string? key)
    {
        lock (_settingsLock)
            return CatalogConsent is true && new DirectoryInfo(_data).LinkTarget is null
                ? _catalog.GetCachedPictureByKey(key) : null;
    }

    private async Task<T?> WithCatalogConsentAsync<T>(Func<CancellationToken, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken) where T : class?
    {
        using var request = BeginCatalogOperation(cancellationToken, out var consent);
        if (request is null)
            return null;

        var token = request.Token;
        try
        {
            consent.ThrowIfCancellationRequested();
            var result = await operation(token, consent).ConfigureAwait(false);
            if (consent.IsCancellationRequested || token.IsCancellationRequested)
            {
                (result as IDisposable)?.Dispose();
                consent.ThrowIfCancellationRequested();
                token.ThrowIfCancellationRequested();
            }
            return result;
        }
        catch (OperationCanceledException) when (consent.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private CancellationTokenSource? BeginCatalogOperation(CancellationToken cancellationToken, out CancellationToken consent)
    {
        lock (_settingsLock)
        {
            consent = _consentLifetime.Token;
            if (consent.IsCancellationRequested || CatalogConsent is not true)
                return null;
            return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, consent);
        }
    }

    private string SettingsPath => Path.Combine(_data, "settings.json");
    private string PlayHistoryPath(string sha1) => Path.Combine(_data, "played", ValidateSha1(sha1));
    private string LibraryDirectory => Path.Combine(_data, "library");
    private string GamePath(string sha1, string extension) => Path.Combine(LibraryDirectory, ValidateSha1(sha1) + extension);

    private string GamePath(string sha1) => GamePath(sha1, StoredCartridgeExtension(sha1) ?? ".nes");

    private string? StoredCartridgeExtension(string sha1)
    {
        foreach (string extension in GameSystems.LibraryFileExtensions)
        {
            string path = GamePath(sha1, extension);
            if (File.Exists(path))
                return extension;
        }
        return null;
    }
    private string CatalogSha1Path(string sha1) => Path.Combine(LibraryDirectory, ValidateSha1(sha1) + ".catalog-sha1");

    internal static bool IsSha1(string? value) => value?.Length == 40 &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static string ValidateSha1(string sha1)
    {
        if (!IsSha1(sha1))
            throw new ArgumentException("Expected a lowercase SHA-1 checksum.", nameof(sha1));
        return sha1;
    }

    public void Dispose()
    {
        lock (_settingsLock)
            _consentLifetime.Cancel();
        _catalog.Dispose();
    }

    private sealed record Settings(bool? CatalogConsent = null, bool StartAddGamesAutomatically = false,
        bool ShareAnonymousUsageData = false,
        HashSet<string>? FavoriteGames = null, bool CompressGameFiles = false, CompressionCheckpoint? Compression = null);
}

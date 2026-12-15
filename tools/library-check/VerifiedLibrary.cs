using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Arcadary.Core;

namespace Arcadary.LibraryCheck;

internal enum Outcome { Pass, Fail, MissingEvidence, NotApplicable }

internal sealed record CheckResult(string System, string Game, string Sha1, string Route, string? Release, string Check,
    Outcome Outcome, string Detail, string? Rerun = null);

internal sealed record LibraryCheckOptions(string Library, string Cores, string? System = null, string? Game = null,
    string? Release = null, string? Route = null, int? Chapter = null);

/// <summary>
/// Checks every filed release of a read-only Verified library with the launcher's own identification, libretro host
/// and savepoints: identity, replay from power-on against the sealed pictures, and Play from here at chapter boundaries.
/// </summary>
internal static partial class VerifiedLibrary
{
    internal const string Identity = "identity", Replay = "replay", PlayFromHere = "play-from-here", MainRoute = "main";

    // The systems whose recordings the library check can replay.
    private static readonly GameSystem[] Replayable =
        [GameSystem.Nes, GameSystem.Snes, GameSystem.GameBoy, GameSystem.Atari2600, GameSystem.Atari7800, GameSystem.C64, GameSystem.Amiga];

    private sealed record Case(LibraryCheckOptions Options, string SystemName, GameSystem System, string Game, string Sha1,
        string Route, string Folder, string? Release, NesIdentity? Identity);

    private sealed class MissingEvidenceException(string message) : Exception(message);

    internal static LibraryReport Run(LibraryCheckOptions options)
    {
        string verified = Path.Combine(options.Library, "Verified");
        if (!Directory.Exists(verified))
            verified = options.Library;
        var results = new List<CheckResult>();
        var skipped = new SortedSet<string>(StringComparer.Ordinal);
        var cores = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var data = Directory.CreateTempSubdirectory("arcadary-library-check-");
        try
        {
            using var core = new NesCore(data.FullName);
            foreach (string systemFolder in Folders(verified))
            {
                string systemName = Path.GetFileName(systemFolder);
                if (options.System is { } wanted && !SameSystem(wanted, systemName))
                    continue;
                if (SystemFor(systemName) is not { } system)
                {
                    skipped.Add(systemName);
                    continue;
                }
                foreach (string gameFolder in Folders(systemFolder).SelectMany(letter => Folders(letter)))
                    if (options.Game is null || Path.GetFileName(gameFolder).Contains(options.Game, StringComparison.OrdinalIgnoreCase))
                        results.AddRange(CheckGame(core, options, systemName, system, gameFolder, cores));
            }
        }
        finally { data.Delete(recursive: true); }
        if (results.Count == 0 || (options.Route is not null || options.Chapter is not null) &&
            !results.Any(result => result.Check == Replay))
            results.Add(new CheckResult(options.System ?? "", options.Game ?? "", options.Release ?? "",
                options.Route ?? MainRoute, null, "discovery", Outcome.MissingEvidence,
                "No supported releases or recordings match this selection."));
        return new LibraryReport(options.Library, cores, results, [.. skipped]);
    }

    private static IEnumerable<string> Folders(string path) => Directory.EnumerateDirectories(path)
        .Where(folder => Path.GetFileName(folder) is not ['_' or '.', ..]).Order(StringComparer.Ordinal);

    private static string Normalize(string name) => new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    internal static GameSystem? SystemFor(string name)
    {
        foreach (var system in Replayable)
            if (Normalize(name) == Normalize(system.Key()) || Normalize(name) == Normalize(system.Label()))
                return system;
        return null;
    }

    private static bool SameSystem(string wanted, string folder) =>
        Normalize(wanted) == Normalize(folder) || SystemFor(wanted) is { } system && SystemFor(folder) == system;

    internal static string CoreFile(GameSystem system) => system switch
    {
        GameSystem.Snes => "bsnes",
        GameSystem.GameBoy => "sameboy",
        GameSystem.Atari2600 => "tia",
        GameSystem.Atari7800 => "prosystem",
        GameSystem.C64 => "vice_x64sc",
        GameSystem.Amiga => "puae",
        _ => "mesen",
    } + (OperatingSystem.IsMacOS() ? "_libretro.dylib" : "_libretro.so");

    // The playthrough tools name an SNES release by its SHA-1 without a copier header, the launcher's catalog SHA-1.
    private static string[] Sha1s(NesIdentity identity) =>
        identity.System == GameSystem.Snes ? [identity.FileSha1, identity.CatalogSha1] : [identity.FileSha1];

    [GeneratedRegex(@"\(([0-9a-f]{6})\)\.[^.()]+(?:\.zip)?$")]
    private static partial Regex ReleaseTag();

    private static List<CheckResult> CheckGame(NesCore core, LibraryCheckOptions options, string systemName, GameSystem system,
        string gameFolder, IDictionary<string, string> cores)
    {
        string game = Path.GetFileName(gameFolder);
        var results = new List<CheckResult>();
        var releases = new List<(string File, NesIdentity Identity)>();
        foreach (string file in Directory.EnumerateFiles(gameFolder).Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(file);
            if (name.StartsWith('.'))
                continue;
            var (identity, result) = Identify(core, systemName, system, game, file);
            if (identity is not null)
                releases.Add((name, identity));
            if (options.Release is not { } wanted ||
                identity is not null && Sha1s(identity).Any(sha1 => sha1.StartsWith(wanted, StringComparison.Ordinal)))
                results.Add(result);
        }

        string playthroughs = Path.Combine(gameFolder, "_playthroughs");
        if (!Directory.Exists(playthroughs))
            return results;
        var localFiles = releases.Select(candidate => candidate.Identity.FileSha1).ToHashSet(StringComparer.Ordinal);
        foreach (string folder in Directory.EnumerateDirectories(playthroughs).Order(StringComparer.Ordinal))
        {
            string sha1 = Path.GetFileName(folder);
            if (!NesCore.IsSha1(sha1) || options.Release is { } wanted && !sha1.StartsWith(wanted, StringComparison.Ordinal))
                continue;
            var release = releases.FirstOrDefault(candidate => Sha1s(candidate.Identity).Contains(sha1));
            var routes = new List<(string Name, string Folder)> { (MainRoute, folder) };
            string routesFolder = Path.Combine(folder, "routes");
            if (Directory.Exists(routesFolder))
                routes.AddRange(Directory.EnumerateDirectories(routesFolder).Order(StringComparer.Ordinal)
                    .Select(routeFolder => (Path.GetFileName(routeFolder), routeFolder)));
            foreach (var route in routes.Where(candidate => options.Route is null || options.Route == candidate.Name))
                results.AddRange(CheckRecording(core, new Case(options, systemName, system, game, sha1, route.Name, route.Folder,
                    release.File, release.Identity), cores, localFiles));
        }
        return results;
    }

    private static (NesIdentity? Identity, CheckResult Result) Identify(NesCore core, string systemName, GameSystem system,
        string game, string path)
    {
        string name = Path.GetFileName(path);
        CheckResult Result(string sha1, Outcome outcome, string detail) =>
            new(systemName, game, sha1, MainRoute, name, Identity, outcome, detail);
        NesIdentity identity;
        try
        {
            using var stream = File.OpenRead(path);
            identity = core.Import(stream, name);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return (null, Result("", Outcome.Fail, $"The launcher does not accept this file: {error.Message}"));
        }
        if (identity.System != system)
            return (null, Result(identity.FileSha1, Outcome.Fail,
                $"The launcher identifies a {identity.System.Label()} game, not {system.Label()}."));
        var tag = ReleaseTag().Match(name);
        if (!tag.Success || !Sha1s(identity).Any(sha1 => sha1.StartsWith(tag.Groups[1].Value, StringComparison.Ordinal)))
            return (identity, Result(identity.FileSha1, Outcome.Fail,
                $"The file name's SHA-1 tag differs from the launcher's SHA-1 {string.Join(" or ", Sha1s(identity))}."));
        return (identity, Result(identity.FileSha1, Outcome.Pass, $"SHA-1 {string.Join(" or ", Sha1s(identity))}."));
    }

    private static CheckResult[] CheckRecording(NesCore core, Case c, IDictionary<string, string> cores, IReadOnlySet<string> localFiles)
    {
        CheckResult Result(string check, Outcome outcome, string detail, int? chapter = null) =>
            new(c.SystemName, c.Game, c.Sha1, c.Route, c.Release, check, outcome, detail,
                outcome == Outcome.Fail ? RerunCommand(c, chapter) : null);
        bool supportsSavepoints = c.System != GameSystem.C64;
        bool amigaHandoff = c.System == GameSystem.Amiga;
        CheckResult PlayFromHereResult(Outcome outcome, string detail) => supportsSavepoints
            ? Result(PlayFromHere, outcome, detail)
            : Result(PlayFromHere, Outcome.NotApplicable, "The launcher offers no Play from here for Commodore 64 yet.");
        CheckResult[] Both(Outcome outcome, string detail) =>
            [Result(Replay, outcome, detail), PlayFromHereResult(outcome, detail)];

        string path = Path.Combine(c.Folder, "public", "recording.json");
        if (!File.Exists(path))
            return Both(Outcome.MissingEvidence, "public/recording.json is missing.");
        if (c.Identity is null)
            return [Result(Identity, Outcome.Fail, "No release file with this SHA-1 is filed in the game folder."),
                .. Both(Outcome.NotApplicable, "The release file is required for playback.")];

        NesRecording recording;
        string[] titles;
        try { (recording, titles) = ReadRecording(c, path); }
        catch (MissingEvidenceException missing) { return Both(Outcome.MissingEvidence, missing.Message); }
        catch (NotSupportedException unsupported) { return Both(Outcome.NotApplicable, unsupported.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            return Both(Outcome.Fail, $"The recording is malformed: {error.Message}");
        }

        if (recording.AmigaSetup is { Kickstart: { } kickstart, DiskSha1s: { } disks })
        {
            if (disks.FirstOrDefault(sha1 => !localFiles.Contains(sha1)) is { } missingDisk)
                return Both(Outcome.MissingEvidence, $"The recording's Amiga disk {missingDisk} is missing from this game folder.");
            try { ImportAmigaFirmware(core, c.Options.Library, kickstart); }
            catch (MissingEvidenceException missing) { return Both(Outcome.MissingEvidence, missing.Message); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return Both(Outcome.Fail, $"Stage firmware: {error.Message}");
            }
        }

        string corePath = Path.Combine(c.Options.Cores, CoreFile(c.System));
        if (!File.Exists(corePath))
            return Both(Outcome.Fail, $"Stage core: {CoreFile(c.System)} is missing from {c.Options.Cores}.");
        if (!cores.ContainsKey(c.System.Key()))
            cores[c.System.Key()] = $"{CoreFile(c.System)} sha256 {Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(corePath)))}";

        var marks = recording.Checkpoints;
        int[] boundaries = Enumerable.Range(0, marks.Length - 1)
            .Where(index => marks[index].Frame >= Math.Max(1, recording.VideoStart) && (c.Options.Chapter is null || c.Options.Chapter == index + 1))
            .ToArray();
        int[] targets = boundaries.SelectMany(index => new[] { marks[index].Frame, marks[index + 1].Frame })
            .Append(recording.Frames).Distinct().Order().ToArray();
        string fileSha1 = c.Identity.FileSha1;
        var savepoints = new Dictionary<int, NesSavepoint>();
        try
        {
            using var session = core.OpenReplay(corePath, fileSha1, recording);
            if (supportsSavepoints && !amigaHandoff)
            {
                int created = 0;
                NesCore.ReplayToSavepoints(session, fileSha1, recording, targets,
                    savepoint => savepoints[targets[created++]] = savepoint, _ => { }, CancellationToken.None);
            }
            else
                recording.Replay(recording.Frames, buttons => session.Step(buttons), session.PictureSha1, _ => { }, CancellationToken.None);
        }
        catch (NesSavepointException error) when (error.InnerException is NesRecordingMismatch mismatch)
        {
            var mark = marks[mismatch.Checkpoint];
            int chapter = mismatch.Checkpoint + 1;
            return
            [
                Result(Replay, Outcome.Fail, $"Chapter {chapter} ({titles[mismatch.Checkpoint]}) ends on frame {mark.Frame} with picture " +
                    $"SHA-1 {Convert.ToHexStringLower(mismatch.Actual)}, expected {Convert.ToHexStringLower(mark.PictureSha1)}."),
                PlayFromHereResult(Outcome.Fail, $"Not checked: the replay from power-on fails at chapter {chapter}."),
            ];
        }
        catch (NesSavepointException error) when (error.Failure == NesSavepointFailure.CoreMismatch)
        {
            return Both(Outcome.Fail, $"Stage core: the launcher refuses a recording made with {recording.CoreName} for {c.System.Label()}.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return Both(Outcome.Fail, $"Stage emulator: {error.Message}");
        }
        var replayed = Result(Replay, Outcome.Pass, $"{marks.Length} chapter pictures match over {recording.Frames} frames.");
        // The service takes no C64 recordings, so the launcher offers no Play from here for C64 yet.
        if (!supportsSavepoints)
            return [replayed, PlayFromHereResult(Outcome.NotApplicable, "")];
        if (boundaries.Length == 0)
            return [replayed, c.Options.Chapter is null
                ? Result(PlayFromHere, Outcome.NotApplicable, "No chapter boundary at or after the video start has a later chapter.")
                : Result(PlayFromHere, Outcome.MissingEvidence, $"Chapter {c.Options.Chapter} has no eligible savepoint.")];

        foreach (int index in boundaries)
        {
            int from = marks[index].Frame, to = marks[index + 1].Frame;
            string resumed = $"Resumed at the end of chapter {index + 1} ({titles[index]}, frame {from})";
            byte[] expected = amigaHandoff ? marks[index + 1].PictureSha1 : SHA1.HashData(savepoints[to].Picture.Rgba.Span);
            byte[] actual;
            try
            {
                using var prepared = amigaHandoff
                    ? core.CreateAmigaSavepointAsync(corePath, fileSha1, recording, from, CancellationToken.None).GetAwaiter().GetResult()
                    : null;
                using var session = core.Start(corePath, fileSha1, prepared ?? savepoints[from]);
                NesFrame frame = default;
                foreach (var buttons in Buttons(recording, from, to))
                    frame = session.Step(buttons);
                actual = amigaHandoff ? session.PictureSha1() : SHA1.HashData(frame.Rgba.Span);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return [replayed, Result(PlayFromHere, Outcome.Fail, $"Stage savepoint: {resumed}: {error.Message}", index + 1)];
            }
            if (!actual.AsSpan().SequenceEqual(expected))
                return
                [
                    replayed,
                    Result(PlayFromHere, Outcome.Fail, $"{resumed}. At the end of chapter {index + 2} ({titles[index + 1]}, frame {to}) " +
                        $"the picture differs from continuous playback: {(amigaHandoff ? "picture" : "RGBA")} SHA-1 {Convert.ToHexStringLower(actual)}, " +
                        $"expected {Convert.ToHexStringLower(expected)}.", index + 1),
                ];
            savepoints.Remove(from);
        }
        return [replayed, Result(PlayFromHere, Outcome.Pass,
            $"Savepoints at {boundaries.Length} chapter boundaries match continuous playback at the next chapter end.")];
    }

    /// <summary>Convert a sealed library recording into the document the service publishes, and parse it as the launcher does.</summary>
    private static (NesRecording Recording, string[] Titles) ReadRecording(Case c, string path)
    {
        var root = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject() ?? throw new InvalidDataException("It is not a JSON object.");
        if ((string?)root["gameSha1"] is { } named && named != c.Sha1)
            throw new InvalidDataException($"It names gameSha1 {named}.");
        var options = root["options"]?.AsObject();
        JsonObject? overrides = c.System == GameSystem.C64 ? C64Overrides(root, options) : null;
        JsonObject? amiga = null;
        if (c.System == GameSystem.Amiga)
            (amiga, overrides) = AmigaSetup(root, options, c.Sha1);
        bool launcherOptions = overrides is not null || amiga is not null || options is null || options.Count == 0 ||
            c.System == GameSystem.GameBoy && options.Count == 1 && (string?)options["sameboy_model"] == "Game Boy";
        if (!launcherOptions)
            throw new NotSupportedException($"It sets core options {options!.ToJsonString()}, which the launcher does not apply.");

        var inputs = new JsonArray();
        var checkpoints = new JsonArray();
        var titles = new List<string>();
        int frame = 0;
        foreach (var chapter in root["chapters"]?.AsArray() ?? throw new InvalidDataException("It has no chapters."))
        {
            string title = (string?)chapter?["title"] ?? $"Chapter {titles.Count + 1}";
            string picture = (string?)chapter?["pictureSha1"] ??
                throw new MissingEvidenceException($"Chapter {titles.Count + 1} ({title}) has no pictureSha1: the recording is not sealed.");
            foreach (var run in chapter!["runs"]?.AsArray() ?? new JsonArray())
            {
                if (run is not JsonArray { Count: 2 } pair || pair[0] is not JsonValue buttonsValue ||
                    pair[1] is not JsonValue countValue || !buttonsValue.TryGetValue(out int buttons) ||
                    !countValue.TryGetValue(out int count))
                    throw new InvalidDataException($"Chapter {titles.Count + 1} ({title}) contains an invalid input run.");
                inputs.Add(new JsonArray(buttons, count));
                frame = checked(frame + count);
            }
            checkpoints.Add(new JsonObject { ["frame"] = frame, ["picture_sha1"] = picture });
            titles.Add(title);
        }
        int videoStart = (int?)root["videoStart"] ?? throw new InvalidDataException("It has no videoStart.");
        string manifest = Path.Combine(c.Folder, "manifest.json");
        if (File.Exists(manifest) && JsonNode.Parse(File.ReadAllBytes(manifest)) is JsonObject expected &&
            ((string?)expected["gameSha1"] is { } manifestSha1 && manifestSha1 != c.Sha1 ||
             (int?)expected["videoStart"] is { } manifestStart && manifestStart != videoStart))
            throw new InvalidDataException("manifest.json names a different gameSha1 or videoStart.");

        const string id = "library";
        var document = new JsonObject
        {
            ["id"] = id,
            ["core"] = new JsonObject { ["name"] = (string?)root["coreName"], ["version"] = (string?)root["coreVersion"] ?? "unknown" },
            ["video_start"] = videoStart,
            ["frames"] = frame,
            ["inputs"] = inputs,
            ["checkpoints"] = checkpoints,
        };
        if (overrides is not null)
            document["input_overrides"] = overrides;
        if (amiga is not null)
            document["amiga_setup"] = amiga;
        return (NesRecording.Parse(Encoding.UTF8.GetBytes(document.ToJsonString()), id), [.. titles]);
    }

    /// <summary>
    /// The launcher's Amiga setup and button actions for the recording's PUAE options, disk set and button actions. The drive count follows
    /// puae_floppy_multidrive, as the launcher's live play does: every disk up to four in its own drive, or one drive.
    /// </summary>
    internal static (JsonObject Setup, JsonObject Actions) AmigaSetup(JsonObject root, JsonObject? options, string bootSha1)
    {
        var model = (string?)options?["puae_model"];
        var firmware = (string?)options?["puae_kickstart"];
        string kickstart = (model, firmware) switch
        {
            (null, null) or ("A500", "kick34005.A500") => AmigaDisk.A500Kickstart13Id,
            ("A500PLUS", "kick37175.A500") => AmigaDisk.A500PlusKickstart204Id,
            ("A1200OG", "kick40068.A1200") => AmigaDisk.A1200Kickstart31Id,
            _ => throw new NotSupportedException("The recording uses an unsupported Amiga model and Kickstart pair."),
        };
        var hashes = new JsonArray(bootSha1);
        foreach (var disk in root["disks"]?.AsArray() ?? [])
            hashes.Add((string?)disk?["sha1"]);
        if (hashes.Count > 20)
            throw new NotSupportedException("Amiga releases have at most 20 disks.");
        if (root["startKey"] is not null || root["selectKey"] is not null)
            throw new NotSupportedException("The recording uses a separate keyboard Start or Select action.");
        int drives = ((string?)options?["puae_floppy_multidrive"] ?? (hashes.Count == 1 ? "disabled" : null)) switch
        {
            "enabled" => Math.Min(hashes.Count, 4),
            "disabled" => 1,
            var other => throw new NotSupportedException($"It sets puae_floppy_multidrive={other ?? "nothing"}, which the launcher does not apply."),
        };

        var defaults = AmigaDisk.CoreOptions(AmigaDisk.ProfileFor(kickstart), drives)
            .ToDictionary(option => option.Key, option => option.Value);
        foreach (var (key, value) in options ?? [])
        {
            string? text = (string?)value;
            if (key != "puae_floppy_multidrive" && (!defaults.TryGetValue(key, out string? expected) || expected != text))
                throw new NotSupportedException($"It sets the core option {key}={text}, which the launcher does not apply.");
        }
        var actions = new JsonObject();
        foreach (var (button, value) in root["buttonActions"]?.AsObject() ?? [])
        {
            string? action = (string?)value;
            if (action is null || !AmigaBindings.IsAction(button, action))
                throw new NotSupportedException($"Its {button} button action {action} has no launcher setting.");
            actions[button + "_action"] = action;
        }
        return (new JsonObject { ["kickstart"] = kickstart, ["disk_sha1s"] = hashes, ["drive_count"] = drives }, actions);
    }

    private static void ImportAmigaFirmware(NesCore core, string library, string kickstart)
    {
        string verified = Directory.Exists(Path.Combine(library, "Verified")) ? Path.Combine(library, "Verified") : library;
        string name = AmigaDisk.ProfileFor(kickstart).RomFileName;
        string path = Path.Combine(verified, "_firmware", "Amiga", name);
        if (!File.Exists(path))
            throw new MissingEvidenceException($"Place the recording's Kickstart ROM at _firmware/Amiga/{name} under Verified.");
        using var stream = File.OpenRead(path);
        if (!AmigaFirmware.IsRomSize(stream.Length))
            throw new InvalidDataException($"The Amiga Kickstart ROM {name} has an invalid size.");
        byte[] image = new byte[stream.Length];
        stream.ReadExactly(image);
        if (AmigaFirmware.Identify(image) is not { } rom || rom.FileName != name)
            throw new InvalidDataException($"The Amiga Kickstart ROM {name} does not match the recording's profile.");
        core.ImportAmigaFirmware([new AmigaFirmware.Upload(rom, image)]);
    }

    /// <summary>
    /// The launcher's C64 input overrides for the recording's VICE options, Start and Select keys and button actions. The playthrough tools default to
    /// joystick port 2 and a PAL C64, as the launcher does.
    /// </summary>
    internal static JsonObject C64Overrides(JsonObject root, JsonObject? options)
    {
        var overrides = new JsonObject();
        var defaults = C64LaunchSettings.From(null).CoreOptions("", replay: true);
        foreach (var (key, value) in options ?? [])
        {
            string? text = (string?)value;
            switch (key, text)
            {
                case ("vice_joyport", "1"): overrides["joystick_port"] = "port_1"; break;
                case ("vice_joyport", "2"): overrides["joystick_port"] = "port_2"; break;
                case ("vice_c64_model", "C64 NTSC"): overrides["video_standard"] = "ntsc"; break;
                case ("vice_c64_model", "C64 PAL"): overrides["video_standard"] = "pal"; break;
                case ("vice_drive_true_emulation", "enabled"): overrides["true_drive_emulation"] = "enabled"; break;
                default:
                    if (!defaults.TryGetValue(key, out string? expected) || expected != text)
                        throw new NotSupportedException($"It sets the core option {key}={text}, which the launcher does not apply.");
                    break;
            }
        }
        foreach (var (field, setting) in new[] { ("startKey", "start_key"), ("selectKey", "select_key") })
            if ((string?)root[field] is { } key)
                overrides[setting] = key.ToLowerInvariant() switch
                {
                    "space" or "return" or "f1" or "f2" or "f3" or "f4" or "f5" or "f6" or "f7" or "f8" => key.ToLowerInvariant(),
                    _ => throw new NotSupportedException($"Its {field} {key} has no launcher setting."),
                };
        foreach (var (button, value) in root["buttonActions"]?.AsObject() ?? [])
        {
            string? action = (string?)value;
            if (action is null || !C64Bindings.IsAction(button, action))
                throw new NotSupportedException($"Its {button} button action {action} has no launcher setting.");
            overrides[button + "_action"] = action;
        }
        return overrides;
    }

    /// <summary>The recorded buttons of the frames after <paramref name="after"/> through <paramref name="through"/>.</summary>
    private static IEnumerable<NesButtons> Buttons(NesRecording recording, int after, int through)
    {
        int end = 0;
        foreach (var run in recording.Inputs)
        {
            int start = end;
            end += run.Frames;
            for (int frame = Math.Max(start, after) + 1; frame <= Math.Min(end, through); frame++)
                yield return run.Buttons;
            if (end >= through)
                yield break;
        }
    }

    private static string RerunCommand(Case c, int? chapter) =>
        $"mise run test:library -- --library {Quote(c.Options.Library)} --system {Quote(c.SystemName)} --game {Quote(c.Game)} " +
        $"--release {c.Sha1} --route {Quote(c.Route)}" + (chapter is { } number ? $" --chapter {number}" : "");

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

// Only one NES session can be open in the process at a time.
[Collection("NES sessions")]
public sealed class NesCoreTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("arcadary-nes-tests-").FullName;

    [Fact]
    public void ReportsDiskUsageForEveryInstalledRelease()
    {
        string data = Path.Combine(_data, "app");
        using var core = new NesCore(data);
        var empty = core.GetDiskUsage();
        Assert.Empty(empty.GameFiles);
        Assert.Equal(0, empty.TotalBytes);
        Assert.True(empty.AvailableFreeSpaceBytes > 0);

        string first = new string('a', 40);
        Write($"library/{first}.nes", 1);
        Write($"library/{new string('b', 40)}.nes", 2);
        Write($"library/{new string('c', 40)}.a78", 3);
        Write($"library/{new string('d', 40)}.bin", 4);
        Write($"library/{new string('e', 40)}.a26", 5);
        Write($"library/{first}.nes.title", 6);
        Write($"saves/{first}.srm", 7);
        Write($"saves/{first}.state", 8);
        Write($"saves/mesen/{first}.eeprom128", 9);
        Write("cache/videos/chapter.webm", 10);
        Write("cache/media/cover.png", 11);
        Write("cache/documents/game.cache", 12);
        Write("cache/recordings/replay.json", 13);
        Write($"cache/game-files/{first}", 14);
        Write("config/default-releases/game", 15);
        Write("cache/savepoint/session/scratch", 16);
        Write("settings.json", 17);
        Write("cache/replay-anchors/position.anchor", 18);

        var usage = core.GetDiskUsage();
        Assert.Equal(new[]
        {
            new GameSystemDiskUsage(GameSystem.Nes, 2, 3),
            new GameSystemDiskUsage(GameSystem.Atari7800, 2, 7),
            new GameSystemDiskUsage(GameSystem.Atari2600, 1, 5),
        }, usage.GameFiles);
        Assert.Equal(16, usage.SavesBytes);
        Assert.Equal(8, usage.ResumeStatesBytes);
        Assert.Equal(10, usage.PlaythroughVideosBytes);
        Assert.Equal(11, usage.PicturesBytes);
        Assert.Equal(57, usage.GameInfoBytes);
        Assert.Equal(500_000_000, usage.MediaCacheLimitBytes);
        Assert.True(usage.AvailableFreeSpaceBytes > 0);
        Assert.Equal(117, usage.TotalBytes);

        void Write(string relativePath, int bytes)
        {
            string path = Path.Combine(data, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[bytes]);
        }
    }

    [Fact]
    public void ImportDeduplicatesExactBytesAndKeepsCatalogIdentitySeparate()
    {
        using var core = new NesCore(_data);
        byte[] image = Cartridge();
        var first = core.Import(new MemoryStream(image), "Platform Game.nes");
        Assert.Equal(first, core.Import(new MemoryStream(image), "Duplicate.nes"));
        Assert.Equal(new NesLibraryGame(first.FileSha1, "Platform Game"), Assert.Single(core.ListGames()));
        var stored = Path.Combine(_data, "library", first.FileSha1 + ".nes");
        Assert.Equal(image, File.ReadAllBytes(stored));

        image[12] = 1; // Only a header byte changes.
        var differentHeader = NesCore.Identify(image);
        Assert.NotEqual(first.FileSha1, differentHeader.FileSha1);
        Assert.Equal(first.CatalogSha1, differentHeader.CatalogSha1);
        Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(image[..^1])));
        Assert.Single(core.ListGames());
    }

    [Fact]
    public void OnlyRecordedGamesHavePlayHistoryAfterReopening()
    {
        using var core = new NesCore(_data);
        byte[] image = Cartridge();
        var played = core.Import(new MemoryStream(image), "Zelda.nes");
        image[12] = 1;
        var other = core.Import(new MemoryStream(image), "Alpha.nes");
        Assert.All(core.ListGames(), game => Assert.Null(game.LastPlayed));

        core.RecordPlay(played.FileSha1);

        using var reopened = new NesCore(_data);
        Assert.Collection(reopened.ListGames(), first =>
        {
            Assert.Equal(other.FileSha1, first.FileSha1);
            Assert.Null(first.LastPlayed);
        }, second =>
        {
            Assert.Equal(played.FileSha1, second.FileSha1);
            Assert.NotNull(second.LastPlayed);
        });
    }

    [Fact]
    public void RepeatedLaunchAttemptsSurviveReopeningAndRotateThePreviousLog()
    {
        const string sha1 = "abcdabcdabcdabcdabcdabcdabcdabcdabcdabcd";
        var game = new NesLibraryGame(sha1, "Game (Europe)");
        string path = Path.Combine(_data, "launches.jsonl");
        File.WriteAllBytes(path, new byte[256 * 1024]);
        using (var core = new NesCore(_data))
            core.RecordLaunchAttempt(game, null);
        using (var reopened = new NesCore(_data))
            reopened.RecordLaunchAttempt(game with { Title = sha1 }, "Game", fromPlaythrough: true);

        Assert.Equal(256 * 1024, new FileInfo(path + ".1").Length);
        var lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        using var first = JsonDocument.Parse(lines[0]);
        Assert.Equal("Game (Europe)", first.RootElement.GetProperty("title").GetString());
        Assert.Equal(sha1, first.RootElement.GetProperty("fileSha1").GetString());
        Assert.Equal(TimeSpan.Zero, first.RootElement.GetProperty("time").GetDateTimeOffset().Offset);
        using var second = JsonDocument.Parse(lines[1]);
        Assert.Equal("Game", second.RootElement.GetProperty("title").GetString());
    }

    public static bool HasMesen => File.Exists(Environment.GetEnvironmentVariable("ARCADARY_TEST_MESEN"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpeningAfterAnInterruptedSaveUsesThePairAtTheStateRename(bool committed)
    {
        string library = await BuildControllerCoreAsync();
        using var core = new NesCore(_data);
        string file = core.Import(new MemoryStream(Cartridge())).FileSha1;
        var save = new ResumeSave(Path.Combine(_data, "saves", file));
        using (var session = core.Start(library, file))
        {
            session.Step();
            session.SaveResume();
            session.Step();
            session.SaveResume();
        }

        // Recreate either side of the final rename with the old battery still backed up.
        if (committed)
            File.WriteAllBytes(save.Backup, [1]);
        else
        {
            File.WriteAllBytes(save.Staged, [42]);
            File.Move(save.Battery, save.Backup);
            File.WriteAllBytes(save.Battery, [3]);
        }

        using var restarted = new NesCore(_data);
        using var reopened = restarted.Start(library, file);
        Assert.True(reopened.TryResume());
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(save.Battery));
        Assert.False(File.Exists(save.Staged));
        Assert.False(File.Exists(save.Backup));
    }

    [Fact]
    public async Task FailedSavepointPublicationKeepsBatteryIsolatedThroughDisposal()
    {
        string library = await BuildControllerCoreAsync();
        using var core = new NesCore(_data);
        string file = core.Import(new MemoryStream(Cartridge())).FileSha1;
        var save = new ResumeSave(Path.Combine(_data, "saves", file));
        NesSavepoint point;
        using (var replay = core.Open(library, file, ownSaveDirectory: true, replay: true))
        {
            replay.Step();
            point = replay.CreateSavepoint(file, null);
        }

        Directory.CreateDirectory(save.State); // Block the commit after the new battery was written.
        File.WriteAllBytes(save.Battery, [7]);
        using (var session = core.Start(library, file, point))
        {
            session.Step();
            var error = Record.Exception(session.SaveResume);
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
            Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(save.Battery));
            for (int i = 0; i < 300; i++)
                session.Step();
        }
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(save.Battery));
        Assert.False(File.Exists(save.Staged));
        Assert.False(File.Exists(save.Backup));
    }

    [Fact]
    public void InterruptedFirstSaveRestoresTheAbsenceOfBatteryData()
    {
        var save = new ResumeSave(Path.Combine(_data, "first"));
        File.WriteAllBytes(save.Staged, [1]);
        File.WriteAllBytes(save.Backup, []);
        File.WriteAllBytes(save.Battery, [2]);
        save.Recover();
        save.Recover();
        Assert.False(File.Exists(save.Battery));
        Assert.False(File.Exists(save.State));
    }

    [Fact]
    public async Task SnesCorePowersOnWithoutRandomMemory()
    {
        string library = await BuildCoreAsync(Path.Combine(_data, "bsnes.so"), "controller-core.c", define: "TEST_SNES");
        using var core = new NesCore(_data);
        var game = core.Import(new MemoryStream(SnesTests.Cartridge()), "Synthetic.sfc");
        using var session = core.Start(library, game.FileSha1);

        // The stand-in reports in the blue channel whether it was asked to power on with bsnes_entropy=None.
        Assert.Equal(new byte[] { 0, 0, 1, 255 }, session.Step().Rgba.ToArray());
    }

    [Fact]
    public async Task N64CoreReceivesFullAnalogStickSensitivity()
    {
        string library = await BuildControllerCoreAsync(n64: true);
        using var core = new NesCore(_data);
        var game = core.Import(new MemoryStream(N64Tests.Cartridge()), "Synthetic.z64");
        using var session = core.Start(library, game.FileSha1);

        // The stand-in reports the option it received from the frontend in the blue channel.
        Assert.Equal(new byte[] { 0, 0, 100, 255 }, session.Step().Rgba.ToArray());
    }

    [Fact]
    public async Task Nintendo64TakeoverKeepsReleaseControlsAndUsesThePlayersBatteryAsBaseline()
    {
        var cancellation = TestContext.Current.CancellationToken;
        string library = await BuildControllerCoreAsync(n64: true);
        byte[] cartridge = N64Tests.Cartridge();
        string sha1 = GameChecksum.Sha1(cartridge);
        string recording = "";
        using var core = new NesCore(_data, transport: new InputOverrideTransport(route => route switch
        {
            "/v1/games/game-1.json" => $$"""
                {"id":"game-1","releases":[{"system":"n64","region":"USA",
                  "input_overrides":{"pad_rt":"z","pad_swap_x":"always"},"files":[{"sha1":"{{sha1}}"}]}]}
                """,
            _ when route == $"/v1/files/{sha1}.json" => $$"""{"system":"n64","sha1":"{{sha1}}","game_id":"game-1"}""",
            _ when route == $"/v1/recordings/{NesSavepointTests.Id}.json" => recording,
            _ => null,
        }));
        var game = core.Import(new MemoryStream(cartridge), "Synthetic.z64");
        await core.SetCatalogConsentAsync(true, cancellation);
        Assert.NotNull(await core.LookupAsync(game, cancellation));

        var playerSave = new ResumeSave(Path.Combine(_data, "saves", game.FileSha1));
        using (var player = core.Start(library, game.FileSha1))
        {
            player.Step();
            player.SaveResume();
        }
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(playerSave.Battery));
        byte[] resume = File.ReadAllBytes(playerSave.State);

        // A replay of 256 frames wraps the stand-in's battery byte back to its power-on value.
        const int frames = 256;
        using (var replay = core.Open(library, game.FileSha1, ownSaveDirectory: true, replay: true))
        {
            for (int i = 0; i < frames; i++)
                replay.Step();
            string picture = Convert.ToHexStringLower(replay.PictureSha1());
            recording = NesSavepointTests.Document("[[0,256,0,0,0,0]]", NesSavepointTests.Checkpoints((frames, picture)),
                frames: frames, videoStart: 0, version: replay.CoreVersion, coreName: replay.CoreName);
        }

        Task<NesSavepoint> Prepare() => core.CreateSavepointAsync(library, game.FileSha1, NesSavepointTests.Id, 10,
            cancellationToken: cancellation);
        using (var point = await Prepare())
        using (var player = core.Start(library, game.FileSha1, point))
        {
            Assert.Equal(NesButtons.L2, player.N64Bindings.RightTrigger.Input);
            Assert.NotNull(player.N64Bindings.Sticks);
            Assert.True(player.HasResume(out bool batteryChanged));
            Assert.False(batteryChanged);
        }
        Assert.Equal(resume, File.ReadAllBytes(playerSave.State));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(playerSave.Battery));

        using (var point = await Prepare())
        using (var player = core.Start(library, game.FileSha1, point))
            player.SaveResume();

        Assert.Equal(new byte[] { 0 }, File.ReadAllBytes(playerSave.Battery));
        using var reopened = core.Start(library, game.FileSha1);
        Assert.True(reopened.HasResume());
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 5)]
    public async Task C64ReplaysTurnOffTapeAndDriveWobble(bool replay, byte settings)
    {
        string library = await BuildCoreAsync(Path.Combine(_data, "vice.so"), "controller-core.c", define: "TEST_VICE");
        using var core = new NesCore(_data);
        var game = core.Import(new MemoryStream(C64Tests.Tape()), "Synthetic.t64");
        using var session = core.Open(library, game.FileSha1, ownSaveDirectory: replay, replay: replay);

        // The stand-in reports in the blue channel how many wobble settings were turned off.
        var frame = session.Step();
        Assert.Equal(new byte[] { 0, 0, settings, 255 }, replay ? session.ReplayPicture().Rgba.ToArray() : frame.Rgba.ToArray());
    }

    [Fact]
    public async Task TheDriveLightFollowsTheEmulatedDrive()
    {
        string library = await BuildCoreAsync(Path.Combine(_data, "vice.so"), "controller-core.c", define: "TEST_VICE");
        using var core = new NesCore(_data);
        var game = core.Import(new MemoryStream(C64Tests.Tape()), "Synthetic.t64");
        using var session = core.Start(library, game.FileSha1);

        var lit = new List<bool>();
        for (int frame = 0; frame < 3; frame++)
        {
            session.Step();
            lit.Add(session.DiskActive);
        }
        Assert.Equal([false, true, false], lit);
    }

    [Fact]
    public async Task ArcadeDrivingSendsIndependentSteeringAndPedalsOnlyToDrivingGames()
    {
        string library = await BuildCoreAsync(Path.Combine(_data, "arcade.so"), "controller-core.c", define: "TEST_MAME");
        NesSession Open(string driver) => new(library, Path.Combine(_data, driver + ".zip"), null,
            Path.Combine(_data, driver), _data, _data, (_, _) => { }, null, system: GameSystem.Arcade);

        GamepadAxes first, second;
        using (var game = Open("outrun"))
        {
            first = game.Gamepad.DrivingAxes(-0.5f, 0.25f, 0.75f);
            second = game.Gamepad.DrivingAxes(1, 1, 0);
            var frame = game.Step(player1Axes: first, player2Axes: second);
            Assert.Equal(new byte[] { 192, 32, 95, 255, 127, 127, 0, 255 }, frame.Rgba.ToArray());
            Assert.Equal(new byte[] { 0, 0, 0, 255, 0, 0, 0, 255 }, game.Step(NesButtons.B).Rgba.ToArray());
        }
        using var digital = Open("atetris");
        var neutral = digital.Step(player1Axes: first, player2Axes: second);
        Assert.Equal(new byte[] { 0, 0, 0, 255, 0, 0, 0, 255 }, neutral.Rgba.ToArray());
    }

    private Task<string> BuildControllerCoreAsync(bool n64 = false) =>
        BuildCoreAsync(Path.Combine(_data, "controller-core.so"), "controller-core.c", n64);

    internal static async Task<string> BuildCoreAsync(string library, string source, bool n64 = false, string? define = null)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var compile = new ProcessStartInfo("cc") { RedirectStandardError = true };
        compile.ArgumentList.Add(OperatingSystem.IsMacOS() ? "-dynamiclib" : "-shared");
        compile.ArgumentList.Add("-fPIC");
        if (n64)
            compile.ArgumentList.Add("-DTEST_N64");
        if (define is not null)
            compile.ArgumentList.Add("-D" + define);
        compile.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "fixtures", source));
        compile.ArgumentList.Add("-o");
        compile.ArgumentList.Add(library);
        using var compiler = Process.Start(compile)!;
        string errors = await compiler.StandardError.ReadToEndAsync(cancellation);
        await compiler.WaitForExitAsync(cancellation);
        Assert.True(compiler.ExitCode == 0, errors);
        return library;
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData("{}", false, false)]
    [InlineData("""{"future_setting":"none"}""", false, false)]
    [InlineData("""{"expansion_port":"future_value"}""", false, false)]
    [InlineData("""{"expansion_port":"none"}""", false, true)]
    [InlineData("""{"expansion_port":"none","future_setting":"future_value"}""", true, true)]
    [InlineData("""{"controller_port_2":"zapper"}""", false, false, true)]
    [InlineData("""{"remove_sprite_limit":"enabled","mesen_palette":"Raw"}""", false, false, false, true)]
    [InlineData("""{"remove_sprite_limit":"disabled","mesen_nospritelimit":"enabled"}""", false, false)]
    public async Task CachedMatchingReleaseConfiguresMesenBeforeFirstFrameAndResume(
        string inputOverrides, bool advertisesNone, bool disconnectsExpansion, bool zapper = false, bool removeSpriteLimit = false)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var cartridge = Cartridge();
        cartridge[12] = advertisesNone ? (byte)1 : (byte)0;
        NesIdentity identity = NesCore.Identify(cartridge);
        string overridesField = inputOverrides is null ? "" : $"\"input_overrides\":{inputOverrides},";
        using (var online = new NesCore(_data, transport: new InputOverrideTransport(route => route switch
        {
            "/v1/games/game-1.json" => $$"""
                {
                  "id":"game-1",
                  "releases":[
                    {"system":"nes","region":"Japan","input_overrides":{"expansion_port":"none","remove_sprite_limit":"enabled"},
                     "files":[{"sha1":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]},
                    {"system":"nes","region":"USA",{{overridesField}}"files":[{"sha1":"{{identity.CatalogSha1}}"}]}
                  ]
                }
                """,
            _ when route == $"/v1/files/{identity.CatalogSha1}.json" => $$"""
                {"system":"nes","sha1":"{{identity.CatalogSha1}}","game_id":"game-1"}
                """,
            _ => null,
        })))
        {
            online.Import(new MemoryStream(cartridge));
            await online.SetCatalogConsentAsync(true, cancellation);
            Assert.NotNull(await online.LookupAsync(identity, cancellation));
        }

        string library = await BuildControllerCoreAsync();

        using var offline = new NesCore(_data, transport: new InputOverrideTransport(_ =>
            throw new InvalidOperationException("The cached release should be available offline.")));
        var release = Assert.IsType<NesCatalogRelease>(offline.GetCachedGame(identity)?.MatchedRelease);
        Assert.Equal("USA", release.Region);
        if (inputOverrides is null)
            Assert.Null(release.InputOverrides);
        else
            Assert.Equal(JsonSerializer.Deserialize<Dictionary<string, string>>(inputOverrides), release.InputOverrides);

        byte options = (byte)((disconnectsExpansion ? 1 : 0) | (removeSpriteLimit ? 2 : 0));
        byte[] expected = [1, zapper ? (byte)2 : (byte)1, options, 255];
        using (var session = offline.Start(library, identity.FileSha1))
        {
            Assert.Equal(zapper, session.UsesZapper);
            Assert.Equal(expected, session.Step().Rgba.ToArray());
            session.SaveResume();
        }
        using (var reopened = offline.Start(library, identity.FileSha1))
        {
            Assert.True(reopened.TryResume());
            Assert.Equal(expected, reopened.Step().Rgba.ToArray());
        }
        using var replay = offline.Open(library, identity.FileSha1, ownSaveDirectory: true, replay: true);
        replay.Step();
        var original = replay.CreateSavepoint(identity.FileSha1, null);
        Assert.Equal(new byte[] { 1, 1, 0, 255 }, original.Picture.Rgba.ToArray());
    }

    [Fact]
    public async Task UsageDataDefaultsToOffAndPersistsAlongsideExistingSettings()
    {
        using (var core = new NesCore(_data))
        {
            Assert.False(core.ShareAnonymousUsageData);
            File.WriteAllText(Path.Combine(_data, "settings.json"),
                """{"CatalogConsent":true,"StartAddGamesAutomatically":true}""");
            Assert.False(core.ShareAnonymousUsageData);
            core.ShareAnonymousUsageData = true;
            Assert.True(core.CatalogConsent);
            await core.SetCatalogConsentAsync(false, TestContext.Current.CancellationToken);
        }

        using var reopened = new NesCore(_data);
        Assert.True(reopened.ShareAnonymousUsageData);
        Assert.False(reopened.CatalogConsent);
        Assert.True(reopened.StartAddGamesAutomatically);
    }

    [Fact]
    public void LicencesEmbedEveryShippedNotice()
    {
        using var core = new NesCore(_data);
        var licences = core.GetLicences("4.7.1", "engine notice");
        Assert.Equal("Arcadary", licences[0].Name);
        Assert.Contains("GNU GENERAL PUBLIC LICENSE", licences[0].Text);
        Assert.Contains(licences, part => part.Name == ".NET runtime" && part.Text!.Contains("MIT"));
        Assert.Contains(licences, part => part.Name == "dav1d AV1 decoder" && part.Text!.Contains("VideoLAN"));
        Assert.Contains(licences, part => part.Name == "Mesen NES emulator" && part.Text!.Contains("GNU GENERAL PUBLIC LICENSE"));
        Assert.Contains(licences, part => part.Name == "BlastEm Mega Drive emulator" && part.Text!.Contains("Mike Pavone"));
        Assert.Contains(licences, part => part.Name == "Concentus Opus decoder" && part.Text!.Contains("Logan Stromberg"));
    }

    [Fact]
    public async Task OptOutCancelsActiveAndQueuedRequests()
    {
        var identity = NesCore.Identify(Cartridge());
        var transport = new WaitingTransport();
        using var core = new NesCore(_data, transport: transport);
        var cancellation = TestContext.Current.CancellationToken;
        await core.SetCatalogConsentAsync(true, cancellation);
        var active = core.LookupAsync(identity, cancellation);
        await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        var queued = core.LookupAsync(identity, cancellation);

        await core.SetCatalogConsentAsync(false, cancellation).WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        Assert.False(core.CatalogConsent);
        Assert.Null(await active.WaitAsync(TimeSpan.FromSeconds(5), cancellation));
        Assert.Null(await queued.WaitAsync(TimeSpan.FromSeconds(5), cancellation));
        Assert.Equal(1, transport.Requests);
    }

    [Fact(Skip = "Set ARCADARY_TEST_MESEN to a local Mesen libretro build.", SkipUnless = nameof(HasMesen))]
    public async Task BrowserCannotRemoveRunningGame()
    {
        using var browser = new LanGameImportSessionTests.Browser();
        string file = browser.Core.Import(new MemoryStream(Cartridge())).FileSha1;
        string token = await browser.PairAsync();
        string command = JsonSerializer.Serialize(new { files = new[] { file } });
        HttpResponseMessage refused;
        using (browser.Core.Start(Environment.GetEnvironmentVariable("ARCADARY_TEST_MESEN")!, file))
        {
            refused = browser.Send("POST", "/api/remove", token, command);
            Assert.Single(browser.Core.ListGames());
        }

        using (refused)
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("Close the game on the launcher before removing it.",
                (await LanGameImportSessionTests.JsonAsync(refused)).GetProperty("error").GetString());
        }
        using var removed = await browser.SendAsync("POST", "/api/remove", token, command);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Empty(browser.Core.ListGames());
    }

    [Fact(Skip = "Set ARCADARY_TEST_MESEN to a local Mesen libretro build.", SkipUnless = nameof(HasMesen))]
    public void RemovalDeletesMesenMapperSave()
    {
        using var core = new NesCore(_data);
        byte[] image = Cartridge();
        image[6] = 0xf2; // Battery-backed Bandai mapper 159.
        image[7] = 0x90;
        string file = core.Import(new MemoryStream(image)).FileSha1;
        using (var session = core.Start(Environment.GetEnvironmentVariable("ARCADARY_TEST_MESEN")!, file))
            session.Step();

        string eeprom = Path.Combine(_data, "saves", "mesen", file + ".eeprom128");
        Assert.True(File.Exists(eeprom));
        Assert.True(core.RemoveLibraryFile(file));
        Assert.False(File.Exists(eeprom));
    }

    [Theory(Skip = "Set ARCADARY_TEST_MESEN to a local Mesen libretro build.", SkipUnless = nameof(HasMesen))]
    [InlineData("loose")]
    [InlineData("zip")]
    [InlineData("migrate")]
    public void MesenRunsSyntheticCartridgeAndResumesWithBatterySave(string storage)
    {
        string mesen = Environment.GetEnvironmentVariable("ARCADARY_TEST_MESEN")!;
        using var core = new NesCore(_data);
        if (storage == "migrate")
            Assert.SkipUnless(core.CanCompressGameFiles, "libzstd is required for Zstandard tests.");
        byte[] cartridge = Cartridge();
        var game = storage == "zip"
            ? core.Import(new MemoryStream(LanGameImportSessionTests.CartridgeZip(("Game.nes", cartridge))), "Game.zip")
            : core.Import(new MemoryStream(cartridge), "Game.nes");
        string saves = Path.Combine(_data, "saves", game.FileSha1);

        using (var session = core.Start(mesen, game.FileSha1))
        {
            Assert.Throws<GameRunningException>(() => core.RemoveLibraryFile(game.FileSha1));
            if (storage == "migrate")
            {
                core.CompressGameFiles = true;
                Assert.False(core.ContinueGameCompression(CancellationToken.None));
                Assert.Equal(0, core.GetGameCompressionStatus().Checked);
            }
            Assert.False(session.HasResume());
            NesFrame frame = default;
            for (int i = 0; i < Math.Ceiling(session.FramesPerSecond * 5); i++)
                frame = session.Step(NesButtons.A);
            Assert.True(session.FramesPerSecond > 0);
            Assert.True(session.SampleRate > 0);
            Assert.NotEmpty(frame.Rgba.ToArray());
            Assert.NotEmpty(frame.StereoPcm.ToArray());
            Assert.NotEmpty(File.ReadAllBytes(saves + ".srm"));
            session.SaveResume();
        }

        if (storage == "migrate")
        {
            Assert.True(core.ContinueGameCompression(CancellationToken.None));
            Assert.True(core.GetGameCompressionStatus().SavedBytes > 0);
            var installed = Assert.Single(core.ListGames());
            Assert.Equal(game.FileSha1, installed.FileSha1);
            Assert.Equal("Game", installed.Title);
            Assert.Equal(".nes.zst", installed.Extension);
            Assert.False(File.Exists(Path.Combine(_data, "library", game.FileSha1 + ".nes")));
        }

        byte[] battery = File.ReadAllBytes(saves + ".srm");
        Assert.NotEmpty(battery);
        using (var session = core.Start(mesen, game.FileSha1))
        {
            Assert.True(session.HasResume());
            Assert.True(session.TryResume());
            session.Step();
        }
        Assert.Equal(battery, File.ReadAllBytes(saves + ".srm"));

        string state = saves + ".state";
        var damaged = File.ReadAllBytes(state);
        damaged[100] ^= 1; // First byte of the AN01 snapshot payload.
        File.WriteAllBytes(state, damaged);
        int expectedBatteryAfterReset;
        using (var restarted = core.Start(mesen, game.FileSha1))
        {
            Assert.False(restarted.HasResume(out bool batteryChanged));
            Assert.False(batteryChanged);
            for (var frame = 0; frame < 4; frame++)
                restarted.Step();
            restarted.SaveResume();
            byte beforeReset = File.ReadAllBytes(saves + ".srm")[0];

            var checkpoint = File.ReadAllBytes(state);
            restarted.Reset();
            for (var frame = 0; frame < 4; frame++)
                restarted.Step();
            Assert.False(restarted.HasResume(out batteryChanged));
            Assert.True(batteryChanged);
            Assert.False(restarted.TryResume());
            Assert.Equal(checkpoint, File.ReadAllBytes(state));
            expectedBatteryAfterReset = beforeReset + 1;
        }

        Assert.Equal(expectedBatteryAfterReset, File.ReadAllBytes(saves + ".srm")[0]);
        using (var reopened = core.Start(mesen, game.FileSha1))
        {
            Assert.False(reopened.HasResume(out bool batteryChanged));
            Assert.True(batteryChanged);
            reopened.Step();
            reopened.SaveResume();
            Assert.True(reopened.HasResume(out batteryChanged, out var picture));
            Assert.NotNull(picture);
            Assert.False(batteryChanged);
        }
        Assert.True(core.RemoveLibraryFile(game.FileSha1));
        Assert.False(File.Exists(saves + ".srm"));
        Assert.False(File.Exists(state));
    }

    [Fact(Skip = "Set ARCADARY_TEST_MESEN to a local Mesen libretro build.", SkipUnless = nameof(HasMesen))]
    public void ResetFlushesBatteryBeforeResetting()
    {
        using var core = new NesCore(_data);
        var game = core.Import(new MemoryStream(Cartridge()));
        string battery = Path.Combine(_data, "saves", game.FileSha1 + ".srm");
        using var session = core.Start(Environment.GetEnvironmentVariable("ARCADARY_TEST_MESEN")!, game.FileSha1);
        for (int i = 0; i < 4; i++)
            session.Step();
        Assert.False(File.Exists(battery));

        // Block the write. If reset ran first, the next frames would increment battery RAM again.
        Directory.CreateDirectory(battery);
        try { Assert.ThrowsAny<IOException>(session.Reset); }
        finally { Directory.Delete(battery); }
        for (int i = 0; i < 4; i++)
            session.Step();
        session.Reset();
        Assert.Equal(1, File.ReadAllBytes(battery)[0]);
    }

    [Fact(Skip = "Set ARCADARY_TEST_MESEN to a local Mesen libretro build.", SkipUnless = nameof(HasMesen))]
    public void SaveKeepsTheLastPictureWithTheStateAndCanResumeWithoutIt()
    {
        string mesen = Environment.GetEnvironmentVariable("ARCADARY_TEST_MESEN")!;
        using var core = new NesCore(_data);
        var game = core.Import(new MemoryStream(Cartridge()));
        string state = Path.Combine(_data, "saves", game.FileSha1 + ".state");
        NesFrame frame;
        byte[] pixels;
        using (var session = core.Start(mesen, game.FileSha1))
        {
            frame = session.Step();
            pixels = frame.Rgba.ToArray();
            Assert.NotEmpty(pixels);
            session.SaveResume();
        }

        using var reopened = core.Start(mesen, game.FileSha1);
        Assert.True(reopened.HasResume(out _, out var picture));
        Assert.NotNull(picture);
        Assert.Equal(frame.Width, picture.Value.Width);
        Assert.Equal(frame.Height, picture.Value.Height);
        Assert.Equal(pixels, picture.Value.Rgba.ToArray());

        byte[] saved = File.ReadAllBytes(state);
        saved[^1] ^= 1; // Damage the picture while keeping the snapshot intact.
        File.WriteAllBytes(state, saved);
        Assert.True(reopened.HasResume(out _, out picture));
        Assert.Null(picture);
        Assert.True(reopened.TryResume());

        // A legacy state has the AN01 snapshot prefix and no picture header or pixels.
        File.WriteAllBytes(state, saved[..^(40 + pixels.Length)]);
        Assert.True(reopened.HasResume(out _, out picture));
        Assert.Null(picture);
        Assert.True(reopened.TryResume());
    }

    [Fact(Skip = "Set ARCADARY_TEST_MESEN to a local Mesen libretro build.", SkipUnless = nameof(HasMesen))]
    public void DisposeFlushesBatteryWithoutCreatingAResumeState()
    {
        using var core = new NesCore(_data);
        var game = core.Import(new MemoryStream(Cartridge()));
        string saves = Path.Combine(_data, "saves", game.FileSha1);
        using (var session = core.Start(Environment.GetEnvironmentVariable("ARCADARY_TEST_MESEN")!, game.FileSha1))
        {
            for (int i = 0; i < 4; i++)
                session.Step();
            Assert.False(File.Exists(saves + ".srm"));
        }

        Assert.Equal(1, File.ReadAllBytes(saves + ".srm")[0]);
        Assert.False(File.Exists(saves + ".state"));
    }

    [Fact(Skip = "Set ARCADARY_TEST_MESEN to a local Mesen libretro build.", SkipUnless = nameof(HasMesen))]
    public async Task MesenReplaysARecordingAndASavepointSessionKeepsTheBatteryFileUntilSave()
    {
        const string recordingId = NesSavepointTests.Id;
        var cancellation = TestContext.Current.CancellationToken;
        string mesen = Environment.GetEnvironmentVariable("ARCADARY_TEST_MESEN")!;
        var documents = new Dictionary<string, string>();
        using var core = new NesCore(_data, transport: new NesSavepointTests.Transport(request =>
            NesSavepointTests.Json(documents[Path.GetFileNameWithoutExtension(request.RequestUri!.AbsolutePath)])));
        await core.SetCatalogConsentAsync(true, cancellation);
        string file = core.Import(new MemoryStream(Cartridge())).FileSha1;
        string saves = Path.Combine(_data, "saves", file);

        // The cartridge counts its starts in battery RAM. The player has started it twice and saved.
        for (int start = 0; start < 2; start++)
        {
            using var played = core.Start(mesen, file);
            for (int i = 0; i < 4; i++)
                played.Step();
            played.SaveResume();
        }
        byte[] resume = File.ReadAllBytes(saves + ".state");

        string picture;
        using (var recorded = core.Open(mesen, file, ownSaveDirectory: true, replay: true))
        {
            for (int i = 0; i < 6; i++)
                recorded.Step(i < 4 ? NesButtons.None : NesButtons.B);
            picture = Convert.ToHexStringLower(recorded.PictureSha1());
        }
        string Recording(string id, string pictureSha1, string coreName = "Mesen") => NesSavepointTests.Document("[[0,4],[1,2]]",
            NesSavepointTests.Checkpoints((6, pictureSha1)), frames: 6, videoStart: 2,
            version: "0.9.8-older", coreName: coreName).Replace(recordingId, id);
        documents["other-core"] = Recording("other-core", picture, coreName: "FCEUmm");
        documents["other-game"] = Recording("other-game", NesSavepointTests.Picture(0));
        // A recording from another build of the same core replays as long as its pictures still match.
        documents[recordingId] = Recording(recordingId, picture);

        // A time past the end of the video maps to the last recorded frame, so the checkpoint is compared.
        async Task<NesSavepointFailure> FailureAsync(string id) => (await Assert.ThrowsAsync<NesSavepointException>(
            () => core.CreateSavepointAsync(mesen, file, id, 3600, cancellationToken: cancellation))).Failure;
        Assert.Equal(NesSavepointFailure.CoreMismatch, await FailureAsync("other-core"));
        Assert.Equal(NesSavepointFailure.ReplayMismatch, await FailureAsync("other-game"));

        var progress = new LastReport();
        var savepoint = await core.CreateSavepointAsync(mesen, file, recordingId, 3600, progress, cancellation);
        Assert.Equal((6, 6), (progress.Value.Frame, progress.Value.TargetFrame));
        void AssertPlayerSavesUntouched()
        {
            Assert.Equal(2, File.ReadAllBytes(saves + ".srm")[0]);
            Assert.Equal(resume, File.ReadAllBytes(saves + ".state"));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_data, "cache", "sessions")));
        }
        AssertPlayerSavesUntouched();

        using (var session = core.Start(mesen, file, savepoint))
        {
            Assert.True(session.HasResume(out bool batteryChanged));
            Assert.False(batteryChanged);
            // Play past the periodic battery check.
            for (int i = 0; i < Math.Ceiling(session.FramesPerSecond * 5); i++)
                session.Step();
        }
        AssertPlayerSavesUntouched();

        using (var session = core.Start(mesen, file, savepoint))
        {
            for (int i = 0; i < 4; i++)
                session.Step();
            session.SaveResume();
            // The recording started the cartridge once, with empty battery RAM.
            Assert.Equal(1, File.ReadAllBytes(saves + ".srm")[0]);
            Assert.NotEqual(resume, File.ReadAllBytes(saves + ".state"));
        }
        using (var reopened = core.Start(mesen, file))
            Assert.True(reopened.HasResume());

        // The savepoint shows the recording's last frame, as a session that plays the same buttons sees it.
        using (var played = core.Start(mesen, file))
        {
            NesFrame frame = default;
            for (int i = 0; i < 6; i++)
                frame = played.Step(i < 4 ? NesButtons.None : NesButtons.B);
            Assert.Equal((frame.Width, frame.Height), (savepoint.Picture.Width, savepoint.Picture.Height));
            Assert.Equal(frame.Rgba.ToArray(), savepoint.Picture.Rgba.ToArray());
        }
    }

    internal static byte[] Cartridge()
    {
        byte[] image = new byte[16 + 16 * 1024];
        "NES\u001a"u8.CopyTo(image);
        image[4] = 1; // One PRG bank, CHR RAM, mapper 0.
        image[6] = 2; // Battery RAM.
        // Increment $6000 once after reset, then loop forever.
        ReadOnlySpan<byte> program = [0xad, 0x00, 0x60, 0x18, 0x69, 0x01, 0x8d, 0x00, 0x60, 0x4c, 0x09, 0x80];
        program.CopyTo(image.AsSpan(16));
        image[^5] = image[^3] = image[^1] = 0x80; // Interrupt and reset vectors.
        return image;
    }

    public void Dispose() => Directory.Delete(_data, recursive: true);

    private sealed class LastReport : IProgress<NesSavepointProgress>
    {
        public NesSavepointProgress Value { get; private set; }

        public void Report(NesSavepointProgress value) => Value = value;
    }

    private sealed class InputOverrideTransport(Func<string, string> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response(request.RequestUri!.AbsolutePath) is { } json
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private sealed class WaitingTransport : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}

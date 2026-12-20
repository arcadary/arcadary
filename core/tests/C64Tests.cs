#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

[Collection("NES sessions")]
public sealed class C64Tests
{
    [Theory]
    [InlineData(".crt", C64MediaType.Cartridge)]
    [InlineData(".d64", C64MediaType.FloppyDisk)]
    [InlineData(".t64", C64MediaType.Tape)]
    [InlineData(".tap", C64MediaType.Tape)]
    [InlineData(".g64", C64MediaType.FloppyDisk)]
    [InlineData(".nib", C64MediaType.FloppyDisk)]
    public void ImportsTheExactFileFromLooseAndZippedMedia(string extension, C64MediaType mediaType)
    {
        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        byte[] image = Image(extension);
        string checksum = GameChecksum.Sha1(image);
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry("Another name" + extension).Open())
            entry.Write(image);
        zip.Position = 0;
        var wrapped = core.Import(zip, "Fixture.zip");
        var storedGame = Assert.Single(core.ListGames());
        Assert.Equal(extension + ".zip", storedGame.Extension);
        Assert.Equal(mediaType, storedGame.C64MediaType);
        Assert.Equal(mediaType, (storedGame with { Extension = extension }).C64MediaType);
        Assert.Equal(mediaType, (storedGame with { Extension = extension + ".zst" }).C64MediaType);

        var loose = core.Import(new MemoryStream(image), "Fixture" + extension);
        Assert.Equal(GameSystem.C64, loose.System);
        Assert.Equal(checksum, loose.CatalogSha1);
        Assert.Equal(loose, wrapped);
        Assert.Single(core.ListGames());
    }

    [Theory]
    [InlineData(null, ".d64", false, "enabled")]
    [InlineData(null, ".d64", true, "disabled")]
    [InlineData("enabled", ".d64", true, "enabled")]
    [InlineData("enabled", ".g64", true, "enabled")]
    [InlineData("enabled", ".tap", true, "disabled")]
    [InlineData("enabled", ".tap", false, "disabled")]
    [InlineData("disabled", ".d64", false, "disabled")]
    [InlineData("disabled", ".d64", true, "disabled")]
    [InlineData("disabled", ".nib", false, "disabled")]
    public void EmulatesTheDiskDriveAsTheReleaseSettingSays(string? setting, string extension, bool replay, string expected)
    {
        var overrides = setting is null ? null : new System.Collections.Generic.Dictionary<string, string> { ["true_drive_emulation"] = setting };
        var options = C64LaunchSettings.From(overrides).CoreOptions(extension, replay);
        Assert.Equal(expected, options["vice_drive_true_emulation"]);
        Assert.Equal(replay || extension == ".tap" ? "enabled" : "disabled", options["vice_floppy_write_protection"]);
    }

    [Theory]
    [InlineData("y", "vice_mapper_y", "a", "RETROK_a")]
    [InlineData("b", "vice_mapper_a", "7", "RETROK_7")]
    [InlineData("x", "vice_mapper_x", "f2", "RETROK_F2")]
    [InlineData("l", "vice_mapper_l", "run_stop", "RETROK_ESCAPE")]
    [InlineData("r", "vice_mapper_r", "restore", "RETROK_PAGEUP")]
    [InlineData("l2", "vice_mapper_l2", "commodore", "RETROK_LCTRL")]
    [InlineData("r2", "vice_mapper_r2", "pound", "RETROK_INSERT")]
    [InlineData("up", "vice_mapper_up", "cursor_up", "RETROK_UP")]
    [InlineData("a", "vice_mapper_b", "joy_up", "JOYSTICK_UP")]
    [InlineData("select", "vice_mapper_select", "fire", "JOYSTICK_FIRE")]
    [InlineData("start", "vice_mapper_start", "swap_joystick_port", "SWITCH_JOYPORT")]
    [InlineData("l3", "vice_mapper_l3", "keyboard", "TOGGLE_VKBD")]
    public void MapsEachKindOfButtonActionToTheViceMapper(string button, string option, string action, string expected)
    {
        var settings = C64LaunchSettings.From(new Dictionary<string, string> { [button + "_action"] = action });
        Assert.Equal(expected, settings.CoreOptions(".crt", replay: false)[option]);
        Assert.Equal(expected, settings.CoreOptions(".crt", replay: true)[option]);
        Assert.Equal(1, BitOperations.PopCount((uint)settings.Bindings.Enabled));
        Assert.True(settings.Bindings.RightStickKeyboard);
    }

    [Fact]
    public void KeepsTheDefaultMappingsAndIgnoresUnknownActions()
    {
        var settings = C64LaunchSettings.From(new Dictionary<string, string>
        {
            ["start_key"] = "f7", ["select_key"] = "return", ["r3_action"] = "space", ["a_action"] = "mouse_left", ["guide_action"] = "f1",
        });
        var options = settings.CoreOptions(".d64", replay: false);
        Assert.Equal((288u, 13u), (settings.StartKey, settings.SelectKey));
        Assert.Equal(("---", "---", "RETROK_SPACE"), (options["vice_mapper_start"], options["vice_mapper_select"], options["vice_mapper_r3"]));
        Assert.DoesNotContain("vice_mapper_b", options.Keys);
        Assert.Equal(NesButtons.R3, settings.Bindings.Enabled);
        Assert.False(settings.Bindings.RightStickKeyboard);
        Assert.Equal(289u, C64LaunchSettings.From(new Dictionary<string, string> { ["select_key"] = "f8" }).SelectKey);
    }

    [Fact]
    public void RejectsMalformedMediaBeforeStoringAnything()
    {
        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        byte[] disk = Image(".d64");
        disk[357 * 256 + 256] = 18;
        disk[357 * 256 + 257] = 1;
        byte[] tape = Image(".t64");
        tape[72] = 0;
        Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(disk), "Loop.d64"));
        Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(tape), "Offset.t64"));
        Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(Image(".crt")[..^1]), "Truncated.crt"));
        Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(Image(".tap")[..^1]), "Truncated.tap"));
        Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(Image(".g64")[..^1]), "Truncated.g64"));
        Assert.Empty(core.ListGames());
    }

    [Fact]
    public void ImportsBankedGameCartridgesAndRejectsOtherCartridgeTypes()
    {
        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        var fullEasyFlash = Enumerable.Range(0, 64).SelectMany(bank => new[] { (bank, 0x8000), (bank, 0xa000) }).ToArray();
        core.Import(new MemoryStream(BankedCartridge(5, [(0, 0x8000), (1, 0x8000)])), "Ocean.crt");
        core.Import(new MemoryStream(BankedCartridge(32, fullEasyFlash, chipType: 2)), "EasyFlash.crt");
        Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(BankedCartridge(1, [(0, 0x8000)])), "Freezer.crt"));
        Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(BankedCartridge(5, [(0, 0x8000)], chipType: 2)), "Flash.crt"));
        Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(BankedCartridge(5, [(0, 0x8000), (0, 0x8000)])), "Repeated.crt"));
        Assert.Equal(2, core.ListGames().Count());
    }

    [Fact]
    public async Task BrowserAddsNibAndRejectsAnInvalidTrackTable()
    {
        using var browser = new LanGameImportSessionTests.Browser();
        string token = await browser.PairAsync();
        byte[] image = NibDisk();
        byte[] archive = LanGameImportSessionTests.CartridgeZip(("Game.NIB", image));
        using var added = await browser.SendAsync("POST", "/upload?name=Game.zip", token, bytes: archive);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        using var addedJson = JsonDocument.Parse(await added.Content.ReadAsStringAsync());
        Assert.Equal("Added", addedJson.RootElement.GetProperty("result").GetString());
        Assert.Equal(GameChecksum.Sha1(image), addedJson.RootElement.GetProperty("fileSha1").GetString());

        image[18] = 4; // A second descriptor with no track payload.
        using var rejected = await browser.SendAsync("POST", "/upload?name=Truncated.NIB", token, bytes: image);
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        using var rejectedJson = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        Assert.Equal("The NIB track table has more entries than the disk image.",
            rejectedJson.RootElement.GetProperty("result").GetString());
        Assert.Single(browser.Core.ListGames());
    }

    [Theory]
    [InlineData(".crt")]
    [InlineData(".d64")]
    [InlineData(".t64")]
    public void OpensAndRestoresWithThePrivateViceCoreWhenProvided(string extension)
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");

        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        var image = Image(extension);
        var identity = core.Import(new MemoryStream(image), "Fixture" + extension);
        string checksum = identity.FileSha1;
        using (var session = core.Start(library!, checksum))
        {
            for (int i = 0; i < 1000; i++)
                session.Step();
            Assert.True(session.Step().Width > 0);
            Assert.False(session.HasResume());
            session.SaveResume();
            Assert.True(session.HasResume());
        }
        using (var session = core.Start(library!, checksum))
        {
            Assert.True(session.HasResume());
            Assert.True(session.TryResume());
            var frame = Run(session, 150);
            Assert.True(frame.Width > 0);
            if (extension == ".d64")
                Assert.True(frame.Rgba.Span[0] > frame.Rgba.Span[2], "Resume should restore the program's red border.");
        }
        Assert.Equal(image, File.ReadAllBytes(Directory.GetFiles(root.Path, checksum + extension, SearchOption.AllDirectories)
            .Single(path => !path.Contains("saves"))));
    }

    [Fact]
    public void LiveDiskResumeSurvivesEnablingTrueDriveEmulation()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");
        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        var disk = core.Import(new MemoryStream(Disk()), "Fixture.d64");
        using (var before = core.Start(library!, disk.FileSha1))
        {
            Run(before, 1000);
            before.SaveResume();
        }
        CacheSettings(root.Path, disk.FileSha1, new { true_drive_emulation = "enabled" });
        using var after = core.Start(library!, disk.FileSha1);
        Assert.True(after.TryResume());
    }

    [Fact]
    public void LiveDiskResumeIsNotLoadedAcrossTurningOffTrueDriveEmulation()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");
        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        var disk = core.Import(new MemoryStream(Disk()), "Fixture.d64");
        using (var before = core.Start(library!, disk.FileSha1))
        {
            Run(before, 1000);
            before.SaveResume();
        }
        CacheSettings(root.Path, disk.FileSha1, new { true_drive_emulation = "disabled" });
        using var after = core.Start(library!, disk.FileSha1);
        Assert.False(after.TryResume());
    }

    [Fact]
    public void ReplaysTheOriginalDiskWithoutPersistingWorkingCopyWrites()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");

        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        byte[] image = Disk();
        string checksum = core.Import(new MemoryStream(image), "Fixture.d64").FileSha1;
        string save = Path.Combine(root.Path, "saves", checksum + ".d64");
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        File.WriteAllBytes(save, [.. image.AsSpan(0, image.Length - 1), 42]);

        var recording = new NesRecording("VICE x64sc", "", 0, 1, [], []);
        string sessions = Path.Combine(root.Path, "cache", "sessions");
        using (var session = core.OpenReplay(library!, checksum, recording))
        {
            string copy = Assert.Single(Directory.GetFiles(sessions, "*.d64", SearchOption.AllDirectories));
            Assert.Equal(image, File.ReadAllBytes(copy));
            Assert.True(session.Step().Width > 0);
            using var working = File.OpenWrite(copy);
            working.Seek(-1, SeekOrigin.End);
            working.WriteByte(43);
        }

        Assert.Equal(42, File.ReadAllBytes(save)[^1]);
        Assert.Empty(Directory.GetFiles(sessions, "*.d64", SearchOption.AllDirectories));
    }

    [Fact]
    public void UsesCachedC64SettingsForTheExactRelease()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");
        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        // The cartridge makes the border green for Left on CIA port B (joystick 1), red for port A.
        byte[] image = Cartridge([
            0x78, 0xa9, 0, 0x8d, 2, 0xdc, 0x8d, 3, 0xdc,
            0xad, 0, 0xdc, 0x29, 4, 0xf0, 11, 0xad, 1, 0xdc, 0x29, 4, 0xf0, 8,
            0xa9, 0, 0xf0, 6, 0xa9, 2, 0xd0, 2, 0xa9, 5, 0x8d, 0x20, 0xd0, 0x4c, 0x12, 0x80,
        ]);
        var known = core.Import(new MemoryStream(image), "Known.crt");
        image[^1] = 1;
        var unknown = core.Import(new MemoryStream(image), "Other.crt");
        CacheSettings(root.Path, known.FileSha1, new { joystick_port = "port_1", video_standard = "ntsc" });
        using (var session = core.Start(library!, known.FileSha1))
        {
            Assert.InRange(session.FramesPerSecond, 59, 61);
            Run(session, 90);
            byte[] green = Run(session, 12, NesButtons.Left).Rgba.Span[..3].ToArray();
            Assert.True(green[1] > green[0], $"Joystick port 1 should produce green, got {Convert.ToHexString(green)}.");
        }
        using (var session = core.Start(library!, unknown.FileSha1))
        {
            Assert.InRange(session.FramesPerSecond, 49, 51);
            Run(session, 90);
            byte[] red = Run(session, 12, NesButtons.Left).Rgba.Span[..3].ToArray();
            Assert.True(red[0] > red[1], $"Joystick port 2 should produce red, got {Convert.ToHexString(red)}.");
        }
    }

    [Fact]
    public void ForwardsTypingAndTheReleaseStartKeyToVice()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");
        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        // Poll GET and use red for A or green for F7, whose PETSCII code is 136.
        byte[] image = Tape(BasicProgram(
            [0xa1, .. "A$:"u8, 0x8b, .. "A$"u8, 0xb2, .. "\"A\""u8, 0xa7, 0x97, .. "53280,2"u8],
            [0x8b, .. "A$"u8, 0xb2, 0xc7, .. "(136)"u8, 0xa7, 0x97, .. "53280,5"u8],
            [0x89, .. "10"u8]));
        var imported = core.Import(new MemoryStream(image), "Keyboard.t64");
        CacheSettings(root.Path, imported.FileSha1, new { start_key = "f7" });
        using var session = core.Start(library!, imported.FileSha1);
        Run(session, 1000);
        session.SetC64Key((uint)'a', true);
        Run(session, 6);
        session.SetC64Key((uint)'a', false);
        byte[] red = Run(session, 20).Rgba.Span[..3].ToArray();
        Assert.True(red[0] > red[1], $"Typing A should produce red, got {Convert.ToHexString(red)}.");
        session.Step(NesButtons.Start);
        byte[] green = Run(session, 20).Rgba.Span[..3].ToArray();
        Assert.True(green[1] > green[0], $"Start mapped to F7 should produce green, got {Convert.ToHexString(green)}.");
    }

    [Fact]
    public async Task PlayingFromATapeRecordingRestoresTheProgramAndAcceptsLiveInput()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");
        using var root = new Scratch();
        string document = string.Empty;
        using var core = new NesCore(root.Path, transport: new NesSavepointTests.Transport(_ => NesSavepointTests.Json(document)));
        var cancellation = TestContext.Current.CancellationToken;
        await core.SetCatalogConsentAsync(true, cancellation);
        // Poll GET and turn the border red when the live player types A.
        byte[] image = Tape(BasicProgram(
            [0xa1, .. "A$:"u8, 0x8b, .. "A$"u8, 0xb2, .. "\"A\""u8, 0xa7, 0x97, .. "53280,2"u8],
            [0x89, .. "10"u8]));
        var game = core.Import(new MemoryStream(image), "Keyboard.t64");
        const int frame = 1020;
        double videoSeconds;
        byte[] picture;
        using (var recorded = core.Open(library!, game.FileSha1, ownSaveDirectory: true, replay: true))
        {
            Run(recorded, frame);
            videoSeconds = (frame - 1) / recorded.FramesPerSecond;
            picture = recorded.ReplayPicture().Rgba.ToArray();
            document = NesSavepointTests.Document($"[[0,{frame}]]",
                NesSavepointTests.Checkpoints((frame, Convert.ToHexStringLower(recorded.PictureSha1()))),
                frames: frame, videoStart: 1, version: recorded.CoreVersion, coreName: recorded.CoreName);
        }
        using var savepoint = await core.CreateSavepointAsync(library!, game.FileSha1, NesSavepointTests.Id,
            videoSeconds, cancellationToken: cancellation);
        Assert.Equal(picture, savepoint.Picture.Rgba.ToArray());
        using var live = core.Start(library!, game.FileSha1, savepoint);
        live.SetC64Key((uint)'a', true);
        Run(live, 6);
        live.SetC64Key((uint)'a', false);
        byte[] red = Run(live, 20).Rgba.Span[..3].ToArray();
        Assert.True(red[0] > red[1] && red[0] > red[2], $"Typing A should produce red, got {Convert.ToHexString(red)}.");
    }

    [Fact]
    public void SendsSpaceForReleaseSelectAndKeepsExistingResume()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");
        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        // Poll GET and change the border to red when Space reaches the game.
        byte[] image = Tape(BasicProgram(
            [0xa1, .. "A$:"u8, 0x8b, .. "A$"u8, 0xb2, 0xc7, .. "(32)"u8, 0xa7, 0x97, .. "53280,2"u8],
            [0x89, .. "10"u8]));
        var imported = core.Import(new MemoryStream(image), "Keyboard.t64");
        using (var before = core.Start(library!, imported.FileSha1))
        {
            Run(before, 1000);
            Assert.False(before.HasC64SelectKey);
            before.SaveResume();
        }

        CacheSettings(root.Path, imported.FileSha1, new { select_key = "space" });
        using var session = core.Start(library!, imported.FileSha1);
        Assert.True(session.HasC64SelectKey);
        var idle = Run(session, 1000).Rgba.Span[..3].ToArray();

        session.Step(NesButtons.Select);
        var red = Run(session, 20).Rgba.Span[..3].ToArray();
        Assert.False(idle.AsSpan().SequenceEqual(red), "Select should change the BASIC program's border color.");
        Assert.True(red[0] > red[1] && red[0] > red[2],
            $"Select mapped to Space should produce red, got {Convert.ToHexString(red)}.");
        Assert.True(session.TryResume());
    }

    [Fact]
    public void PressesMappedKeysAndTapsTheSelectKeyInPlayAndReplay()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");
        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        // Poll GET and use green for F2, whose PETSCII code is 137, or red for Return.
        byte[] image = Tape(BasicProgram(
            [0xa1, .. "A$:"u8, 0x8b, .. "A$"u8, 0xb2, 0xc7, .. "(137)"u8, 0xa7, 0x97, .. "53280,5"u8],
            [0x8b, .. "A$"u8, 0xb2, 0xc7, .. "(13)"u8, 0xa7, 0x97, .. "53280,2"u8],
            [0x89, .. "10"u8]));
        var imported = core.Import(new MemoryStream(image), "Keyboard.t64");
        var overrides = new Dictionary<string, string> { ["y_action"] = "f2", ["select_key"] = "return" };
        CacheSettings(root.Path, imported.FileSha1, overrides);
        using (var session = core.Start(library!, imported.FileSha1))
        {
            Run(session, 1000);
            Run(session, 6, NesButtons.Y);
            byte[] green = Run(session, 20).Rgba.Span[..3].ToArray();
            Assert.True(green[1] > green[0], $"Y mapped to F2 should produce green, got {Convert.ToHexString(green)}.");
            session.Step(NesButtons.Select);
            byte[] red = Run(session, 20).Rgba.Span[..3].ToArray();
            Assert.True(red[0] > red[1], $"Select mapped to Return should produce red, got {Convert.ToHexString(red)}.");
        }
        var recording = new NesRecording("VICE x64sc", "", 0, 1, [], [], overrides);
        using var replay = core.OpenReplay(library!, imported.FileSha1, recording);
        Run(replay, 1000);
        string idle = Convert.ToHexString(replay.PictureSha1());
        Run(replay, 6, NesButtons.Y);
        Run(replay, 20);
        string afterY = Convert.ToHexString(replay.PictureSha1());
        Run(replay, 3, NesButtons.Select);
        Run(replay, 20);
        string afterSelect = Convert.ToHexString(replay.PictureSha1());
        Run(replay, 20);
        Assert.Equal(afterSelect, Convert.ToHexString(replay.PictureSha1()));
        Assert.Equal(3, new[] { idle, afterY, afterSelect }.Distinct().Count());
    }

    [Fact]
    public void QuittingKeepsTheGamesDiskWritesWithoutCreatingAResumeState()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");
        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        byte[] command = [0x9f, .. "2,8,2,\"ARCADARY,S,W\":"u8, 0x98, .. "2,\"C64\":"u8, 0xa0, (byte)'2'];
        byte[] image = Disk([(byte)(0x0801 + command.Length + 5), 8, 10, 0, .. command, 0, 0, 0]);
        var imported = core.Import(new MemoryStream(image), "Writable.d64");
        string prefix = Path.Combine(root.Path, "saves", imported.FileSha1);
        using (var game = core.Start(library!, imported.FileSha1))
        {
            Run(game, 1800);
            Assert.True(File.ReadAllBytes(prefix + ".d64").AsSpan().IndexOf("ARCADARY"u8) >= 0);
            Assert.False(File.Exists(prefix + ".state"));
        }
        byte[] saved = File.ReadAllBytes(prefix + ".d64");
        Assert.True(saved.AsSpan().IndexOf("ARCADARY"u8) >= 0);
        Assert.False(File.Exists(prefix + ".state"));
        Assert.Equal(image, File.ReadAllBytes(Path.Combine(root.Path, "library", imported.FileSha1 + ".d64")));
    }

    [Fact]
    public void FailedFinalDiskWriteKeepsTheWorkingCopy()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");
        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        var imported = core.Import(new MemoryStream(Disk()), "Writable.d64");
        var game = core.Start(library!, imported.FileSha1);
        game.Step();
        string copy = Assert.Single(Directory.GetFiles(Path.Combine(root.Path, "cache", "sessions"), "*.d64", SearchOption.AllDirectories));
        using (var working = File.OpenWrite(copy))
        {
            working.Seek(-1, SeekOrigin.End);
            working.WriteByte(42);
        }
        Directory.CreateDirectory(Path.Combine(root.Path, "saves", imported.FileSha1 + ".d64"));
        Assert.ThrowsAny<IOException>(game.Dispose);
        Assert.Equal(42, File.ReadAllBytes(copy)[^1]);
    }

    [Fact]
    public void ConvertsNibToPrivateG64AndKeepsTheOriginal()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_VICE");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_VICE to the private VICE x64sc build.");

        using var root = new Scratch();
        using var core = new NesCore(root.Path);
        byte[] image = NibDisk();
        var imported = core.Import(new MemoryStream(image), "Game.nib");
        string disk = Path.Combine(root.Path, "saves", imported.FileSha1 + ".g64");
        using (var game = core.Start(library!, imported.FileSha1))
            Assert.True(Run(game, 100).Width > 0);

        byte[] converted = File.ReadAllBytes(disk);
        C64Media.ValidateWritableDisk(converted, ".g64");
        using (var game = core.Start(library!, imported.FileSha1))
            Assert.True(Run(game, 100).Width > 0);
        Assert.Equal(converted, File.ReadAllBytes(disk));
        Assert.Equal(image, File.ReadAllBytes(Path.Combine(root.Path, "library", imported.FileSha1 + ".nib")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(root.Path, "cache", "sessions")));
    }

    private static NesFrame Run(NesSession session, int frames, NesButtons buttons = NesButtons.None)
    {
        NesFrame frame = default;
        for (int i = 0; i < frames; i++)
            frame = session.Step(buttons);
        return frame;
    }

    internal static void CacheSettings(string directory, string fileSha1, object overrides, string system = "c64")
    {
        File.WriteAllText(Path.Combine(directory, "settings.json"), """{"CatalogConsent":true}""");
        var cache = Directory.CreateDirectory(Path.Combine(directory, "cache", "documents"));
        void Write(string route, object value)
        {
            string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"https://api.arcadary.org/v1/{route}.json")));
            File.WriteAllText(Path.Combine(cache.FullName, key + ".cache"), "\"test\"\n" + JsonSerializer.Serialize(value));
        }
        Write("files/" + fileSha1, new { sha1 = fileSha1, system, game_id = "fixture" });
        Write("games/fixture", new { id = "fixture", title = "Fixture", releases = new[] {
            new { system, input_overrides = overrides, files = new[] { new { sha1 = fileSha1 } } }
        } });
    }

    private static byte[] Image(string extension) => extension switch
    {
        ".crt" => Cartridge(),
        ".d64" => Disk(),
        ".t64" => Tape(),
        ".tap" => PulseTape(),
        ".g64" => GcrDisk(),
        ".nib" => NibDisk(),
        _ => throw new ArgumentOutOfRangeException(nameof(extension)),
    };

    private static byte[] Cartridge(byte[]? code = null)
    {
        var image = new byte[64 + 16 + 8192];
        "C64 CARTRIDGE   "u8.CopyTo(image);
        image[19] = 64;
        image[20] = 1;
        image[25] = 1;
        "CHIP"u8.CopyTo(image.AsSpan(64));
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(68), 16 + 8192);
        image[76] = 0x80;
        image[78] = 0x20;
        new byte[] { 9, 0x80, 9, 0x80, 0xc3, 0xc2, 0xcd, 0x38, 0x30 }.CopyTo(image, 80);
        (code ?? [0xee, 0x20, 0xd0, 0x4c, 9, 0x80]).CopyTo(image, 89);
        return image;
    }

    private static byte[] BankedCartridge(int hardware, (int Bank, int Address)[] chips, int chipType = 0)
    {
        const int packetSize = 16 + 8192;
        var image = new byte[64 + chips.Length * packetSize];
        "C64 CARTRIDGE   "u8.CopyTo(image);
        image[19] = 64;
        image[20] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(image.AsSpan(22), (ushort)hardware);
        for (int i = 0; i < chips.Length; i++)
        {
            var packet = image.AsSpan(64 + i * packetSize);
            "CHIP"u8.CopyTo(packet);
            BinaryPrimitives.WriteUInt32BigEndian(packet[4..], packetSize);
            BinaryPrimitives.WriteUInt16BigEndian(packet[8..], (ushort)chipType);
            BinaryPrimitives.WriteUInt16BigEndian(packet[10..], (ushort)chips[i].Bank);
            BinaryPrimitives.WriteUInt16BigEndian(packet[12..], (ushort)chips[i].Address);
            BinaryPrimitives.WriteUInt16BigEndian(packet[14..], 8192);
        }
        return image;
    }

    // 10 POKE 53280,2: GOTO 10
    private static byte[] Basic() =>
        [20, 8, 10, 0, 0x97, 32, 53, 51, 50, 56, 48, 44, 50, 58, 0x89, 32, 49, 48, 0, 0, 0];

    private static byte[] Disk(byte[]? program = null)
    {
        var image = new byte[174848];
        int bam = 357 * 256;
        image[bam] = 18;
        image[bam + 1] = 1;
        image[bam + 2] = 0x41;
        for (int track = 1; track <= 35; track++)
        {
            int sectors = track <= 17 ? 21 : track <= 24 ? 19 : track <= 30 ? 18 : 17;
            int bitmap = (1 << sectors) - 1;
            if (track == 1) bitmap &= ~1;
            if (track == 18) bitmap &= ~3;
            int entry = bam + track * 4;
            image[entry] = (byte)System.Numerics.BitOperations.PopCount((uint)bitmap);
            image[entry + 1] = (byte)bitmap;
            image[entry + 2] = (byte)(bitmap >> 8);
            image[entry + 3] = (byte)(bitmap >> 16);
        }
        int directory = bam + 256;
        image[directory + 1] = 255;
        image[directory + 2] = 0x82;
        image[directory + 3] = 1;
        "FIXTURE"u8.CopyTo(image.AsSpan(directory + 5));
        image.AsSpan(directory + 12, 9).Fill(0xa0);
        image[directory + 30] = 1;
        program ??= Basic();
        image[1] = (byte)(program.Length + 3);
        image[2] = 1;
        image[3] = 8;
        program.CopyTo(image, 4);
        return image;
    }

    internal static byte[] Tape(byte[]? program = null)
    {
        program ??= Basic();
        var image = new byte[96 + program.Length];
        "C64 tape image file"u8.CopyTo(image);
        image[33] = image[34] = image[36] = 1;
        image[64] = 1;
        image[65] = 0x82;
        image[66] = 1;
        image[67] = 8;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(68), (ushort)(0x0801 + program.Length));
        image[72] = 96;
        "FIXTURE"u8.CopyTo(image.AsSpan(80));
        image.AsSpan(87, 9).Fill(32);
        program.CopyTo(image, 96);
        return image;
    }

    private static byte[] BasicProgram(params byte[][] lines)
    {
        using var program = new MemoryStream();
        for (int i = 0; i < lines.Length; i++)
        {
            byte[] text = lines[i];
            int link = 0x0801 + (int)program.Length + text.Length + 5;
            program.Write([(byte)link, (byte)(link >> 8), (byte)((i + 1) * 10), 0]);
            program.Write(text);
            program.WriteByte(0);
        }
        program.Write([0, 0]);
        return program.ToArray();
    }

    private static byte[] PulseTape()
    {
        var image = new byte[24];
        "C64-TAPE-RAW"u8.CopyTo(image);
        image[12] = 1;
        image[16] = 4;
        image[21] = 0xff;
        return image;
    }

    private static byte[] GcrDisk()
    {
        var image = new byte[20 + 2 + 8000];
        "GCR-1541"u8.CopyTo(image);
        image[9] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(10), 8000);
        image[12] = 20;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(20), 7000);
        return image;
    }

    private static byte[] NibDisk()
    {
        var image = new byte[256 + 8192];
        "MNIB-1541-RAW\u0001"u8.CopyTo(image);
        image[16] = 2;
        image[17] = 3;
        image.AsSpan(256).Fill(0x55);
        return image;
    }

    private sealed class Scratch : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("arcadary-c64-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

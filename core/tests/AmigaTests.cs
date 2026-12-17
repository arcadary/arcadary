#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

[Collection("NES sessions")]
public sealed class AmigaTests
{
    [Fact]
    public async Task UnknownExactKickstartRequiresAnUpdateOnlyWithCatalogConsent()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var data = Directory.CreateTempSubdirectory("arcadary-amiga-");
        try
        {
            byte[] image = new byte[880 * 1024];
            var catalog = new Catalog(GameChecksum.Sha1(image), "\"a4000-3.1\"");
            using var core = new NesCore(data.FullName, transport: catalog);
            string sha1 = core.Import(new MemoryStream(image), "Game.adf").FileSha1;
            const string unusedCorePath = "unused-core";

            var offline = Assert.Throws<AmigaFirmwareException>(() => core.Start(unusedCorePath, sha1));
            Assert.Contains("A500 Kickstart 1.3 (rev 34.005) ROM is missing", offline.Message);
            Assert.Equal(0, catalog.Requests);

            await core.SetCatalogConsentAsync(true, cancellation);
            Assert.Equal("a4000-3.1", (await core.LookupAsync(sha1, cancellation))?.MatchedRelease?.Kickstart);
            var unsupported = Assert.Throws<AmigaFirmwareException>(() => core.Start(unusedCorePath, sha1));
            Assert.Contains("Update the launcher", unsupported.Message);

            await core.SetCatalogConsentAsync(false, cancellation);
            var optedOut = Assert.Throws<AmigaFirmwareException>(() => core.Start(unusedCorePath, sha1));
            Assert.Equal(offline.Message, optedOut.Message);
            Assert.Equal(2, catalog.Requests);
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void AmigaMappingsAreExplicitAndIsolatedByRelease()
    {
        var settings = new Dictionary<string, string> {
            ["start_action"] = "mouse_left", ["select_action"] = "space",
            ["a_action"] = "f1", ["b_action"] = "return", ["l2_action"] = "fire",
            ["r3_action"] = "unknown", ["reset_action"] = "f1"
        };
        var profile = AmigaDisk.ProfileFor("a500-1.3", settings);
        var map = AmigaDisk.CoreOptions(profile, 2).ToDictionary(o => o.Key, o => o.Value);
        Assert.Equal("RETROK_F1", map["puae_mapper_b"]);
        Assert.Equal("RETROK_RETURN", map["puae_mapper_a"]);
        Assert.Equal("MOUSE_LEFT_BUTTON", map["puae_mapper_start"]);
        Assert.Equal("RETROK_SPACE", map["puae_mapper_select"]);
        Assert.Equal("JOYSTICK_FIRE", map["puae_mapper_l2"]);
        Assert.Equal("TOGGLE_VKBD", map["puae_mapper_r3"]);
        Assert.DoesNotContain("puae_mapper_reset", map.Keys);
        Assert.Equal(NesButtons.Start | NesButtons.Select | NesButtons.A | NesButtons.B | NesButtons.L2, profile.Bindings.Enabled);
        Assert.Contains(("puae_mapper_start", "---"), AmigaDisk.CoreOptions(AmigaDisk.ProfileFor(null)));
        Assert.Contains(("puae_mapper_x", "RETROK_SPACE"), AmigaDisk.CoreOptions(AmigaDisk.ProfileFor(null)));
    }

    [Fact]
    public void RecordingsCarryTheReleaseDiskSetDriveCountAndButtonActions()
    {
        string[] disks = Enumerable.Range(1, 5).Select(disk => new string((char)('0' + disk), 40)).ToArray();
        NesRecording Parse(object setup) => NesRecording.Parse(JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = "recording-1", core = new { name = "PUAE", version = "test" }, frames = 1, video_start = 0,
            inputs = new[] { new[] { 0, 1 } }, checkpoints = new[] { new { frame = 1, picture_sha1 = disks[0] } },
            input_overrides = new Dictionary<string, string> { ["y_action"] = "f1" }, amiga_setup = setup,
        }), "recording-1");

        var recording = Parse(new { kickstart = "a500-1.3", disk_sha1s = disks, drive_count = 4 });
        Assert.Equal(4, recording.AmigaSetup!.Drives);
        Assert.Equal("f1", recording.InputOverrides!["y_action"]);
        Assert.Equal(1, Parse(new { kickstart = "a500-1.3", disk_sha1s = disks, drive_count = 1 }).AmigaSetup!.Drives);
        Assert.Equal(2, Parse(new { kickstart = "a500-1.3", disk_sha1s = disks[..2] }).AmigaSetup!.Drives);
        Assert.Throws<InvalidDataException>(() => Parse(new { kickstart = "a500-1.3", disk_sha1s = disks, drive_count = 2 }));
        Assert.Throws<InvalidDataException>(() => Parse(new { kickstart = "a500-1.3", disk_sha1s = disks }));

        var reference = JsonSerializer.Deserialize<NesAmigaRecordingSetup>(
            $$"""{"kickstart":"a500-1.3","disk_sha1s":["{{disks[0]}}","{{disks[1]}}"],"drive_count":1}""",
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;
        Assert.True(reference.IsValid());
        Assert.Equal(1, reference.Drives);
    }

    [Theory]
    [InlineData("a500-1.3", "A500", "kick34005.A500", "A500 Kickstart 1.3 (rev 34.005)")]
    [InlineData("a500plus-2.04", "A500PLUS", "kick37175.A500", "A500+ Kickstart 2.04 (rev 37.175)")]
    [InlineData("a1200-3.1", "A1200OG", "kick40068.A1200", "A1200 Kickstart 3.1 (rev 40.068)")]
    public void CatalogKickstartValuesSelectTheirPuaeModelAndRom(string kickstart, string model, string rom, string requirement)
    {
        var profile = AmigaDisk.ProfileFor(kickstart);
        Assert.Equal(requirement, profile.Requirement);
        var options = AmigaDisk.CoreOptions(profile).ToDictionary(option => option.Key, option => option.Value);
        Assert.Equal(model, options["puae_model"]);
        Assert.Equal(rom, options["puae_kickstart"]);
        Assert.Equal("PAL", options["puae_video_standard"]);
        Assert.Equal("85", options["puae_floppy_sound"]);
        Assert.Equal("internal", options["puae_floppy_sound_type"]);
        Assert.Equal("enabled", options["puae_floppy_sound_empty_mute"]);
    }

    [Theory]
    [InlineData("\"a500plus-2.04\"", "kick37175.A500", "A500+ Kickstart 2.04 (rev 37.175)")]
    [InlineData("\"a1200-3.1\"", "kick40068.A1200", "A1200 Kickstart 3.1 (rev 40.068)")]
    public async Task CatalogKickstartNamesItsOwnRomWhenMissingOrInvalid(string kickstartJson, string rom, string requirement)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var data = Directory.CreateTempSubdirectory("arcadary-amiga-");
        try
        {
            byte[] image = new byte[880 * 1024];
            var catalog = new Catalog(GameChecksum.Sha1(image), kickstartJson);
            using var core = new NesCore(data.FullName, transport: catalog);
            string sha1 = core.Import(new MemoryStream(image), "Game.adf").FileSha1;
            await core.SetCatalogConsentAsync(true, cancellation);
            await core.LookupAsync(sha1, cancellation);
            const string unusedCorePath = "unused-core";

            var missing = Assert.Throws<AmigaFirmwareException>(() => core.Start(unusedCorePath, sha1));
            Assert.Contains($"{requirement} ROM is missing", missing.Message);

            string system = Directory.CreateDirectory(Path.Combine(data.FullName, "saves", "puae", "system")).FullName;
            File.WriteAllBytes(Path.Combine(system, rom), new byte[512 * 1024]);
            var invalid = Assert.Throws<AmigaFirmwareException>(() => core.Start(unusedCorePath, sha1));
            Assert.Contains("Amiga Kickstart ROM is invalid", invalid.Message);
            Assert.Contains(requirement, invalid.Message);
        }
        finally { data.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("null", true)]
    [InlineData("\"a1200-3.1\"", false)]
    [InlineData("\"a500-1.3\"", true)]
    public async Task LaunchNamesTheRequiredRomForMissingAndInvalidFirmware(string? kickstartJson, bool hasExactRelease)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var data = Directory.CreateTempSubdirectory("arcadary-amiga-");
        try
        {
            byte[] image = new byte[880 * 1024];
            var catalog = new Catalog(GameChecksum.Sha1(image), kickstartJson, hasExactRelease);
            using var core = new NesCore(data.FullName, transport: catalog);
            string sha1 = core.Import(new MemoryStream(image), "Game.adf").FileSha1;
            await core.SetCatalogConsentAsync(true, cancellation);
            var lookup = Assert.IsType<NesCatalogLookup>(await core.LookupAsync(sha1, cancellation));
            Assert.Equal(hasExactRelease, lookup.MatchedRelease is not null);
            const string unusedCorePath = "unused-core";

            var missing = Assert.Throws<AmigaFirmwareException>(() => core.Start(unusedCorePath, sha1));
            Assert.Contains("A500 Kickstart 1.3 (rev 34.005) ROM is missing", missing.Message);
            Assert.Contains("Add games", missing.Message);

            string system = Directory.CreateDirectory(Path.Combine(data.FullName, "saves", "puae", "system")).FullName;
            File.WriteAllBytes(Path.Combine(system, "kick34005.A500"), new byte[256 * 1024]);
            var invalid = Assert.Throws<AmigaFirmwareException>(() => core.Start(unusedCorePath, sha1));
            Assert.Contains("Amiga Kickstart ROM is invalid", invalid.Message);
            Assert.Contains("A500 Kickstart 1.3 (rev 34.005)", invalid.Message);
            Assert.Contains("Add games", invalid.Message);
            Assert.Equal(2, catalog.Requests);
        }
        finally { data.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A500WritesToThePrivateDiskAndReopensWithTheWrite(bool useCatalog)
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_PUAE");
        string? rom = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART13");
        Assert.SkipUnless(File.Exists(library) && File.Exists(rom),
            "Set ARCADARY_TEST_PUAE and ARCADARY_TEST_KICKSTART13 to a local core and A500 ROM.");

        var data = Directory.CreateTempSubdirectory("arcadary-amiga-");
        try
        {
            string system = Directory.CreateDirectory(Path.Combine(data.FullName, "saves", "puae", "system")).FullName;
            File.Copy(rom!, Path.Combine(system, "kick34005.A500"));
            byte[] image = DiskThatWritesASector();
            var catalog = new Catalog(GameChecksum.Sha1(image), "\"a500-1.3\"");
            using var core = new NesCore(data.FullName, transport: catalog);
            string sha1 = core.Import(new MemoryStream(image), "Write test.adf").FileSha1;
            string file = sha1 + ".adf";
            if (useCatalog)
            {
                var cancellation = TestContext.Current.CancellationToken;
                await core.SetCatalogConsentAsync(true, cancellation);
                Assert.Equal("a500-1.3", (await core.LookupAsync(sha1, cancellation))?.MatchedRelease?.Kickstart);
            }

            using (var session = core.Start(library!, sha1))
            {
                Assert.InRange(session.FramesPerSecond, 49.5, 50.5);
                // The synthetic boot block never plays audio. Only the floppy drive should be audible.
                bool heardDrive = false;
                for (int frame = 0; frame < 1000; frame++)
                    heardDrive |= session.Step().StereoPcm.Span.ContainsAnyExcept((short)0);
                Assert.True(heardDrive, "Expected floppy sounds during disk access.");

                byte[] gameFrame = session.Step().Rgba.ToArray();
                session.Step(NesButtons.Select);
                Assert.Equal(gameFrame, session.Step().Rgba.ToArray());

                session.Step(NesButtons.R3);
                Assert.False(gameFrame.AsSpan().SequenceEqual(session.Step().Rgba.Span));
                session.Step(NesButtons.R3);
                Assert.Equal(gameFrame, session.Step().Rgba.ToArray());
            }

            byte[] saved = File.ReadAllBytes(Path.Combine(data.FullName, "saves", file));
            Assert.Equal(image[512..1024], saved[1024..1536]);
            Assert.Equal(image, File.ReadAllBytes(Path.Combine(data.FullName, "library", file)));
            Assert.False(File.Exists(Path.Combine(data.FullName, "saves", sha1 + ".state")));

            using (core.Start(library!, sha1))
            {
                string workingFile = Directory.EnumerateFiles(Path.Combine(data.FullName, "cache", "sessions"),
                    file, SearchOption.AllDirectories).Single();
                Assert.Equal(saved, File.ReadAllBytes(workingFile));
            }
            Assert.Equal(useCatalog ? 2 : 0, catalog.Requests);
        }
        finally { data.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("a500plus-2.04", "ARCADARY_TEST_KICKSTART204_A500PLUS", "kick37175.A500")]
    [InlineData("a1200-3.1", "ARCADARY_TEST_KICKSTART31_A1200", "kick40068.A1200")]
    public async Task CatalogKickstartBootsTheDiskOnItsModel(string kickstart, string romVariable, string romFile)
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_PUAE");
        string? rom = Environment.GetEnvironmentVariable(romVariable);
        Assert.SkipUnless(File.Exists(library) && File.Exists(rom),
            $"Set ARCADARY_TEST_PUAE and {romVariable} to a local core and {kickstart} ROM.");

        var cancellation = TestContext.Current.CancellationToken;
        var data = Directory.CreateTempSubdirectory("arcadary-amiga-");
        try
        {
            string system = Directory.CreateDirectory(Path.Combine(data.FullName, "saves", "puae", "system")).FullName;
            File.Copy(rom!, Path.Combine(system, romFile));
            byte[] image = DiskThatWritesASector();
            var catalog = new Catalog(GameChecksum.Sha1(image), $"\"{kickstart}\"");
            using var core = new NesCore(data.FullName, transport: catalog);
            string sha1 = core.Import(new MemoryStream(image), "Write test.adf").FileSha1;
            await core.SetCatalogConsentAsync(true, cancellation);
            Assert.Equal(kickstart, (await core.LookupAsync(sha1, cancellation))?.MatchedRelease?.Kickstart);

            using (var session = core.Start(library!, sha1))
            {
                Assert.InRange(session.FramesPerSecond, 49.5, 50.5);
                for (int frame = 0; frame < 1000; frame++)
                    session.Step();
            }

            byte[] saved = File.ReadAllBytes(Path.Combine(data.FullName, "saves", sha1 + ".adf"));
            Assert.Equal(image[512..1024], saved[1024..1536]);
        }
        finally { data.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MultiDiskLaunchUsesTheReleaseDriveLayoutAndIsolatesWrites(int drives)
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_PUAE");
        string? rom = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART13");
        Assert.SkipUnless(File.Exists(library) && File.Exists(rom), "Requires local PUAE and A500 ROM.");
        var data = Directory.CreateTempSubdirectory("arcadary-amiga-");
        try
        {
            string system = Directory.CreateDirectory(Path.Combine(data.FullName, "saves", "puae", "system")).FullName;
            File.Copy(rom!, Path.Combine(system, "kick34005.A500"));
            byte[] boot = DiskThatWritesASector();
            byte[] other = new byte[boot.Length];
            string second = GameChecksum.Sha1(other);
            var catalog = new Catalog(GameChecksum.Sha1(boot), null, second: second, drives: drives);
            using var core = new NesCore(data.FullName, transport: catalog);
            string first = core.Import(new MemoryStream(boot), "Boot.adf").FileSha1;
            var cancellation = TestContext.Current.CancellationToken;
            await core.SetCatalogConsentAsync(true, cancellation);
            await core.LookupAsync(first, cancellation);
            Assert.Contains("Missing Amiga disk", Assert.Throws<EmulatorLoadException>(() => core.Start(library!, first)).Message);
            core.Import(new MemoryStream(other), "Data.adf");
            using (var session = core.Start(library!, first))
            {
                Assert.Equal(2, session.AmigaDiskCount);
                Assert.Equal(drives, session.AmigaDriveCount);
                Assert.Throws<GameRunningException>(() => core.RemoveLibraryFile(second));
                for (int i = 0; i < 1000; i++) session.Step();
                if (drives == 1)
                {
                    session.InsertAmigaDisk(2);
                    session.Step();
                    Assert.Equal(2, session.DiskInDf0);
                    session.InsertAmigaDisk(1);
                    session.Step();
                    Assert.Equal(1, session.DiskInDf0);
                }
                else Assert.Throws<ArgumentOutOfRangeException>(() => session.InsertAmigaDisk(2));
                string path = Directory.GetFiles(Path.Combine(data.FullName, "cache"), second + ".adf", SearchOption.AllDirectories).Single();
                other[42] = 17;
                File.WriteAllBytes(path, other);
            }
            Assert.Equal(boot[512..1024], File.ReadAllBytes(Path.Combine(data.FullName, "saves", first + ".adf"))[1024..1536]);
            Assert.Equal(other, File.ReadAllBytes(Path.Combine(data.FullName, "saves", second + ".adf")));
            Assert.Equal(0, File.ReadAllBytes(Path.Combine(data.FullName, "library", second + ".adf"))[42]);
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public async Task PlayFromHereReplaysAndRestoresTwoPrivateDisks()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_PUAE");
        string? rom = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART13");
        Assert.SkipUnless(File.Exists(library) && File.Exists(rom), "Requires local PUAE and A500 ROM.");
        var data = Directory.CreateTempSubdirectory("arcadary-amiga-replay-");
        try
        {
            string system = Directory.CreateDirectory(Path.Combine(data.FullName, "saves", "puae", "system")).FullName;
            File.Copy(rom!, Path.Combine(system, "kick34005.A500"));
            byte[] boot = DiskThatWritesASector(), second = new byte[boot.Length];
            string bootHash = GameChecksum.Sha1(boot), secondHash = GameChecksum.Sha1(second);
            var setup = new NesAmigaRecordingSetup(AmigaDisk.A500Kickstart13Id, [bootHash, secondHash]);
            var recording = new NesRecording("PUAE", "test", 800, 1000, [new(NesButtons.None, 1000)], [], AmigaSetup: setup);
            var transport = new AmigaRecordingTransport();
            using var core = new NesCore(data.FullName, transport: transport);
            core.Import(new MemoryStream(boot), "Boot.adf");
            var missing = Assert.Throws<NesSavepointException>(() => core.OpenReplay(library!, bootHash, recording));
            Assert.Equal(NesSavepointFailure.MissingAmigaDisks, missing.Failure);
            core.Import(new MemoryStream(second), "Data.adf");

            var playerDisk = boot.ToArray();
            playerDisk[3000] = 17;
            string playerSave = Path.Combine(data.FullName, "saves", bootHash + ".adf");
            File.WriteAllBytes(playerSave, playerDisk);

            string startPicture, endPicture;
            byte[] expectedFrame, endFrame;
            using (var continuous = core.OpenReplay(library!, bootHash, recording))
            {
                for (int i = 0; i < 800; i++) continuous.Step();
                expectedFrame = continuous.ReplayPicture().Rgba.ToArray();
                startPicture = Convert.ToHexStringLower(continuous.PictureSha1());
                for (int i = 800; i < 1000; i++) continuous.Step();
                endPicture = Convert.ToHexStringLower(continuous.PictureSha1());
                endFrame = continuous.ReplayPicture().Rgba.ToArray();
            }

            transport.Document = JsonSerializer.Serialize(new
            {
                id = "recording-1",
                core = new { name = "PUAE", version = "test" },
                frames = 1000,
                video_start = 800,
                inputs = new[] { new[] { 0, 1000 } },
                checkpoints = new[] { new { frame = 800, picture_sha1 = startPicture }, new { frame = 1000, picture_sha1 = endPicture } },
                amiga_setup = new { kickstart = setup.Kickstart, disk_sha1s = setup.DiskSha1s },
            });
            var cancellation = TestContext.Current.CancellationToken;
            await core.SetCatalogConsentAsync(true, cancellation);
            var wrongRate = await Assert.ThrowsAsync<NesSavepointException>(() =>
                core.CreateSavepointAsync(library!, bootHash, "recording-1", 0, cancellationToken: cancellation, videoFramesPerSecond: 60));
            Assert.Equal(NesSavepointFailure.Unavailable, wrongRate.Failure);
            var savepoint = await core.CreateSavepointAsync(library!, bootHash, "recording-1", 0, cancellationToken: cancellation,
                videoFramesPerSecond: 50);
            Assert.Equal(expectedFrame, savepoint.Picture.Rgba.ToArray());
            using (var resumed = core.Start(library!, bootHash, savepoint))
            {
                Assert.Equal(2, resumed.AmigaDriveCount);
                Assert.False(resumed.CanChangeDisk);
                Assert.False(resumed.SupportsResumeState);
                Assert.False(resumed.HasResume());
                Assert.False(resumed.TryResume());
                Assert.Throws<InvalidOperationException>(() => core.Start(library!, bootHash, savepoint));
                string path = Directory.GetFiles(Path.Combine(data.FullName, "cache"), bootHash + ".adf", SearchOption.AllDirectories).Single();
                byte[] disk = File.ReadAllBytes(path);
                Assert.Equal(boot[512..1024], disk[1024..1536]);
                Assert.Equal(0, disk[3000]);
                NesFrame frame = default;
                for (int i = 800; i < 1000; i++) frame = resumed.Step();
                Assert.Equal(endFrame, frame.Rgba.ToArray());
            }
            Assert.Equal(playerDisk, File.ReadAllBytes(playerSave));
            Assert.Equal(boot, File.ReadAllBytes(Path.Combine(data.FullName, "library", bootHash + ".adf")));
            Assert.False(File.Exists(Path.Combine(data.FullName, "saves", secondHash + ".adf")));
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void PlayingAReleaseSwitchesOffTheButtonsItSetsToNone()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_PUAE");
        string? rom = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART13");
        Assert.SkipUnless(File.Exists(library) && File.Exists(rom), "Requires local PUAE and A500 ROM.");
        var data = Directory.CreateTempSubdirectory("arcadary-amiga-none-");
        try
        {
            string system = Directory.CreateDirectory(Path.Combine(data.FullName, "saves", "puae", "system")).FullName;
            File.Copy(rom!, Path.Combine(system, "kick34005.A500"));
            byte[] disk = DiskThatWritesASector();
            string sha1 = GameChecksum.Sha1(disk);
            C64Tests.CacheSettings(data.FullName, sha1,
                new Dictionary<string, string> { ["x_action"] = "none", ["y_action"] = "f1", ["r3_action"] = "none" }, "amiga");
            using var core = new NesCore(data.FullName);
            core.Import(new MemoryStream(disk), "Game.adf");
            using var session = core.Start(library!, sha1);
            Assert.Equal((true, true, false), (session.Gamepad.Replaces(PadButton.X), session.Gamepad.Replaces(PadButton.R3), session.Gamepad.Replaces(PadButton.Y)));
            Assert.Equal(NesButtons.Y, session.MappedButtons);
            Assert.False(session.RightStickKeyboard);
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public async Task PlayFromHereUsesTheRecordedButtonActionsAndDriveCountAfterTheHandoff()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_PUAE");
        string? rom = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART13");
        Assert.SkipUnless(File.Exists(library) && File.Exists(rom), "Requires local PUAE and A500 ROM.");
        var data = Directory.CreateTempSubdirectory("arcadary-amiga-actions-");
        try
        {
            string system = Directory.CreateDirectory(Path.Combine(data.FullName, "saves", "puae", "system")).FullName;
            File.Copy(rom!, Path.Combine(system, "kick34005.A500"));
            byte[] boot = DiskThatWritesASector(), second = new byte[boot.Length];
            string bootHash = GameChecksum.Sha1(boot), secondHash = GameChecksum.Sha1(second);
            var transport = new AmigaRecordingTransport();
            using var core = new NesCore(data.FullName, transport: transport);
            core.Import(new MemoryStream(boot), "Boot.adf");
            core.Import(new MemoryStream(second), "Data.adf");
            var actions = new Dictionary<string, string> { ["y_action"] = "f1", ["r3_action"] = "mouse_left", ["a_action"] = "none" };
            var setup = new NesAmigaRecordingSetup(AmigaDisk.A500Kickstart13Id, [bootHash, secondHash], DriveCount: 1);
            NesRecordingRun[] inputs = [new(NesButtons.None, 700), new(NesButtons.Y | NesButtons.R3, 100), new(NesButtons.None, 200)];

            // A replay keeps the core's pixels; a play session converts them.
            string Run(NesSession session, int from, int to, bool replay = true)
            {
                NesFrame last = default;
                for (int frame = from; frame < to; frame++)
                    last = session.Step(frame is >= 700 and < 800 ? NesButtons.Y | NesButtons.R3 : NesButtons.None);
                return replay ? Convert.ToHexStringLower(session.PictureSha1()) : Convert.ToHexStringLower(SHA1.HashData(last.Rgba.Span));
            }
            string keyboardShown, handoff, end, endRgba;
            using (var unmapped = core.OpenReplay(library!, bootHash, new NesRecording("PUAE", "test", 0, 1000, inputs, [], AmigaSetup: setup)))
            {
                Assert.Equal(NesButtons.None, unmapped.MappedButtons);
                Assert.True(unmapped.RightStickKeyboard);
                keyboardShown = Run(unmapped, 0, 1000);
            }
            using (var continuous = core.OpenReplay(library!, bootHash, new NesRecording("PUAE", "test", 0, 1000, inputs, [], actions, setup)))
            {
                Assert.Equal(NesButtons.Y | NesButtons.R3, continuous.MappedButtons);
                Assert.False(continuous.RightStickKeyboard);
                Assert.True(continuous.Gamepad.Replaces(PadButton.A));
                Assert.Equal((2, 1), (continuous.AmigaDiskCount, continuous.AmigaDriveCount));
                handoff = Run(continuous, 0, 800);
                end = Run(continuous, 800, 1000);
                endRgba = Convert.ToHexStringLower(SHA1.HashData(continuous.ReplayPicture().Rgba.Span));
            }
            // Releasing R3 opens PUAE's on-screen keyboard by default. Mapped to a mouse click, it leaves the picture alone.
            Assert.NotEqual(keyboardShown, end);

            transport.Document = JsonSerializer.Serialize(new
            {
                id = "recording-1",
                core = new { name = "PUAE", version = "test" },
                frames = 1000,
                video_start = 800,
                inputs = inputs.Select(run => new[] { (int)run.Buttons, run.Frames }),
                checkpoints = new[] { new { frame = 800, picture_sha1 = handoff }, new { frame = 1000, picture_sha1 = end } },
                input_overrides = actions,
                amiga_setup = new { kickstart = setup.Kickstart, disk_sha1s = setup.DiskSha1s, drive_count = 1 },
            });
            var cancellation = TestContext.Current.CancellationToken;
            await core.SetCatalogConsentAsync(true, cancellation);
            var savepoint = await core.CreateSavepointAsync(library!, bootHash, "recording-1", 0, cancellationToken: cancellation,
                videoFramesPerSecond: 50);
            using var resumed = core.Start(library!, bootHash, savepoint);
            Assert.Equal(NesButtons.Y | NesButtons.R3, resumed.MappedButtons);
            Assert.False(resumed.RightStickKeyboard);
            Assert.True(resumed.Gamepad.Replaces(PadButton.A));
            Assert.Equal(1, resumed.AmigaDriveCount);
            Assert.True(resumed.CanChangeDisk);
            Assert.Equal(endRgba, Run(resumed, 800, 1000, replay: false));
            resumed.InsertAmigaDisk(2);
            resumed.Step();
            Assert.Equal(2, resumed.DiskInDf0);
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public async Task RecordedShoulderPressesChangeTheDiskInDf0AsInLivePlay()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_PUAE");
        string? rom = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART13");
        Assert.SkipUnless(File.Exists(library) && File.Exists(rom), "Requires local PUAE and A500 ROM.");
        var data = Directory.CreateTempSubdirectory("arcadary-amiga-swaps-");
        try
        {
            string system = Directory.CreateDirectory(Path.Combine(data.FullName, "saves", "puae", "system")).FullName;
            File.Copy(rom!, Path.Combine(system, "kick34005.A500"));
            byte[] boot = DiskThatWritesASector(), second = new byte[boot.Length], third = new byte[boot.Length];
            third[0] = 1;
            string bootHash = GameChecksum.Sha1(boot);
            var transport = new AmigaRecordingTransport();
            using var core = new NesCore(data.FullName, transport: transport);
            core.Import(new MemoryStream(boot), "Boot.adf");
            core.Import(new MemoryStream(second), "Data.adf");
            core.Import(new MemoryStream(third), "Save.adf");
            var setup = new NesAmigaRecordingSetup(AmigaDisk.A500Kickstart13Id, [bootHash, GameChecksum.Sha1(second), GameChecksum.Sha1(third)],
                DriveCount: 1);
            NesRecordingRun[] inputs = [new(NesButtons.None, 300), new(NesButtons.L, 5), new(NesButtons.None, 295),
                new(NesButtons.R | NesButtons.L, 400), new(NesButtons.None, 100)];
            var recording = new NesRecording("PUAE", "test", 0, 1100, inputs, [], AmigaSetup: setup);

            string handoff = "", end, endRgba;
            using (var continuous = core.OpenReplay(library!, bootHash, recording))
            {
                Assert.Equal([1, 2, 3], continuous.ChangeableDisks());
                int frame = 0;
                foreach (var run in inputs)
                    for (int i = 0; i < run.Frames; i++)
                    {
                        continuous.Step(run.Buttons);
                        frame++;
                        if (frame == 300) Assert.Equal(1, continuous.DiskInDf0);
                        if (frame == 301) Assert.Equal(3, continuous.DiskInDf0);
                        if (frame == 900) handoff = Convert.ToHexStringLower(continuous.PictureSha1());
                    }
                // L1 then R1 on the same frame goes back to the same disk, and holding them changes nothing more.
                Assert.Equal(3, continuous.DiskInDf0);
                end = Convert.ToHexStringLower(continuous.PictureSha1());
                endRgba = Convert.ToHexStringLower(SHA1.HashData(continuous.ReplayPicture().Rgba.Span));
            }

            transport.Document = JsonSerializer.Serialize(new
            {
                id = "recording-1",
                core = new { name = "PUAE", version = "test" },
                frames = 1100,
                video_start = 900,
                inputs = inputs.Select(run => new[] { (int)run.Buttons, run.Frames }),
                checkpoints = new[] { new { frame = 900, picture_sha1 = handoff }, new { frame = 1100, picture_sha1 = end } },
                amiga_setup = new { kickstart = setup.Kickstart, disk_sha1s = setup.DiskSha1s, drive_count = 1 },
            });
            var cancellation = TestContext.Current.CancellationToken;
            await core.SetCatalogConsentAsync(true, cancellation);
            var savepoint = await core.CreateSavepointAsync(library!, bootHash, "recording-1", 0, cancellationToken: cancellation,
                videoFramesPerSecond: 50);
            using var resumed = core.Start(library!, bootHash, savepoint);
            Assert.Equal(3, resumed.DiskInDf0);
            NesFrame last = default;
            for (int i = 900; i < 1100; i++) last = resumed.Step();
            Assert.Equal(3, resumed.DiskInDf0);
            Assert.Equal(endRgba, Convert.ToHexStringLower(SHA1.HashData(last.Rgba.Span)));
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void SavepointsResumeExactlyAtTheVerticalBlank()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_PUAE");
        string? rom = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART13");
        Assert.SkipUnless(File.Exists(library) && File.Exists(rom), "Requires local PUAE and A500 ROM.");
        var data = Directory.CreateTempSubdirectory("arcadary-amiga-savepoints-");
        try
        {
            string system = Directory.CreateDirectory(Path.Combine(data.FullName, "saves", "puae", "system")).FullName;
            File.Copy(rom!, Path.Combine(system, "kick34005.A500"));
            using var core = new NesCore(data.FullName);
            string file = core.Import(new MemoryStream(DiskThatCountsFrames()), "Frames.adf").FileSha1;
            int[] targets = [300, 350, 400, 450];
            const int after = 20, frames = 450 + after;
            var recording = new NesRecording("PUAE", "test", 0, frames, [new(NesButtons.None, frames)], [],
                AmigaSetup: new(AmigaDisk.A500Kickstart13Id, [file]));
            var continuous = new byte[frames + 1][];
            using (var session = core.OpenReplay(library!, file, recording))
                for (int frame = 1; frame <= frames; frame++)
                {
                    session.Step();
                    continuous[frame] = SHA256.HashData(session.ReplayPicture().Rgba.Span);
                }

            var savepoints = new List<NesSavepoint>();
            using (var replay = core.OpenReplay(library!, file, recording))
                NesCore.ReplayToSavepoints(replay, file, recording, targets, savepoints.Add, _ => { }, TestContext.Current.CancellationToken);
            // A load that ran the vertical blank twice, or a frame too many, would show another count.
            foreach (var (target, savepoint) in targets.Zip(savepoints))
            {
                Assert.Equal(continuous[target], SHA256.HashData(savepoint.Picture.Rgba.Span));
                using var resumed = core.Start(library!, file, savepoint);
                for (int frame = target + 1; frame <= target + after; frame++)
                    Assert.True(continuous[frame].AsSpan().SequenceEqual(SHA256.HashData(resumed.Step().Rgba.Span)),
                        $"The savepoint at frame {target} differs from continuous play at frame {frame}.");
            }
        }
        finally { data.Delete(recursive: true); }
    }

    /// <summary>A boot block that stops the OS and DMA and counts vertical blank interrupts into COLOR00.</summary>
    private static byte[] DiskThatCountsFrames()
    {
        var image = new byte[880 * 1024];
        "DOS\0"u8.CopyTo(image);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(8), 880);
        byte[] bootCode = Convert.FromHexString(
            "4BF900DFF000" +        // lea $dff000,a5
            "3B7C7FFF009A" +        // move.w #$7fff,INTENA(a5)
            "3B7C7FFF009C" +        // move.w #$7fff,INTREQ(a5)
            "3B7C7FFF0096" +        // move.w #$7fff,DMACON(a5)
            "41FA000E21C8006C" +    // lea handler(pc),a0; move.l a0,$6c.w
            "3B7CC020009A" +        // move.w #$c020,INTENA(a5)
            "60FE" +                // bra.s *
            "52780100" +            // handler: addq.w #1,$100.w
            "3B7801000180" +        // move.w $100.w,COLOR00(a5)
            "3B7C0020009C4E73");    // move.w #$0020,INTREQ(a5); rte
        bootCode.CopyTo(image, 12);
        uint checksum = 0;
        for (int offset = 0; offset < 1024; offset += 4)
        {
            uint word = BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(offset));
            uint sum = unchecked(checksum + word);
            checksum = sum < checksum ? sum + 1 : sum;
        }
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(4), ~checksum);
        return image;
    }

    private sealed class AmigaRecordingTransport : HttpMessageHandler
    {
        public string Document { get; set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/v1/recordings/recording-1.json", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Document) });
        }
    }

    private sealed class Catalog(string sha1, string? kickstartJson, bool hasExactRelease = true,
        string? second = null, int drives = 1) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Empty(request.RequestUri!.Query);
            string releaseSha1 = hasExactRelease ? sha1 : new string('b', 40);
            string requirement = kickstartJson is null ? "" : $", \"kickstart\": {kickstartJson}";
            string layout = second is null ? "" : $", \"disk_count\":2" + (drives > 1 ? $", \"amiga_drive_count\":{drives}" : "");
            string extra = second is null ? "" : $$""", "disk_number":1},{"sha1":"{{second}}","disk_number":2""";
            string body = request.RequestUri.AbsolutePath switch
            {
                var path when path == $"/v1/files/{sha1}.json" => $$"""{"sha1":"{{sha1}}","system":"amiga","game_id":"amiga-game"}""",
                "/v1/games/amiga-game.json" => $$"""
                    {"id":"amiga-game","releases":[
                        {"system":"amiga","files":[{"sha1":"{{new string('a', 40)}}"}],"kickstart":"other-profile"},
                        {"system":"amiga","files":[{"sha1":"{{releaseSha1}}"{{extra}}}]{{requirement}}{{layout}}}
                    ]}
                    """,
                _ => throw new InvalidOperationException($"Unexpected request: {request.RequestUri}"),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static byte[] DiskThatWritesASector()
    {
        var image = new byte[880 * 1024];
        "DOS\0"u8.CopyTo(image);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(8), 880);
        // Kickstart passes trackdisk's IORequest in A1 and ExecBase in A6.
        // Set io_Data to the boot block's second sector, length to 512 and offset to 1024.
        // Call DoIO with CMD_WRITE and again with CMD_UPDATE to flush the track.
        byte[] bootCode = Convert.FromHexString(
            "244941FA01F023480028237C000002000024237C00000400002C" +
            "337C0003001C4EAEFE38224A337C0004001C4EAEFE3860FE");
        bootCode.CopyTo(image, 12);
        image.AsSpan(512, 512).Fill(0x5a);

        uint checksum = 0;
        for (int offset = 0; offset < 1024; offset += 4)
        {
            uint word = BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(offset));
            uint sum = unchecked(checksum + word);
            checksum = sum < checksum ? sum + 1 : sum;
        }
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(4), ~checksum);
        return image;
    }
}

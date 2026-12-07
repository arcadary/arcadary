#nullable enable

using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

[Collection("NES sessions")]
public sealed class SnesTests
{
    [Fact]
    public void KeepsTheExactFileAndUsesTheHeaderlessChecksumForCatalogLookup()
    {
        var data = Directory.CreateTempSubdirectory("arcadary-snes-tests-");
        try
        {
            using var core = new NesCore(data.FullName);
            byte[] rom = Cartridge();
            byte[] headered = new byte[512 + rom.Length];
            rom.CopyTo(headered, 512);

            var raw = core.Import(new MemoryStream(rom), "Synthetic.sfc");
            var copy = core.Import(new MemoryStream(headered), "Synthetic with copier header.SMC");

            Assert.Equal(GameSystem.Snes, raw.System);
            Assert.Equal(raw.FileSha1, copy.CatalogSha1);
            Assert.Equal(Convert.ToHexStringLower(SHA1.HashData(headered)), copy.FileSha1);
            Assert.Equal(headered, File.ReadAllBytes(Path.Combine(data.FullName, "library", copy.FileSha1 + ".smc")));
            Assert.All(core.ListGames(), game => Assert.Equal(GameSystem.Snes, game.System));
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void ReleaseAssignmentsFollowTheMatchedCartridgeInBsnes()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_BSNES");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_BSNES to the pinned native bsnes build.");
        var data = Directory.CreateTempSubdirectory("arcadary-snes-bindings-");
        try
        {
            using var core = new NesCore(data.FullName);
            byte[] rom = Cartridge();
            // Report the SNES A bit alone through the fixture's backdrop colour.
            Array.Fill(rom, (byte)0xEA, Array.IndexOf(rom, (byte)0x0D), 3);
            rom[Array.IndexOf(rom, (byte)0x29) + 1] = 0x80;
            var mapped = core.Import(new MemoryStream(rom), "Mapped.sfc");
            rom[0x1000] = 1;
            var ordinary = core.Import(new MemoryStream(rom), "Ordinary.sfc");
            File.WriteAllText(Path.Combine(data.FullName, "settings.json"), """{"CatalogConsent":true}""");

            void Cache(string route, object value)
            {
                string key = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                    $"https://api.arcadary.org/v1/{route}.json")));
                var dir = Directory.CreateDirectory(Path.Combine(data.FullName, "cache", "documents"));
                File.WriteAllText(Path.Combine(dir.FullName, key + ".cache"), "\"test\"\n" + System.Text.Json.JsonSerializer.Serialize(value));
            }

            var bindings = new { pad_south = "a", pad_east = "b", pad_lt = "l", pad_rt = "r" };
            Cache("files/" + mapped.FileSha1, new { sha1 = mapped.FileSha1, system = "snes", game_id = "mapped" });
            Cache("games/mapped", new { id = "mapped", title = "Mapped", releases = new[] {
                new { system = "snes", input_overrides = bindings, files = new[] { new { sha1 = mapped.FileSha1 } } }
            } });
            using (var session = core.Start(library!, mapped.FileSha1))
            {
                var pad = session.SnesBindings;
                Assert.Equal(NesButtons.A, pad.South.Input);
                Assert.Equal(NesButtons.B, pad.East.Input);
                Assert.Equal(NesButtons.L, pad.LeftTrigger.Input);
                Assert.Equal(pad.LeftBumper.Input, pad.LeftTrigger.Input);
                Assert.Equal(NesButtons.R, pad.RightTrigger.Input);
                Assert.Equal(pad.RightBumper.Input, pad.RightTrigger.Input);
                var idle = RunFrames(session, NesButtons.None).Rgba.ToArray();
                Assert.NotEqual(idle, RunFrames(session, pad.South.Input).Rgba.ToArray());
                Assert.Equal(idle, RunFrames(session, pad.East.Input).Rgba.ToArray());
            }
            using var standard = core.Start(library!, ordinary.FileSha1);
            Assert.Equal(NesButtons.B, standard.SnesBindings.South.Input);
            Assert.Equal(NesButtons.A, standard.SnesBindings.East.Input);
            Assert.Equal(NesButtons.None, standard.SnesBindings.LeftTrigger.Input);
            Assert.Equal(NesButtons.None, standard.SnesBindings.RightTrigger.Input);
        }
        finally { data.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlaysWithSnesButtonsAndResumesAcrossSessions(bool zipped)
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_BSNES");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_BSNES to the pinned native bsnes build.");
        var data = Directory.CreateTempSubdirectory("arcadary-snes-tests-");
        try
        {
            using var core = new NesCore(data.FullName);
            byte[] image = Cartridge();
            var cart = zipped
                ? core.Import(new MemoryStream(LanGameImportSessionTests.CartridgeZip(("Synthetic.sfc", image))), "Synthetic.zip")
                : core.Import(new MemoryStream(image), "Synthetic.sfc");
            string cache = Path.Combine(data.FullName, "cache", "cartridges");

            byte[] idle;
            using (var session = core.Start(library!, cart.FileSha1))
            {
                if (zipped)
                {
                    string extracted = Assert.Single(Directory.EnumerateFiles(cache, "*.sfc", SearchOption.AllDirectories));
                    Assert.Equal(cart.FileSha1 + ".sfc", Path.GetFileName(extracted));
                    Assert.Equal(image, File.ReadAllBytes(extracted));
                }
                Assert.False(session.HasResume());
                Assert.InRange(session.FramesPerSecond, 60, 61);
                var frame = RunFrames(session, NesButtons.None);
                Assert.Equal(256, frame.Width);
                Assert.NotEmpty(frame.StereoPcm.ToArray());
                idle = frame.Rgba.ToArray();
                session.SaveResume();

                foreach (var button in new[] { NesButtons.A, NesButtons.B, NesButtons.X, NesButtons.Y, NesButtons.L, NesButtons.R })
                    Assert.NotEqual(idle, RunFrames(session, button).Rgba.ToArray());
            }

            if (zipped)
                Assert.Empty(Directory.EnumerateFileSystemEntries(cache));

            using var resumed = core.Start(library!, cart.FileSha1);
            Assert.True(resumed.TryResume());
            Assert.Equal(idle, RunFrames(resumed, NesButtons.None).Rgba.ToArray());
        }
        finally { data.Delete(recursive: true); }
    }

    private static NesFrame RunFrames(NesSession session, NesButtons buttons)
    {
        NesFrame frame = default;
        for (int i = 0; i < 12; i++)
            frame = session.Step(buttons);
        return frame;
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 60)]
    public async Task ReplaysTheLastRecordedSnesInputBeforeAcceptingLiveInput(double seconds, int target)
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_BSNES");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_BSNES to the pinned native bsnes build.");
        var data = Directory.CreateTempSubdirectory("arcadary-snes-playthrough-");
        try
        {
            string document = "";
            using var core = new NesCore(data.FullName, transport: new NesSavepointTests.Transport(_ => NesSavepointTests.Json(document)));
            string file = core.Import(new MemoryStream(Cartridge()), "Synthetic.sfc").FileSha1;
            var token = TestContext.Current.CancellationToken;
            await core.SetCatalogConsentAsync(true, token);
            using (var recording = core.Open(library!, file, ownSaveDirectory: true, replay: true))
            {
                for (int i = 1; i < target; i++)
                    recording.Step();
                recording.Step(NesButtons.Y);
                document = NesSavepointTests.Document($"[[0,{target - 1}],[2,1]]",
                    NesSavepointTests.Checkpoints((target, Convert.ToHexStringLower(recording.PictureSha1()))),
                    frames: target, videoStart: 0, version: recording.CoreVersion, coreName: recording.CoreName);
            }
            var savepoint = await core.CreateSavepointAsync(library!, file, NesSavepointTests.Id, seconds, cancellationToken: token);
            byte[][] live = new byte[3][];
            using (var reference = core.Start(library!, file))
            {
                for (int i = 1; i < target; i++)
                    reference.Step();
                Assert.Equal(reference.Step(NesButtons.Y).Rgba.ToArray(), savepoint.Picture.Rgba.ToArray());
                for (int i = 0; i < live.Length; i++)
                    live[i] = SHA256.HashData(reference.Step().Rgba.Span);
            }
            using var resumed = core.Start(library!, file, savepoint);
            foreach (var expected in live)
                Assert.Equal(expected, SHA256.HashData(resumed.Step().Rgba.Span));
        }
        finally { data.Delete(recursive: true); }
    }

    internal static byte[] Cartridge()
    {
        byte[] code =
        [
            0x78, 0xD8,                               // SEI, CLD
            0xA9, 0x01, 0x8D, 0x00, 0x42,             // Enable automatic controller reads.
            0xA9, 0x0F, 0x8D, 0x00, 0x21,             // Unblank the screen at full brightness.
            0xAD, 0x12, 0x42, 0x10, 0xFB,             // Wait for vblank.
            0xAD, 0x12, 0x42, 0x30, 0xFB,             // Wait until controller reads finish and vblank ends.
            0xAD, 0x18, 0x42, 0x0D, 0x19, 0x42,       // Read the controller bits.
            0x29, 0xF0, 0xF0, 0x04,                   // Red if a face or shoulder button is pressed.
            0xA9, 0x1F, 0x80, 0x02, 0xA9, 0x00,
            0x9C, 0x21, 0x21, 0x8D, 0x22, 0x21,       // Set backdrop colour in CGRAM.
            0x9C, 0x22, 0x21,
            0x80, 0xDB,                               // Repeat from the vblank wait.
        ];
        var rom = new byte[32 * 1024];
        code.CopyTo(rom, 0);
        "ARCADARY INPUT TEST  "u8.CopyTo(rom.AsSpan(0x7FC0));
        rom[0x7FD5] = 0x20;
        rom[0x7FD7] = 5;
        rom[0x7FDC] = 0xFF;
        rom[0x7FDD] = 0xFF;
        rom[0x7FFD] = 0x80;
        return rom;
    }
}

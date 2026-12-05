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
    public void PlaysWithSnesButtonsAndResumesAcrossSessions()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_BSNES");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_BSNES to the pinned native bsnes build.");
        var data = Directory.CreateTempSubdirectory("arcadary-snes-tests-");
        try
        {
            using var core = new NesCore(data.FullName);
            var cart = core.Import(new MemoryStream(Cartridge()), "Synthetic.sfc");

            byte[] idle;
            using (var session = core.Start(library!, cart.FileSha1))
            {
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

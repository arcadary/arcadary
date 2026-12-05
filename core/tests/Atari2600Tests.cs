#nullable enable

using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

[Collection("NES sessions")]
public sealed class Atari2600Tests
{
    [Fact]
    public async Task PalPlaythroughHandsOffOnTheDisplayedFrameEvenBeforeTiaDetectsItsTiming()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_TIA");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_TIA to the pinned native Tia build.");
        var data = Directory.CreateTempSubdirectory("arcadary-pal-replay-");
        try
        {
            string document = "";
            using var core = new NesCore(data.FullName, transport: new NesSavepointTests.Transport(_ => NesSavepointTests.Json(document)));
            string file = core.Import(new MemoryStream(Cartridge(pal: true)), "PAL.a26").FileSha1;
            await core.SetCatalogConsentAsync(true, TestContext.Current.CancellationToken);

            using (var recording = core.Open(library!, file, ownSaveDirectory: true, replay: true))
            {
                Assert.Equal(60, recording.FramesPerSecond);
                // The video begins on frame 10. Its first second ends on frame 60 of the 120-frame recording.
                string checkpoint = "";
                for (int frame = 1; frame <= 120; frame++)
                {
                    recording.Step();
                    if (frame == 60)
                        checkpoint = Convert.ToHexStringLower(recording.PictureSha1());
                }
                Assert.Equal(50, recording.FramesPerSecond);
                document = NesSavepointTests.Document("[[0,120]]",
                    NesSavepointTests.Checkpoints((60, checkpoint), (120, Convert.ToHexStringLower(recording.PictureSha1()))),
                    frames: 120, videoStart: 10, version: recording.CoreVersion, coreName: recording.CoreName);
            }
            Assert.False(GameSystem.Atari2600.CanReplayAtVideoRate(null));
            Assert.False(GameSystem.Atari2600.CanReplayAtVideoRate(30));
            var savepoint = await core.CreateSavepointAsync(library!, file, NesSavepointTests.Id, 1,
                cancellationToken: TestContext.Current.CancellationToken, videoFramesPerSecond: 50);
            byte[] following;
            using (var reference = core.Start(library!, file))
            {
                NesFrame shown = default;
                for (int frame = 1; frame <= 60; frame++)
                    shown = reference.Step();
                Assert.Equal(shown.Rgba.ToArray(), savepoint.Picture.Rgba.ToArray());
                following = reference.Step(NesButtons.B).Rgba.ToArray();
            }
            using var handoff = core.Start(library!, file, savepoint);
            Assert.Equal(following, handoff.Step(NesButtons.B).Rgba.ToArray());
        }
        finally { data.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, 60)]
    [InlineData(true, 50)]
    public void PlaysAndResumesWithTheTimingDetectedByTia(bool pal, int framesPerSecond)
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_TIA");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_TIA to the pinned native Tia build.");
        var data = Directory.CreateTempSubdirectory("arcadary-tia-tests-");
        try
        {
            using var core = new NesCore(data.FullName);
            byte[] image = Cartridge(pal);
            var identity = core.Import(new MemoryStream(image), "Synthetic.a26");
            Assert.Equal(GameSystem.Atari2600, Assert.Single(core.ListGames()).System);
            Assert.Equal(GameChecksum.Sha1(image), identity.FileSha1);
            Assert.Equal(identity.FileSha1, identity.CatalogSha1);
            Assert.Equal(image, File.ReadAllBytes(Path.Combine(data.FullName, "library", identity.FileSha1 + ".a26")));

            byte[] continued;
            using (var session = core.Start(library!, identity.FileSha1))
            {
                Assert.False(session.HasResume());
                Assert.Equal(60, session.FramesPerSecond);
                for (int i = 0; i < 80; i++)
                    session.Step();

                Assert.Equal(framesPerSecond, session.FramesPerSecond);
                int audioFrames = 0;
                bool audible = false;
                NesFrame frame = default;
                for (int i = 0; i < framesPerSecond; i++)
                {
                    frame = session.Step();
                    audioFrames += frame.StereoPcm.Length / 2;
                    audible |= frame.StereoPcm.Span.ContainsAnyExcept((short)0);
                }
                Assert.True(frame.Width > 0 && frame.Height > 0);
                Assert.NotEmpty(frame.Rgba.ToArray());
                Assert.True(audible);
                Assert.InRange(audioFrames, session.SampleRate * 0.98, session.SampleRate * 1.02);

                session.SaveResume();
                continued = session.Step().Rgba.ToArray();
            }

            using var resumed = core.Start(library!, identity.FileSha1);
            Assert.True(resumed.TryResume());
            Assert.Equal(continued, resumed.Step().Rgba.ToArray());
            Assert.True(resumed.TryResume());
            Assert.NotEqual(continued, resumed.Step(NesButtons.B).Rgba.ToArray());
            Assert.True(resumed.TryResume());
            Assert.NotEqual(continued, resumed.Step(NesButtons.Select | NesButtons.TiaLeftDifficultyA).Rgba.ToArray());
        }
        finally { data.Delete(recursive: true); }
    }

    // The spike's synthetic 4 KiB cartridge plays a tone and draws scanline
    // colours based on a frame counter, INPT4 and the SWCHB console switches.
    // The PAL variant adds 50 blank lines.
    internal static byte[] Cartridge(bool pal = false)
    {
        byte[] code =
        [
            0x78, 0xD8, 0xA2, 0xFF, 0x9A,
            0xA9, 0x00, 0x85, 0x80,
            0xA9, 0x04, 0x85, 0x15, 0xA9, 0x0A, 0x85, 0x17, 0xA9, 0x08, 0x85, 0x19,
            0xA9, 0x02, 0x85, 0x00, 0x85, 0x02, 0x85, 0x02, 0x85, 0x02, 0xA9, 0x00, 0x85, 0x00,
            0xA9, 0x02, 0x85, 0x01, 0xA2, pal ? (byte)0x2D : (byte)0x25, 0x85, 0x02, 0xCA, 0xD0, 0xFB,
            0xE6, 0x80,
            0xA9, 0x00, 0x85, 0x01, 0xA2, 0xC0,
            0x8A, 0x18, 0x65, 0x80, 0x45, 0x0C, 0x4D, 0x82, 0x02, 0x85, 0x09, 0x85, 0x02, 0xCA, 0xD0, 0xF0,
            0xA9, 0x02, 0x85, 0x01, 0xA2, pal ? (byte)0x48 : (byte)0x1E, 0x85, 0x02, 0xCA, 0xD0, 0xFB,
            0x4C, 0x15, 0xF0,
        ];
        var rom = new byte[4096];
        code.CopyTo(rom, 0);
        rom[0xFFD] = 0xF0;
        rom[0xFFF] = 0xF0;
        return rom;
    }
}

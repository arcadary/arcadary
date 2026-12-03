using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

[Collection("NES sessions")]
public sealed class Atari7800Tests
{
    public static bool HasProSystem => File.Exists(Environment.GetEnvironmentVariable("ARCADARY_TEST_PROSYSTEM"));

    [Fact]
    public async Task PlaysAnImportedRawCartridgeOffline()
    {
        Assert.SkipUnless(HasProSystem, "Set ARCADARY_TEST_PROSYSTEM to the pinned native ProSystem build.");
        byte[] raw = Cartridge()[128..];
        string sha1 = GameChecksum.Sha1(raw);
        using var browser = new LanGameImportSessionTests.Browser(transport: new ExactAtariFile(sha1));
        var cancellation = TestContext.Current.CancellationToken;
        await browser.Core.SetCatalogConsentAsync(true, cancellation);
        string token = await browser.PairAsync();
        using var response = await browser.SendAsync("POST", "/upload?name=Synthetic.bin", token, bytes: raw);
        Assert.Equal("Added", (await LanGameImportSessionTests.JsonAsync(response)).GetProperty("result").GetString());
        Assert.Equal(sha1, Assert.Single(browser.Core.ListGames()).FileSha1);

        await browser.Core.SetCatalogConsentAsync(false, cancellation);
        using var offline = new NesCore(browser.Data);
        string library = Environment.GetEnvironmentVariable("ARCADARY_TEST_PROSYSTEM")!;
        using var session = offline.Start(library, sha1);
        Assert.Equal(60, session.FramesPerSecond);
        bool audible = false;
        NesFrame frame = default;
        for (int i = 0; i < 10; i++)
        {
            frame = session.Step();
            audible |= frame.StereoPcm.Span.ContainsAnyExcept((short)0);
        }
        Assert.Equal(320, frame.Width);
        Assert.NotEmpty(frame.Rgba.ToArray());
        Assert.True(audible);
    }

    [Theory]
    [InlineData(false, 60)]
    [InlineData(true, 50)]
    public void PlaysTwoPlayerCartridgeWithNativeTimingAndExplicitResume(bool pal, int framesPerSecond)
    {
        Assert.SkipUnless(HasProSystem, "Set ARCADARY_TEST_PROSYSTEM to the pinned native ProSystem build.");
        var data = Directory.CreateTempSubdirectory("arcadary-atari-tests-");
        try
        {
            using var core = new NesCore(data.FullName);
            byte[] image = Cartridge(pal);
            var identity = core.Import(new MemoryStream(image), "Synthetic.a78");
            Assert.Equal(GameSystem.Atari7800, Assert.Single(core.ListGames()).System);
            Assert.Equal(GameChecksum.Sha1(image), identity.FileSha1);
            Assert.Equal(GameChecksum.Sha1(image.AsSpan(128)), identity.CatalogSha1);
            Assert.Equal(image, File.ReadAllBytes(Path.Combine(data.FullName, "library", identity.FileSha1 + ".a78")));

            var library = Environment.GetEnvironmentVariable("ARCADARY_TEST_PROSYSTEM")!;
            byte[] continued;
            using (var session = core.Start(library, identity.FileSha1))
            {
                Assert.Equal(framesPerSecond, session.FramesPerSecond);
                Assert.InRange(session.AspectRatio, 1.33f, 1.34f);
                Assert.False(session.HasResume());

                int audioFrames = 0;
                bool audible = false;
                NesFrame frame = default;
                for (int i = 0; i < framesPerSecond; i++)
                {
                    frame = session.Step();
                    audioFrames += frame.StereoPcm.Length / 2;
                    audible |= frame.StereoPcm.Span.ContainsAnyExcept((short)0);
                }
                Assert.Equal(320, frame.Width);
                Assert.NotEmpty(frame.Rgba.ToArray());
                Assert.True(audible);
                Assert.InRange(audioFrames, session.SampleRate * 0.98, session.SampleRate * 1.02);

                session.SaveResume();
                continued = session.Step().Rgba.ToArray();
            }

            using (var session = core.Start(library, identity.FileSha1))
            {
                Assert.True(session.TryResume());
                Assert.Equal(continued, session.Step().Rgba.ToArray());
                Assert.True(session.TryResume());
                Assert.NotEqual(continued, session.Step(player2: NesButtons.Right).Rgba.ToArray());
            }
        }
        finally
        {
            data.Delete(recursive: true);
        }
    }

    // The spike's synthetic 16 KiB cartridge plays a TIA tone and changes its
    // scanline colours with the frame counter and the second joystick.
    internal static byte[] Cartridge(bool pal = false)
    {
        byte[] code =
        [
            0x78, 0xD8, 0xA2, 0xFF, 0x9A,
            0xA9, 0x00, 0x85, 0x80,
            0xA9, 0x04, 0x85, 0x15, 0xA9, 0x0A, 0x85, 0x17, 0xA9, 0x08, 0x85, 0x19,
            0xA9, 0xC2, 0x85, 0x2C, 0xA9, 0x00, 0x85, 0x30,
            0xA9, 0x40, 0x85, 0x3C,
            0x24, 0x28, 0x10, 0xFC,
            0x24, 0x28, 0x30, 0xFC,
            0xE6, 0x80,
            0xAD, 0x80, 0x02, 0x29, 0x0F, 0x0A, 0x0A, 0x0A, 0x0A,
            0x18, 0x65, 0x80, 0xAA,
            0x85, 0x24,
            0xE8, 0x86, 0x20,
            0x24, 0x28, 0x10, 0xF7,
            0x4C, 0x1D, 0xC0,
        ];
        var image = new byte[128 + 16 * 1024];
        var header = image.AsSpan(0, 128);
        var rom = image.AsSpan(128);
        code.CopyTo(rom);
        for (int zone = 0; zone < 16; zone++)
        {
            rom[0x200 + zone * 3] = 0x0F;
            rom[0x201 + zone * 3] = 0xC1;
        }
        for (int vector = 0x3FFA; vector <= 0x3FFE; vector += 2)
            BinaryPrimitives.WriteUInt16LittleEndian(rom[vector..], 0xC000);

        header[0] = 1;
        "ATARI7800"u8.CopyTo(header[1..]);
        "ARCADARY TEST"u8.CopyTo(header[17..]);
        BinaryPrimitives.WriteInt32BigEndian(header[49..], rom.Length);
        header[55] = header[56] = 1;
        header[57] = pal ? (byte)1 : (byte)0;
        "ACTUAL CART DATA STARTS HERE"u8.CopyTo(header[100..]);
        return image;
    }

    private sealed class ExactAtariFile(string sha1) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal($"/v1/files/{sha1}.json", request.RequestUri?.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { sha1, system = "atari7800", status = "verified" }),
            });
        }
    }
}

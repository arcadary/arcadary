using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

[Collection("NES sessions")]
public sealed class MegaDriveTests
{
    [Theory]
    [InlineData("Synthetic.md")]
    [InlineData("Synthetic.gen")]
    [InlineData("Synthetic.bin")]
    [InlineData("Synthetic.smd")]
    [InlineData("Synthetic.zip")]
    public async Task ImportsCartridgeOfflineWithCanonicalChecksum(string name)
    {
        byte[] raw = Cartridge();
        byte[] image = name.EndsWith(".smd", StringComparison.Ordinal) ? Interleave(raw) : raw;
        string fileSha1 = GameChecksum.Sha1(image);
        if (name.EndsWith(".zip", StringComparison.Ordinal))
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            using (var entry = zip.CreateEntry("Synthetic.bin").Open())
                entry.Write(raw);
            image = buffer.ToArray();
        }

        using var browser = new LanGameImportSessionTests.Browser();
        string token = await browser.PairAsync();
        using var response = await browser.SendAsync("POST", "/upload?name=" + name, token, bytes: image);
        Assert.Equal("Added", (await LanGameImportSessionTests.JsonAsync(response)).GetProperty("result").GetString());
        var game = Assert.Single(browser.Core.ListGames());
        Assert.Equal(GameSystem.MegaDrive, game.System);
        Assert.Equal(fileSha1, game.FileSha1);

        using var reopened = new NesCore(browser.Data);
        Assert.Equal(GameSystem.MegaDrive, Assert.Single(reopened.ListGames()).System);
        if (name.EndsWith(".smd", StringComparison.Ordinal))
            Assert.Equal(GameChecksum.Sha1(raw), CartridgeIdentification.Identify(image, ".smd").CatalogSha1);
    }

    [Theory]
    [InlineData(".md")]
    [InlineData(".gen")]
    [InlineData(".smd")]
    public void RejectsUnrecognizedCartridge(string extension) =>
        Assert.Throws<InvalidDataException>(() => CartridgeIdentification.Identify(new byte[16 * 1024], extension));

    [Theory]
    [InlineData("SEGA 32X")]
    [InlineData("SEGA PICO")]
    public void RejectsCartridgeForAnotherSegaSystem(string system)
    {
        byte[] image = Cartridge();
        System.Text.Encoding.ASCII.GetBytes(system).CopyTo(image, 0x100);
        Assert.Throws<InvalidDataException>(() => CartridgeIdentification.Identify(image, ".md"));
    }

    [Theory]
    [InlineData(".md")]
    [InlineData(".smd")]
    public void PlaysAndResumesInBlastEm(string extension)
    {
        var library = Environment.GetEnvironmentVariable("ARCADARY_TEST_BLASTEM");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_BLASTEM to the pinned native BlastEm build.");
        var data = Directory.CreateTempSubdirectory("arcadary-megadrive-tests-");
        try
        {
            using var core = new NesCore(data.FullName);
            byte[] raw = Cartridge();
            byte[] image = extension == ".smd" ? Interleave(raw) : raw;
            var identity = core.Import(new MemoryStream(image), "Synthetic" + extension);
            using (var session = core.Start(library!, identity.FileSha1))
            {
                Assert.InRange(session.FramesPerSecond, 59, 61);
                NesFrame frame = default;
                for (int i = 0; i < 5; i++)
                    frame = session.Step();
                Assert.True(frame.Width > 0);
                AssertRed(frame);
                Assert.False(frame.StereoPcm.IsEmpty);
                session.SaveResume();
            }
            using var resumed = core.Start(library!, identity.FileSha1);
            Assert.True(resumed.TryResume());
            AssertRed(resumed.Step());
        }
        finally
        {
            data.Delete(recursive: true);
        }
    }

    private static byte[] Cartridge()
    {
        var image = new byte[16 * 1024];
        BinaryPrimitives.WriteUInt32BigEndian(image, 0x00ffff00);
        for (int vector = 4; vector < 0x100; vector += 4)
            BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(vector), 0x200);
        "SEGA MEGA DRIVE "u8.CopyTo(image.AsSpan(0x100));
        "ARCADARY SYNTHETIC TEST"u8.CopyTo(image.AsSpan(0x120));
        "U"u8.CopyTo(image.AsSpan(0x1f0));
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(0x1a4), (uint)image.Length - 1);
        // Fill the screen with red, so a cartridge that reaches the core still interleaved fails the test.
        ushort[] program =
        [
            0x41f9, 0x00c0, 0x0004,         // LEA $C00004,A0: VDP control port
            0x30bc, 0x8004,                 // MOVE.W #$8004,(A0): full palette
            0x30bc, 0x8144,                 // MOVE.W #$8144,(A0): display on, Mega Drive mode
            0x30bc, 0x8700,                 // MOVE.W #$8700,(A0): background is colour 0
            0x20bc, 0xc000, 0x0000,         // MOVE.L #$C0000000,(A0): write to colour 0
            0x33fc, 0x000e, 0x00c0, 0x0000, // MOVE.W #$000E,$C00000: red
            0x60fe,                         // BRA.S to itself
        ];
        for (int i = 0; i < program.Length; i++)
            BinaryPrimitives.WriteUInt16BigEndian(image.AsSpan(0x200 + 2 * i), program[i]);
        return image;
    }

    private static void AssertRed(NesFrame frame)
    {
        var centre = frame.Rgba.Span.Slice((frame.Height / 2 * frame.Width + frame.Width / 2) * 4, 3);
        Assert.True(centre[0] > 200 && centre[1] < 50 && centre[2] < 50, $"Centre pixel is {centre[0]},{centre[1]},{centre[2]}.");
    }

    private static byte[] Interleave(byte[] image)
    {
        var result = new byte[512 + image.Length];
        result[0] = 1;
        result[1] = 3;
        result[8] = 0xaa;
        result[9] = 0xbb;
        for (int i = 0; i < image.Length / 2; i++)
        {
            result[512 + i] = image[2 * i + 1];
            result[512 + image.Length / 2 + i] = image[2 * i];
        }
        return result;
    }
}

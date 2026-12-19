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
                Assert.False(frame.Rgba.IsEmpty);
                Assert.False(frame.StereoPcm.IsEmpty);
                session.SaveResume();
            }
            using var resumed = core.Start(library!, identity.FileSha1);
            Assert.True(resumed.TryResume());
            Assert.False(resumed.Step().Rgba.IsEmpty);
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
        // BRA.S to itself. Video and audio advance while the 68000 idles.
        BinaryPrimitives.WriteUInt16BigEndian(image.AsSpan(0x200), 0x60fe);
        return image;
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

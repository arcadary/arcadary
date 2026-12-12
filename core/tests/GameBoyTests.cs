#nullable enable

using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

[Collection("NES sessions")]
public sealed class GameBoyTests
{
    [Theory]
    [InlineData(false, ".gb")]
    [InlineData(true, ".gb.zip")]
    public async Task AddsCartridgesThroughTheBrowserWithTheirExactChecksum(bool zipped, string extension)
    {
        var data = Directory.CreateTempSubdirectory("arcadary-game-boy-");
        try
        {
            using var core = new NesCore(data.FullName);
            byte[] rom = Cartridge();
            byte[] upload = zipped ? LanGameImportSessionTests.CartridgeZip(("Synthetic.GB", rom)) : rom;
            string name = zipped ? "Synthetic.zip" : "Synthetic.GB";
            var result = await core.ImportForBrowserAsync(upload, name, TestContext.Current.CancellationToken);

            Assert.Equal(GameImportStatus.Added, result.Status);
            var game = Assert.Single(core.ListGames());
            Assert.Equal(GameSystem.GameBoy, game.System);
            Assert.Equal(extension, game.Extension);
            Assert.Equal(GameChecksum.Sha1(rom), game.FileSha1);
            Assert.Equal(game.FileSha1, core.Import(new MemoryStream(rom), "Synthetic.gb").CatalogSha1);
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void RejectsTruncatedCorruptAndColorOnlyCartridges()
    {
        var data = Directory.CreateTempSubdirectory("arcadary-game-boy-");
        try
        {
            using var core = new NesCore(data.FullName);
            byte[] rom = Cartridge();
            Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(rom[..^1]), "Truncated.gb"));

            rom[0x148] = 1; // Four banks advertised, two present.
            UpdateHeaderChecksum(rom);
            Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(rom), "Truncated.gb"));

            rom[0x148] = 0;
            rom[0x14d] = 0;
            Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(rom), "Corrupt.gb"));

            rom[0x143] = 0xc0;
            UpdateHeaderChecksum(rom);
            Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(rom), "Color.gb"));

            rom[0x143] = 0x80; // A dual-mode release also boots on original Game Boy.
            UpdateHeaderChecksum(rom);
            Assert.Equal(GameSystem.GameBoy, core.Import(new MemoryStream(rom), "Dual mode.gb").System);
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void PlaysWithSameBoyAndKeepsBatteryRamAndResume()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_SAMEBOY");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_SAMEBOY to the native SameBoy build.");
        var data = Directory.CreateTempSubdirectory("arcadary-game-boy-");
        try
        {
            using var core = new NesCore(data.FullName);
            byte[] rom = LanGameImportSessionTests.CartridgeZip(("Synthetic.gb", Cartridge()));
            var cart = core.Import(new MemoryStream(rom), "Synthetic.zip");
            string battery = Path.Combine(data.FullName, "saves", cart.FileSha1 + ".srm");
            using (var session = core.Start(library!, cart.FileSha1))
            {
                Assert.Equal(GameSystem.GameBoy, session.System);
                Assert.InRange(session.FramesPerSecond, 59, 60);
                Assert.Equal(48000, session.SampleRate);
                Assert.False(session.HasResume());

                NesFrame frame = default;
                for (int i = 0; i < 300; i++)
                    frame = session.Step(NesButtons.A);
                Assert.Equal((160, 144), (frame.Width, frame.Height));
                Assert.NotEmpty(frame.StereoPcm.ToArray());
                Assert.InRange(session.AspectRatio, 1.10f, 1.12f);
                session.SaveResume();
                Assert.Equal(0x2a, File.ReadAllBytes(battery)[0]);
            }

            using var resumed = core.Start(library!, cart.FileSha1);
            Assert.True(resumed.TryResume());
            Assert.Equal(160, resumed.Step().Width);
        }
        finally { data.Delete(recursive: true); }
    }

    internal static byte[] Cartridge()
    {
        byte[] image = new byte[32 * 1024];
        byte[] entry = [0x00, 0xc3, 0x50, 0x01]; // nop; jp $0150
        entry.CopyTo(image, 0x100);
        "ARCADARY TEST"u8.CopyTo(image.AsSpan(0x134));
        image[0x147] = 3; // MBC1 + RAM + battery.
        image[0x149] = 2; // 8 KiB RAM.
        UpdateHeaderChecksum(image);
        byte[] program =
        [
            0xf3,                       // di
            0x3e, 0x0a, 0xea, 0x00, 0x00, // Enable cartridge RAM.
            0x3e, 0x10, 0xe0, 0x00,       // Select button inputs.
            0xf0, 0x00, 0xcb, 0x47,       // Read controls and check A.
            0x20, 0xfa,                   // Wait while A is released.
            0x3e, 0x2a, 0xea, 0x00, 0xa0, // Write a marker to cartridge RAM.
            0x18, 0xfe,                   // Remain in the current state.
        ];
        program.CopyTo(image, 0x150);
        return image;
    }

    private static void UpdateHeaderChecksum(byte[] image)
    {
        byte checksum = 0;
        foreach (byte value in image.AsSpan(0x134, 0x19))
            checksum = unchecked((byte)(checksum - value - 1));
        image[0x14d] = checksum;
    }
}

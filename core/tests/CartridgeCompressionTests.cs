using System;
using System.IO;
using Arcadary.Core;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class CartridgeCompressionTests
{
    [Fact]
    public void FailedMigrationKeepsTheOriginalAndCanBeRetried()
    {
        var data = Directory.CreateTempSubdirectory("arcadary-compression-tests-");
        try
        {
            using var core = new NesCore(data.FullName);
            Assert.SkipUnless(core.CanCompressGameFiles, "libzstd is required for Zstandard tests.");
            byte[] image = NesCoreTests.Cartridge();
            var identity = core.Import(new MemoryStream(image), "Game.nes");
            string source = Path.Combine(data.FullName, "library", identity.FileSha1 + ".nes");
            string target = source + ".zst";
            Directory.CreateDirectory(target);

            var failed = core.CompressExistingGames();
            Assert.Equal(1, failed.Failed);
            Assert.Equal(0, failed.SavedBytes);
            Assert.Equal(image, File.ReadAllBytes(source));
            Assert.Equal(".nes", Assert.Single(core.ListGames()).Extension);

            Directory.Delete(target);
            File.WriteAllBytes(target, [1, 2, 3]); // Simulate an interrupted conversion.
            Assert.Equal(".nes", Assert.Single(core.ListGames()).Extension);
            Assert.Equal(1, Assert.Single(core.GetDiskUsage().GameFiles).GameFileCount);
            var repaired = core.CompressExistingGames();
            Assert.Equal(new GameCompressionResult(CartridgeCompression.BlocksBytes(image.Length) -
                CartridgeCompression.BlocksBytes(new FileInfo(target).Length), 1, 0, 0), repaired);
            Assert.Equal(image, CartridgeCompression.Decompress(File.ReadAllBytes(target), image.Length));
            Assert.Equal("Game", Assert.Single(core.ListGames()).Title);
            Assert.Equal(new GameCompressionResult(0, 0, 0, 0), core.CompressExistingGames());
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void CodecRequiresABlockSavingAndRejectsOversizeOrTrailingData()
    {
        Assert.SkipUnless(CartridgeCompression.IsAvailable, "libzstd is required for Zstandard tests.");
        Assert.True(CartridgeCompression.Compress(new byte[4096], 4096).IsEmpty);
        byte[] image = new byte[8192];
        byte[] compressed = CartridgeCompression.Compress(image, image.Length).ToArray();
        Assert.Equal(image, CartridgeCompression.Decompress(compressed, image.Length));
        Assert.Throws<InvalidDataException>(() => CartridgeCompression.Decompress(compressed, image.Length - 1));
        Assert.Throws<InvalidDataException>(() => CartridgeCompression.Decompress([.. compressed, 1], image.Length));
    }
}

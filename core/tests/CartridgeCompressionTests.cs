using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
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

            Assert.True(core.ContinueGameCompression(CancellationToken.None));
            Assert.Equal(image, File.ReadAllBytes(source));
            core.CompressGameFiles = true;
            Assert.True(core.ContinueGameCompression(CancellationToken.None));
            var failed = core.GetGameCompressionStatus();
            Assert.Equal(1, failed.Failed);
            Assert.Equal(0, failed.SavedBytes);
            Assert.Equal(image, File.ReadAllBytes(source));
            Assert.Equal(".nes", Assert.Single(core.ListGames()).Extension);

            Directory.Delete(target);
            File.WriteAllBytes(target, [1, 2, 3]); // Simulate an interrupted conversion.
            Assert.Equal(".nes", Assert.Single(core.ListGames()).Extension);
            Assert.Equal(1, Assert.Single(core.GetDiskUsage().GameFiles).GameFileCount);
            core.CompressGameFiles = false;
            core.CompressGameFiles = true;
            Assert.True(core.ContinueGameCompression(CancellationToken.None));
            var repaired = core.GetGameCompressionStatus();
            long saved = CartridgeCompression.BlocksBytes(image.Length) -
                CartridgeCompression.BlocksBytes(new FileInfo(target).Length);
            Assert.Equal(new GameCompressionStatus(true, true, 1, 1, saved, 0), repaired);
            Assert.Equal(image, CartridgeCompression.Decompress(File.ReadAllBytes(target), image.Length));
            Assert.Equal("Game", Assert.Single(core.ListGames()).Title);
            Assert.True(core.ContinueGameCompression(CancellationToken.None));
            Assert.Equal(repaired, core.GetGameCompressionStatus());
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void ResumesFromTheSavedCheckpointAndStopsWhenDisabled()
    {
        var data = Directory.CreateTempSubdirectory("arcadary-compression-tests-");
        try
        {
            Assert.SkipUnless(CartridgeCompression.IsAvailable, "libzstd is required for Zstandard tests.");
            byte[] first = NesCoreTests.Cartridge();
            byte[] next = (byte[])first.Clone();
            next[^1] ^= 1;
            if (string.CompareOrdinal(GameChecksum.Sha1(first), GameChecksum.Sha1(next)) > 0)
                (first, next) = (next, first);

            long firstSavings;
            using (var core = new NesCore(data.FullName))
            {
                core.Import(new MemoryStream(first), "First.nes");
                core.CompressGameFiles = true;
                Assert.True(core.ContinueGameCompression(CancellationToken.None));
                firstSavings = core.GetGameCompressionStatus().SavedBytes;
                Assert.True(firstSavings > 0);
            }

            // Restore the state left at the first checkpoint of a two-cartridge pass.
            string settingsPath = Path.Combine(data.FullName, "settings.json");
            var settings = JsonNode.Parse(File.ReadAllText(settingsPath))!;
            settings["Compression"]!["Total"] = 2;
            settings["Compression"]!["Complete"] = false;
            File.WriteAllText(settingsPath, settings.ToJsonString());
            string nextPath = Path.Combine(data.FullName, "library", GameChecksum.Sha1(next) + ".nes");
            File.WriteAllBytes(nextPath, next);

            using var reopened = new NesCore(data.FullName);
            Assert.Equal(new GameCompressionStatus(true, false, 1, 2, firstSavings, 0), reopened.GetGameCompressionStatus());
            using (var paused = new CancellationTokenSource())
            {
                paused.Cancel();
                Assert.Throws<OperationCanceledException>(() => reopened.ContinueGameCompression(paused.Token));
            }
            Assert.True(File.Exists(nextPath));
            Assert.True(reopened.ContinueGameCompression(CancellationToken.None));
            Assert.False(File.Exists(nextPath));
            var complete = reopened.GetGameCompressionStatus();
            Assert.True(complete.Complete);
            Assert.Equal(2, complete.Checked);
            Assert.True(complete.SavedBytes > firstSavings);

            reopened.CompressGameFiles = false;
            next[^1] ^= 2;
            var newest = reopened.Import(new MemoryStream(next), "Newest.nes");
            Assert.True(reopened.ContinueGameCompression(CancellationToken.None));
            Assert.True(File.Exists(Path.Combine(data.FullName, "library", newest.FileSha1 + ".nes")));
            Assert.Equal(2, Directory.GetFiles(Path.Combine(data.FullName, "library"), "*.nes.zst").Length);
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void OneTimePassCompressesExistingCartridgesWithoutEnablingAutoCompression()
    {
        var data = Directory.CreateTempSubdirectory("arcadary-compression-tests-");
        try
        {
            using var core = new NesCore(data.FullName);
            Assert.SkipUnless(core.CanCompressGameFiles, "libzstd is required for Zstandard tests.");
            byte[] image = NesCoreTests.Cartridge();
            core.Import(new MemoryStream(image), "Existing.nes");

            var result = core.CompressExistingGames();
            Assert.Equal(1, result.Compressed);
            Assert.True(result.SavedBytes > 0);
            Assert.False(core.CompressGameFiles);
            Assert.Equal(".nes.zst", Assert.Single(core.ListGames()).Extension);
            Assert.Equal(new GameCompressionResult(0, 0, 0, 0), core.CompressExistingGames());

            image[^1] ^= 1;
            var next = core.Import(new MemoryStream(image), "New.nes");
            Assert.True(File.Exists(Path.Combine(data.FullName, "library", next.FileSha1 + ".nes")));
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void CodecDecodesAFrameWithoutContentSizeWithinTheCartridgeLimit()
    {
        Assert.SkipUnless(CartridgeCompression.IsAvailable, "libzstd is required for Zstandard tests.");
        // One Zstandard raw block containing three bytes, with no frame content size.
        byte[] frame = [0x28, 0xb5, 0x2f, 0xfd, 0, 0, 0x19, 0, 0, 1, 2, 3];
        Assert.Equal(new byte[] { 1, 2, 3 }, CartridgeCompression.Decompress(frame, 8));
        Assert.Throws<InvalidDataException>(() => CartridgeCompression.Decompress(frame, 2));
        Assert.Throws<InvalidDataException>(() => CartridgeCompression.Decompress([.. frame, 0], 8));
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

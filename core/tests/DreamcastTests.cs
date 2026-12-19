using System;
using System.Buffers.Binary;
using System.IO;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class DreamcastTests
{
    [Theory]
    [InlineData(false, GameSystem.PlayStation, ".chd")]
    [InlineData(true, GameSystem.Dreamcast, ".dreamcast.chd")]
    public void AddsChdToTheSystemIdentifiedByItsTrackMetadata(bool gdRom, GameSystem system, string extension)
    {
        byte[] image = PlayStationTests.DiscImage();
        if (gdRom)
            "CHGD"u8.CopyTo(image.AsSpan(MetadataOffset(image)));
        var data = Directory.CreateTempSubdirectory("arcadary-disc-");
        try
        {
            using var core = new NesCore(data.FullName);
            using var source = new MemoryStream(image, writable: false);
            var identity = core.Import(source, "Disc.chd");
            Assert.Equal(system, identity.System);
            var game = Assert.Single(core.ListGames());
            Assert.Equal(system, game.System);
            Assert.Equal(extension, game.Extension);
            Assert.Equal("Disc", game.Title);
            string stored = Path.Combine(data.FullName, "library", identity.FileSha1 + extension);
            Assert.Equal(image, File.ReadAllBytes(stored));
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void RejectsCyclicMetadataBeforeInstallingTheDisc()
    {
        byte[] image = PlayStationTests.DiscImage();
        int offset = MetadataOffset(image);
        "CHGD"u8.CopyTo(image.AsSpan(offset));
        BinaryPrimitives.WriteUInt64BigEndian(image.AsSpan(offset + 8), (ulong)offset);
        var data = Directory.CreateTempSubdirectory("arcadary-disc-");
        try
        {
            using var core = new NesCore(data.FullName);
            Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(image), "Disc.chd"));
            Assert.Empty(core.ListGames());
            Assert.Empty(Directory.GetFiles(Path.Combine(data.FullName, "library")));
        }
        finally { data.Delete(recursive: true); }
    }

    private static int MetadataOffset(byte[] image) => (int)BinaryPrimitives.ReadUInt64BigEndian(image.AsSpan(48));
}

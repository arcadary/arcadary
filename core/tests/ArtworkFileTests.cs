using System;
using System.Buffers.Binary;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class ArtworkFileTests
{
    [Theory]
    [InlineData(848, 1264, true)]
    [InlineData(3840, 2160, true)]
    [InlineData(4096, 4096, false)]
    [InlineData(0, 1, false)]
    [InlineData(65535, 1, false)]
    public void ChecksPngDimensionsBeforeDecoding(int width, int height, bool allowed)
    {
        byte[] header = Convert.FromHexString("89504E470D0A1A0A0000000D494844520000000000000000");
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(20), height);
        Assert.Equal(allowed, ArtworkFile.Fits(header, ".png"));
    }

    [Fact]
    public void ChecksWebPImageInsideExtendedCanvas()
    {
        byte[] header = Convert.FromHexString(
            "524946462800000057454250565038580A00000000000000FF0000FF0000" +
            "565038200A0000000000009D012A00010001");
        Assert.True(ArtworkFile.Fits(header, ".webp"));
        header[45] = 32;
        Assert.False(ArtworkFile.Fits(header, ".webp"));
        Assert.False(ArtworkFile.Fits(header.AsSpan(0, 40), ".webp"));
    }

    [Fact]
    public void ChecksLosslessWebPDimensions()
    {
        byte[] header = Convert.FromHexString("5249464616000000574542505650384C0A0000002F000000000000000000");
        Assert.True(ArtworkFile.Fits(header, ".webp"));
        header[22] = 0x20;
        Assert.False(ArtworkFile.Fits(header, ".webp"));
    }
}

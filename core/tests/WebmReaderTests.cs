using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class WebmReaderTests
{
    internal static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name + ".webm");

    [Fact]
    public void ReadsServiceTracksTimingCuesAndPackets()
    {
        using var stream = File.OpenRead(Fixture("chapter-001"));
        var reader = new WebmReader(stream);
        Assert.Equal((64, 48), (reader.Video.Width, reader.Video.Height));
        Assert.Equal(0x81, reader.Video.CodecPrivate[0]);
        Assert.True(reader.Video.CodecPrivate.Length > 4);
        Assert.Equal((2, 48000), (reader.Audio.Channels, (int)reader.Audio.SamplingFrequency));
        Assert.Equal("OpusHead", Encoding.ASCII.GetString(reader.Audio.CodecPrivate, 0, 8));
        Assert.Equal(6_500_000, reader.Audio.CodecDelay);
        Assert.Equal(80_000_000, reader.Audio.SeekPreRoll);
        Assert.Equal(1.008, reader.Duration);

        var cue = reader.Seek(900_000_000);
        Assert.Equal(0, cue.Timestamp);
        var packets = reader.ReadPackets(fromCluster: cue.ClusterOffset).ToArray();
        Assert.Equal(reader.Audio.Number, packets[0].Track);
        Assert.Equal(reader.Video.Number, packets[1].Track);
        Assert.True(packets[1].Keyframe);
        Assert.Equal(0, packets[1].Timestamp);
        Assert.Equal(12, packets.Count(packet => packet.Track == reader.Video.Number));
        Assert.Equal(13_500_000, packets[^1].DiscardPadding);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnknownSizeClustersEndAtTheNextSegmentElement(bool unknownSegment)
    {
        byte[] first = UnknownMaster(0x1F43B675, Element(0xE7, new byte[] { 0 }),
            Element(0xA3, new byte[] { 0x81, 0, 0, 0x80, 11 }));
        byte[] second = UnknownMaster(0x1F43B675, Element(0xE7, new byte[] { 100 }),
            Element(0xA0, Element(0xA1, new byte[] { 0x81, 0xFF, 0xFF, 0, 22 }),
                Element(0x75A2, new byte[] { 0xFF, 0xFF, 0xF0 }),
                Element(0xFB, new byte[] { 0xFF })));
        byte[] tracks = Tracks();
        int secondOffset = tracks.Length + first.Length;
        var cues = Element(0x1C53BB6B,
            Cue(0, tracks.Length), Cue(99, secondOffset));
        byte[] media = Container("webm", unknownSegment, tracks, first, second, cues);

        using var stream = new MemoryStream(media);
        var reader = new WebmReader(stream);
        var firstCue = reader.Seek(98_000_000);
        var secondCue = reader.Seek(99_000_000);
        Assert.Equal(0, firstCue.Timestamp);
        Assert.Equal(99_000_000, secondCue.Timestamp);
        Assert.Equal(secondOffset - tracks.Length, secondCue.ClusterOffset - firstCue.ClusterOffset);

        Assert.Equal(new byte[] { 11, 22 }, reader.ReadPackets().Select(packet => Assert.Single(packet.Data)));
        var packet = Assert.Single(reader.ReadPackets(fromCluster: secondCue.ClusterOffset));
        Assert.Equal(99_000_000, packet.Timestamp);
        Assert.False(packet.Keyframe);
        Assert.Equal(-16, packet.DiscardPadding);
    }

    [Fact]
    public void RejectsTruncatedOversizedAndWrongHeader()
    {
        var fixture = File.ReadAllBytes(Fixture("chapter-001"));
        Assert.Throws<InvalidDataException>(() => new WebmReader(new MemoryStream(fixture[..^1])));
        Assert.Throws<InvalidDataException>(() => new WebmReader(new MemoryStream([0x1A, 0x45, 0xDF, 0xA3, 0xFE])));
        Assert.Throws<InvalidDataException>(() => new WebmReader(new MemoryStream(Container("matroska", false))));
        Assert.Throws<InvalidDataException>(() => new WebmReader(new MemoryStream([0x00])));
    }

    [Theory]
    [InlineData(new byte[] { 0xA3, 0x85, 0x81, 0, 0, 0x82, 1 })] // Xiph lacing
    [InlineData(new byte[] { 0xA3, 0x85, 0x81, 0, 0, 0x84, 1 })] // Fixed lacing
    [InlineData(new byte[] { 0xA3, 0x85, 0x81, 0, 0, 0x86, 1 })] // EBML lacing
    [InlineData(new byte[] { 0xA3, 0x84, 0x81, 0, 0, 0x80 })] // Missing packet payload
    [InlineData(new byte[] { 0xA3, 0xFE, 0x81, 0, 0, 0x80, 1 })] // Child exceeds cluster size
    public void RejectsMalformedBlock(byte[] block)
    {
        byte[] media = Container("webm", false, Tracks(),
            Element(0x1F43B675, Element(0xE7, new byte[] { 0 }), block));
        using var stream = new MemoryStream(media);
        var reader = new WebmReader(stream);
        Assert.Throws<InvalidDataException>(() => reader.ReadPackets().ToArray());
    }

    private static byte[] Tracks() => Element(0x1654AE6B,
        Element(0xAE, Element(0xD7, new byte[] { 1 }), Element(0x83, new byte[] { 1 }),
            Element(0x86, "V_AV1"u8.ToArray()), Element(0x63A2, new byte[] { 0x81, 0, 0, 0 }),
            Element(0xE0, Element(0xB0, new byte[] { 64 }), Element(0xBA, new byte[] { 48 }))),
        Element(0xAE, Element(0xD7, new byte[] { 2 }), Element(0x83, new byte[] { 2 }),
            Element(0x86, "A_OPUS"u8.ToArray()),
            Element(0x63A2, "OpusHead"u8.ToArray(), new byte[] { 1, 2, 0, 0, 0x80, 0xBB, 0, 0, 0, 0, 0 }),
            Element(0xE1, Element(0x9F, new byte[] { 2 }), Element(0xB5, new byte[] { 0x47, 0x3B, 0x80, 0 }))));

    private static byte[] Cue(int time, int position) =>
        Element(0xBB, Element(0xB3, new byte[] { (byte)time }),
            Element(0xB7, Element(0xF7, new byte[] { 1 }), Element(0xF1, new byte[] { (byte)position })));

    private static byte[] Container(string docType, bool unknownSize, params byte[][] children)
    {
        byte[] header = Element(0x1A45DFA3, Element(0x4282, Encoding.ASCII.GetBytes(docType)));
        byte[] segment = unknownSize ? UnknownMaster(0x18538067, children) : Element(0x18538067, children);
        return [.. header, .. segment];
    }

    private static byte[] UnknownMaster(uint id, params byte[][] children) =>
        [.. Identifier(id), 0xFF, .. children.SelectMany(child => child)];

    private static byte[] Element(uint id, params byte[][] children)
    {
        int length = children.Sum(child => child.Length);
        byte[] size = length < 127 ? [(byte)(length | 0x80)] : [(byte)(0x40 | (length >> 8)), (byte)length];
        return [.. Identifier(id), .. size, .. children.SelectMany(child => child)];
    }

    private static byte[] Identifier(uint id)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, id);
        return bytes[bytes.IndexOfAnyExcept((byte)0)..].ToArray();
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class OpusChapterDecoderTests
{
    [Fact]
    public void TrimsOpusPreSkipAndDiscardPaddingAndJoinsChapters()
    {
        short[] first = Decode("chapter-001");
        short[] second = Decode("chapter-002");
        Assert.Equal(96_000, first.Length);
        Assert.Equal(96_000, second.Length);
        short[] joined = [.. first, .. second];

        // At 440 Hz the waveform slope is small compared with a jump in PCM level.
        // Check both channels through the join and that they carry the tone on either side.
        for (int channel = 0; channel < 2; channel++)
        {
            int join = first.Length + channel;
            Assert.InRange(Math.Abs(joined[join] - joined[join - 2]), 0, 500);
            Assert.Contains(Enumerable.Range(1, 48), i => Math.Abs(joined[join - 2 * i]) > 1000);
            Assert.Contains(Enumerable.Range(0, 48), i => Math.Abs(joined[join + 2 * i]) > 1000);
        }
    }

    [Fact]
    public void DuplicatesMonoIntoStereo()
    {
        short[] stereo = Decode("mono");
        Assert.Equal(96_000, stereo.Length);
        for (int i = 0; i < stereo.Length; i += 2)
            Assert.Equal(stereo[i], stereo[i + 1]);
    }

    internal static short[] Decode(string fixture)
    {
        using var stream = File.OpenRead(WebmReaderTests.Fixture(fixture));
        var reader = new WebmReader(stream);
        var decoder = new OpusChapterDecoder(reader.Audio, startsChapter: true);
        var samples = new List<short>();
        int packetNumber = 0;
        byte[] bytes = new byte[512];
        foreach (var packet in reader.ReadPackets().Where(packet => packet.Track == reader.Audio.Number))
        {
            reader.ReadPayload(packet, bytes);
            var pcm = decoder.Decode(bytes.AsSpan(0, packet.Length), packet.DiscardPadding);
            if (packetNumber++ == 0)
                Assert.Equal(960 - 312, pcm.Length / 2);
            samples.AddRange(pcm);
        }
        return samples.ToArray();
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class OpusChapterDecoderTests
{
    [Fact]
    public void TrimsCodecDelayAndDiscardPaddingAndJoinsChapters()
    {
        short[] first = Decode("chapter-001");
        short[] second = Decode("chapter-002");
        Assert.Equal(96_000, first.Length);
        Assert.Equal(96_000, second.Length);
        short[] joined = [.. first, .. second];
        Assert.Equal(96_000, joined.Length / 2);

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
    public void DuplicatesMonoAndCountsTheSameFramesWithoutDecoding()
    {
        short[] stereo = Decode("mono");
        Assert.Equal(96_000, stereo.Length);
        for (int i = 0; i < stereo.Length; i += 2)
            Assert.Equal(stereo[i], stereo[i + 1]);

        using var stream = File.OpenRead(WebmReaderTests.Fixture("mono"));
        var reader = new WebmReader(stream);
        int skip = OpusChapterDecoder.PreSkip(reader.Audio);
        Assert.Equal(312, skip);
        int counted = 0;
        foreach (var packet in reader.ReadPackets(reader.Audio.Number, payloadLimit: 2))
            counted += OpusChapterDecoder.CountFrames(packet, ref skip);
        Assert.Equal(stereo.Length / 2, counted);
    }

    internal static short[] Decode(string fixture)
    {
        using var stream = File.OpenRead(WebmReaderTests.Fixture(fixture));
        var reader = new WebmReader(stream);
        var decoder = new OpusChapterDecoder(reader.Audio);
        var samples = new List<short>();
        int packetNumber = 0;
        foreach (var packet in reader.ReadPackets(reader.Audio.Number))
        {
            var pcm = decoder.Decode(packet);
            if (packetNumber++ == 0)
                Assert.Equal(960 - 312, pcm.Length / 2);
            samples.AddRange(pcm);
        }
        return samples.ToArray();
    }
}

using System.Buffers.Binary;
using Concentus;
using Concentus.Structs;

namespace Arcadary.Core;

internal sealed class OpusChapterDecoder
{
    internal const int SampleRate = 48000;
    internal const int MaxPacketFrames = SampleRate * 120 / 1000;
    private readonly OpusDecoder _decoder;
    private readonly short[] _pcm = new short[MaxPacketFrames * 2];
    private int _skip;

    internal OpusChapterDecoder(WebmReader.AudioTrack track, int? remainingPreSkip = null)
    {
        _skip = remainingPreSkip ?? PreSkip(track);
        // The factory can load native Opus. Construct the managed decoder directly.
#pragma warning disable CS0618
        _decoder = new OpusDecoder(SampleRate, track.Channels)
        {
            Gain = BinaryPrimitives.ReadInt16LittleEndian(track.CodecPrivate.AsSpan(16)),
        };
#pragma warning restore CS0618
    }

    internal static int PreSkip(WebmReader.AudioTrack track)
    {
        var header = track.CodecPrivate.AsSpan();
        if (header.Length != 19 || header[8] is 0 or > 15 || header[9] != track.Channels || header[18] != 0)
            throw new InvalidDataException("Unsupported OpusHead for mono or stereo.");
        int headerSkip = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
        long delay = ToFrames(track.CodecDelay);
        if (delay > ushort.MaxValue || headerSkip != 0 && delay != 0 && headerSkip != delay)
            throw new InvalidDataException("Opus pre-skip and WebM codec delay disagree.");
        return headerSkip != 0 ? headerSkip : (int)delay;
    }

    internal static long ToFrames(long nanoseconds) =>
        (long)Math.Round(nanoseconds * (SampleRate / 1_000_000_000.0));

    internal static int CountFrames(WebmReader.Packet packet, ref int skip)
    {
        int frames = OpusPacketInfo.GetNumSamples(packet.Data, SampleRate);
        if (frames is <= 0 or > MaxPacketFrames)
            throw new InvalidDataException("Invalid Opus packet duration.");
        return Trim(frames, packet.DiscardPadding, ref skip).Count;
    }

    internal ReadOnlySpan<short> Decode(WebmReader.Packet packet)
    {
        int frames;
        try { frames = _decoder.Decode(packet.Data, _pcm, MaxPacketFrames, false); }
        catch (OpusException ex) { throw new InvalidDataException("Invalid Opus packet.", ex); }
        if (frames is <= 0 or > MaxPacketFrames)
            throw new InvalidDataException("Invalid decoded Opus duration.");

        var (start, count) = Trim(frames, packet.DiscardPadding, ref _skip);
        if (_decoder.NumChannels == 1)
        {
            for (int i = start + count - 1; i >= start; i--)
                _pcm[2 * i] = _pcm[2 * i + 1] = _pcm[i];
        }
        return _pcm.AsSpan(2 * start, 2 * count);
    }

    private static (int Start, int Count) Trim(int frames, long padding, ref int skip)
    {
        long paddingFrames = ToFrames(padding);
        if (paddingFrames < -frames || paddingFrames > frames)
            throw new InvalidDataException("WebM discard padding exceeds the Opus packet.");
        int start = (int)Math.Max(0, -paddingFrames);
        int end = frames - (int)Math.Max(0, paddingFrames);
        int skipNow = Math.Min(skip, frames);
        skip -= skipNow;
        start = Math.Min(end, Math.Max(start, skipNow));
        return (start, end - start);
    }
}

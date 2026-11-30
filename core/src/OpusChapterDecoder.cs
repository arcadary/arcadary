using System.Buffers.Binary;
using Concentus;
using Concentus.Structs;

namespace Arcadary.Core;

internal sealed class OpusChapterDecoder
{
    internal const int MaxPacketFrames = WebmTime.SampleRate * 120 / 1000;
    private readonly OpusDecoder _decoder;
    private readonly short[] _pcm = new short[MaxPacketFrames * 2];
    private int _skip;

    internal OpusChapterDecoder(WebmReader.AudioTrack track, bool startsChapter)
    {
        var header = track.CodecPrivate.AsSpan();
        if (header.Length != 19 || header[8] is 0 or > 15 || header[9] != track.Channels || header[18] != 0)
            throw new InvalidDataException("Unsupported OpusHead for mono or stereo.");
        PreSkip = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
        _skip = startsChapter ? PreSkip : 0;
        // The factory can load native Opus. Construct the managed decoder directly.
#pragma warning disable CS0618
        _decoder = new OpusDecoder(WebmTime.SampleRate, track.Channels);
#pragma warning restore CS0618
    }

    private int PreSkip { get; }

    internal long PacketPosition(long timestamp)
    {
        // ffmpeg's WebM timestamps round to milliseconds. Opus packet starts are on a 2.5 ms grid.
        const int quantum = WebmTime.SampleRate / 400;
        long frames = WebmTime.FramesFromNanoseconds(timestamp);
        return (long)Math.Round(frames / (double)quantum) * quantum - PreSkip;
    }

    internal ReadOnlySpan<short> Decode(ReadOnlySpan<byte> packet, long discardPadding)
    {
        int frames;
        try { frames = _decoder.Decode(packet, _pcm, MaxPacketFrames, false); }
        catch (OpusException ex) { throw new InvalidDataException("Invalid Opus packet.", ex); }
        if (frames is <= 0 or > MaxPacketFrames)
            throw new InvalidDataException("Invalid decoded Opus duration.");

        var (start, count) = Trim(frames, discardPadding);
        if (_decoder.NumChannels == 1)
        {
            for (int i = start + count - 1; i >= start; i--)
                _pcm[2 * i] = _pcm[2 * i + 1] = _pcm[i];
        }
        return _pcm.AsSpan(2 * start, 2 * count);
    }

    private (int Start, int Count) Trim(int frames, long padding)
    {
        long paddingFrames = WebmTime.FramesFromNanoseconds(padding);
        if (paddingFrames < -frames || paddingFrames > frames)
            throw new InvalidDataException("WebM discard padding exceeds the Opus packet.");
        int start = (int)Math.Max(0, -paddingFrames);
        int end = frames - (int)Math.Max(0, paddingFrames);
        int skipNow = Math.Min(_skip, frames);
        _skip -= skipNow;
        start = Math.Min(end, Math.Max(start, skipNow));
        return (start, end - start);
    }
}

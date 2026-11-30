namespace Arcadary.Core;

internal sealed class WebmChapter : IDisposable
{
    private readonly FileStream _file;
    private readonly WebmReader _reader;
    private Dav1dDecoder? _video;
    private OpusChapterDecoder? _audio;
    private IEnumerator<WebmReader.PacketHeader>? _audioPackets;
    private IEnumerator<WebmReader.Packet>? _videoPackets;
    private WebmReader.Packet? _pendingVideo;
    private long _target, _videoStart, _audioPosition;
    private bool _foundKeyframe, _pendingAudio;

    internal WebmChapter(string path, CancellationToken cancellationToken = default)
    {
        _file = File.OpenRead(path);
        try { _reader = new WebmReader(_file, cancellationToken); }
        catch
        {
            _file.Dispose();
            throw;
        }
    }

    internal long AudioPosition => _audioPosition;

    internal (long Frames, bool Complete) Measure(long target)
    {
        int skip = OpusChapterDecoder.PreSkip(_reader.Audio);
        long total = 0;
        // The two TOC bytes suffice to count frames without reading or decoding the full payload.
        foreach (var packet in _reader.ReadPackets(_reader.Audio.Number, payloadLimit: 2))
        {
            total += OpusChapterDecoder.CountFrames(packet, ref skip);
            if (total > target)
                return (total, false);
        }
        return (total, true);
    }

    internal void Start(string dav1dPath, long target)
    {
        _target = target;
        long timestamp = ToNanoseconds(target);
        var video = _reader.Seek(timestamp);
        _videoStart = video.Timestamp;
        _videoPackets = _reader.ReadPackets(_reader.Video.Number, video.ClusterOffset).GetEnumerator();

        _audioPackets = _reader.ReadPacketHeaders(_reader.Audio.Number).GetEnumerator();
        int preSkip = OpusChapterDecoder.PreSkip(_reader.Audio);
        long preRollTarget = Math.Max(0, target - OpusChapterDecoder.ToFrames(_reader.Audio.SeekPreRoll));
        while (_audioPosition < preRollTarget && _audioPackets.MoveNext())
        {
            int afterSkip = preSkip;
            int count = OpusChapterDecoder.CountFrames(_reader.ReadPacket(_audioPackets.Current, 2), ref afterSkip);
            if (_audioPosition + count > preRollTarget)
            {
                _pendingAudio = true;
                break;
            }
            _audioPosition += count;
            preSkip = afterSkip;
        }
        _audio = new OpusChapterDecoder(_reader.Audio, preSkip);
        _video = new Dav1dDecoder(dav1dPath);
        var config = _reader.Video.CodecPrivate.AsSpan(4);
        if (config.Length != 0 && !_video.TrySend(config, long.MinValue))
            throw new InvalidDataException("dav1d could not accept the AV1 configuration.");
    }

    internal bool TryReadAudio(out ReadOnlySpan<short> samples)
    {
        samples = default;
        while (_pendingAudio || _audioPackets!.MoveNext())
        {
            _pendingAudio = false;
            var pcm = _audio!.Decode(_reader.ReadPacket(_audioPackets!.Current));
            int frames = pcm.Length / 2;
            int skip = (int)Math.Clamp(_target - _audioPosition, 0, frames);
            _audioPosition += frames;
            if (skip == frames)
                continue;
            samples = pcm[(2 * skip)..];
            return true;
        }
        if (_audioPosition == 0)
            throw new InvalidDataException("WebM chapter contains no playable audio.");
        return false;
    }

    internal bool TryReadFrame(CancellationToken token, out Dav1dDecoder.Frame frame)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (_video!.TryReceive(ToNanoseconds(_target), out frame))
            {
                if (frame.Width != _reader.Video.Width || frame.Height != _reader.Video.Height)
                    throw new InvalidDataException("AV1 picture dimensions differ from the WebM track.");
                return true;
            }

            if (_pendingVideo is not { } packet)
            {
                if (!_videoPackets!.MoveNext())
                {
                    if (!_foundKeyframe)
                        throw new InvalidDataException("No AV1 keyframe at the WebM seek point.");
                    _video.Flush();
                    return false;
                }
                packet = _videoPackets.Current;
                if (!_foundKeyframe)
                {
                    if (!packet.Keyframe || packet.Timestamp < _videoStart)
                        continue;
                    _foundKeyframe = true;
                }
            }
            _pendingVideo = _video.TrySend(packet.Data, packet.Timestamp) ? null : packet;
        }
    }

    internal static long ToNanoseconds(long frames)
    {
        const int rate = OpusChapterDecoder.SampleRate;
        return frames / rate * 1_000_000_000 + frames % rate * 1_000_000_000 / rate;
    }

    public void Dispose()
    {
        _video?.Dispose();
        _audioPackets?.Dispose();
        _videoPackets?.Dispose();
        _file.Dispose();
    }
}

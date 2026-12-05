namespace Arcadary.Core;

internal sealed class WebmChapter : IDisposable
{
    private readonly FileStream _file;
    private readonly WebmReader _reader;
    private readonly Queue<WebmReader.Packet> _audioPackets = new();
    private readonly Queue<WebmReader.Packet> _videoPackets = new();
    private byte[] _audioBytes = [];
    private IEnumerator<WebmReader.Packet>? _packets;
    private OpusChapterDecoder? _audio;
    private long _target, _targetTimestamp, _videoStart;
    private long? _audioPosition;
    private bool _foundKeyframe, _hasAudio, _drainingVideo;

    internal WebmChapter(string path, CancellationToken token)
    {
        _file = File.OpenRead(path);
        try
        {
            _reader = new WebmReader(_file, token);
            FramesPerSecond = _reader.Video.FramesPerSecond ?? MeasureVideoRate();
        }
        catch
        {
            _file.Dispose();
            throw;
        }
    }

    internal double? Duration => _reader.Duration;
    internal double? FramesPerSecond { get; }

    private double? MeasureVideoRate()
    {
        // Older files can omit the track's DefaultDuration. Average several presentation
        // timestamps because WebM usually rounds individual frame times to milliseconds.
        var times = _reader.ReadPackets().Take(64).Where(packet => packet.Track == _reader.Video.Number)
            .Take(8).Select(packet => packet.Timestamp).ToArray();
        return times.Length > 1 && times[^1] > times[0]
            ? (times.Length - 1) / WebmTime.SecondsFromNanoseconds(times[^1] - times[0]) : null;
    }

    internal void Start(long target)
    {
        _target = target;
        _targetTimestamp = WebmTime.NanosecondsFromFrames(target);
        var cue = _reader.Seek(Math.Max(0, _targetTimestamp - _reader.Audio.SeekPreRoll));
        _videoStart = cue.Timestamp;
        _packets?.Dispose();
        _packets = _reader.ReadPackets(cue.ClusterOffset).GetEnumerator();
        _audioPackets.Clear();
        _videoPackets.Clear();
        bool startsChapter = _reader.StartsChapter(cue);
        _audio = new OpusChapterDecoder(_reader.Audio, startsChapter);
        _audioPosition = startsChapter ? 0 : null;
        _foundKeyframe = _hasAudio = _drainingVideo = false;
    }

    internal void StartVideo(Dav1dDecoder video)
    {
        video.Flush();
        var config = _reader.Video.CodecPrivate.AsSpan(4);
        if (config.IsEmpty)
            return;
        config.CopyTo(video.CreatePacket(config.Length, long.MinValue));
        video.SendPacket();
        if (video.HasPendingPacket)
            throw new InvalidDataException("dav1d could not accept the AV1 configuration.");
    }

    internal bool TryReadAudio(CancellationToken token, out ReadOnlySpan<short> samples)
    {
        while (TryTake(_audioPackets, _reader.Audio.Number, token, out var packet))
        {
            if (_audioBytes.Length < packet.Length)
                _audioBytes = new byte[Math.Max(packet.Length, Math.Max(512, 2 * _audioBytes.Length))];
            _reader.ReadPayload(packet, _audioBytes);
            var pcm = _audio!.Decode(_audioBytes.AsSpan(0, packet.Length), packet.DiscardPadding);
            int frames = pcm.Length / 2;
            _hasAudio |= frames > 0;
            // On a later cue, anchor to the first packet's timestamp. It includes the Opus pre-skip.
            long position = _audioPosition ?? _audio.PacketPosition(packet.Timestamp);
            int skip = (int)Math.Clamp(_target - position, 0, frames);
            _audioPosition = position + frames;
            if (skip == frames)
                continue;
            samples = pcm[(2 * skip)..];
            return true;
        }
        if (!_hasAudio)
            throw new InvalidDataException("WebM chapter contains no playable audio.");
        samples = default;
        return false;
    }

    internal bool TryReadFrame(Dav1dDecoder video, CancellationToken token, ref byte[]? buffer, out Dav1dDecoder.Frame frame)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (video.TryReceive(_targetTimestamp, ref buffer, out frame))
                return true;
            if (_drainingVideo)
                return video.TryTakeRetainedPicture(ref buffer, out frame);

            if (!video.HasPendingPacket)
            {
                if (!TryTake(_videoPackets, _reader.Video.Number, token, out var packet))
                {
                    if (!_foundKeyframe)
                        throw new InvalidDataException("No AV1 keyframe at the WebM seek point.");
                    _drainingVideo = true;
                    continue;
                }
                if (!_foundKeyframe)
                {
                    if (!packet.Keyframe || packet.Timestamp < _videoStart)
                        continue;
                    _foundKeyframe = true;
                }
                _reader.ReadPayload(packet, video.CreatePacket(packet.Length, packet.Timestamp));
            }
            video.SendPacket();
        }
    }

    private bool TryTake(Queue<WebmReader.Packet> queue, ulong track, CancellationToken token, out WebmReader.Packet packet)
    {
        token.ThrowIfCancellationRequested();
        if (queue.TryDequeue(out packet))
            return true;
        while (_packets!.MoveNext())
        {
            token.ThrowIfCancellationRequested();
            packet = _packets.Current;
            if (packet.Track == track)
                return true;
            if (packet.Track == _reader.Audio.Number)
                _audioPackets.Enqueue(packet);
            else if (packet.Track == _reader.Video.Number)
                _videoPackets.Enqueue(packet);
        }
        return false;
    }

    public void Dispose()
    {
        _packets?.Dispose();
        _file.Dispose();
    }
}

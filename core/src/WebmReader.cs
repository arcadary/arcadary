using System.Buffers.Binary;
using System.Text;

namespace Arcadary.Core;

internal sealed class WebmReader
{
    private const uint Segment = 0x18538067, Info = 0x1549A966, Tracks = 0x1654AE6B,
        Cues = 0x1C53BB6B, Cluster = 0x1F43B675;
    private const int MaxPacketBytes = 16 * 1024 * 1024;
    private readonly Stream _stream;
    private readonly CancellationToken _cancellation;
    private readonly long _segmentStart, _segmentEnd;
    private readonly List<(ulong Time, ulong Position)> _cues = [];
    private long _firstCluster = -1;
    private ulong _timestampScale = 1_000_000;
    private double? _duration;

    internal readonly record struct VideoTrack(ulong Number, int Width, int Height, byte[] CodecPrivate);
    internal readonly record struct AudioTrack(ulong Number, int Channels, double SamplingFrequency,
        byte[] CodecPrivate, long CodecDelay, long SeekPreRoll);
    internal readonly record struct Packet(ulong Track, long Timestamp, bool Keyframe, byte[] Data, long DiscardPadding);
    internal readonly record struct PacketHeader(ulong Track, long Timestamp, bool Keyframe, long DiscardPadding, long Offset, int Length);
    internal readonly record struct Cue(long Timestamp, long ClusterOffset);
    private readonly record struct Element(uint Id, long Start, long Data, long End, bool UnknownSize);
    private readonly record struct Block(ulong Track, short Time, byte Flags, long Data, int Length);

    internal VideoTrack Video { get; private set; }
    internal AudioTrack Audio { get; private set; }
    internal double? Duration => _duration * _timestampScale / 1_000_000_000;
    internal long FirstCluster => _firstCluster;

    // The caller owns the stream. Packet enumerators can be interleaved on one thread.
    internal WebmReader(Stream stream, CancellationToken cancellationToken = default)
    {
        if (!stream.CanRead || !stream.CanSeek)
            throw new ArgumentException("WebM requires a readable, seekable stream.", nameof(stream));
        _stream = stream;
        _cancellation = cancellationToken;
        stream.Position = 0;
        var header = ReadElement(stream.Length);
        if (header.Id != 0x1A45DFA3 || header.UnknownSize)
            throw Invalid("Missing EBML header.");
        string? docType = null;
        foreach (var child in Children(header))
            if (child.Id == 0x4282)
                docType = ReadText(child);
        if (docType != "webm")
            throw Invalid("EBML DocType must be webm.");

        stream.Position = header.End;
        var segment = ReadElement(stream.Length);
        while (segment.Id == 0xEC)
        {
            Skip(segment);
            segment = ReadElement(stream.Length);
        }
        if (segment.Id != Segment)
            throw Invalid("Missing WebM segment.");
        _segmentStart = segment.Data;
        _segmentEnd = segment.End;

        Element? cueTable = null;
        bool hasInfo = false, hasTracks = false;
        while (stream.Position < _segmentEnd)
        {
            long start = stream.Position;
            var item = ReadElement(_segmentEnd);
            switch (item.Id)
            {
                case Info when !hasInfo:
                    ReadInfo(item);
                    hasInfo = true;
                    break;
                case Tracks when !hasTracks:
                    ReadTracks(item);
                    hasTracks = true;
                    break;
                case Cues when cueTable is null:
                    cueTable = item;
                    break;
                case Cluster:
                    if (_firstCluster < 0)
                        _firstCluster = start;
                    if (item.UnknownSize)
                    {
                        SkipUnknownCluster(item);
                        continue;
                    }
                    break;
                case Info or Tracks or Cues:
                    throw Invalid("Duplicate WebM segment metadata.");
            }
            Skip(item);
        }

        if (Video.Number == 0 || Audio.Number == 0 || Video.Number == Audio.Number || _firstCluster < 0)
            throw Invalid("Expected AV1 video, Opus audio and a WebM cluster.");
        if (cueTable is { } cues)
        {
            ReadCues(cues);
            _cues.Sort(static (a, b) => a.Time.CompareTo(b.Time));
        }
    }

    internal Cue Seek(long timestamp)
    {
        int low = 0, high = _cues.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (ToTimestamp(_cues[mid].Time) <= timestamp)
                low = mid + 1;
            else
                high = mid;
        }

        if (low == 0)
            return new Cue(0, _firstCluster);

        var cue = _cues[low - 1];
        return new Cue(ToTimestamp(cue.Time), _segmentStart + (long)cue.Position);
    }

    internal IEnumerable<Packet> ReadPackets(ulong? track = null, long? fromCluster = null, int payloadLimit = MaxPacketBytes)
    {
        foreach (var header in ReadPacketHeaders(track, fromCluster))
            yield return ReadPacket(header, payloadLimit);
    }

    internal Packet ReadPacket(PacketHeader header, int payloadLimit = MaxPacketBytes)
    {
        _stream.Position = header.Offset;
        byte[] bytes = new byte[Math.Min(header.Length, payloadLimit)];
        ReadExactly(bytes);
        return new Packet(header.Track, header.Timestamp, header.Keyframe, bytes, header.DiscardPadding);
    }

    internal IEnumerable<PacketHeader> ReadPacketHeaders(ulong? track = null, long? fromCluster = null)
    {
        long position = fromCluster ?? _firstCluster;
        long end = _segmentEnd;
        while (position < end)
        {
            _stream.Position = position;
            var cluster = ReadElement(end);
            if (cluster.Id != Cluster)
            {
                Skip(cluster);
                position = cluster.End;
                continue;
            }

            long clusterTime = ReadClusterTimestamp(cluster);
            position = cluster.Data;
            while (position < cluster.End)
            {
                _stream.Position = position;
                var child = ReadElement(cluster.End);
                if (cluster.UnknownSize && IsSegmentElement(child.Id))
                    break;
                if (child.UnknownSize)
                    throw Invalid("Unexpected unknown size inside a WebM cluster.");
                position = child.End;
                if (child.Id is not (0xA3 or 0xA0))
                    continue;

                long padding = 0;
                bool keyframe;
                Block block;
                if (child.Id == 0xA3)
                {
                    block = ReadBlock(child);
                    keyframe = (block.Flags & 0x80) != 0;
                }
                else
                {
                    (block, keyframe, padding) = ReadBlockGroup(child);
                }

                long relative = block.Time * (long)_timestampScale;
                if (relative > long.MaxValue - clusterTime)
                    throw Invalid("WebM block timestamp is out of range.");
                if (track is not null && track != block.Track)
                    continue;
                yield return new PacketHeader(block.Track, clusterTime + relative, keyframe, padding, block.Data, block.Length);
            }
        }
    }

    private void ReadInfo(Element info)
    {
        foreach (var child in Children(info))
        {
            if (child.Id == 0x2AD7B1)
                _timestampScale = ReadUnsigned(child);
            else if (child.Id == 0x4489)
                _duration = ReadFloat(child);
        }
        if (_timestampScale == 0 || _timestampScale > (ulong)long.MaxValue / 32768 ||
            _duration is { } duration && (duration < 0 || duration * _timestampScale >= long.MaxValue))
            throw Invalid("Invalid WebM timing metadata.");
    }

    private void ReadTracks(Element tracks)
    {
        foreach (var entry in Children(tracks))
        {
            if (entry.Id != 0xAE)
                continue;

            ulong number = 0, type = 0;
            string? codec = null;
            byte[]? codecPrivate = null;
            long delay = 0, preRoll = 80_000_000;
            int width = 0, height = 0, channels = 1;
            double frequency = 8000;
            foreach (var child in Children(entry))
            {
                switch (child.Id)
                {
                    case 0xD7: number = ReadUnsigned(child); break;
                    case 0x83: type = ReadUnsigned(child); break;
                    case 0x86: codec = ReadText(child); break;
                    case 0x63A2: codecPrivate = ReadBytes(child, 64 * 1024); break;
                    case 0x56AA: delay = ReadNonnegative(child); break;
                    case 0x56BB: preRoll = ReadNonnegative(child); break;
                    case 0xE0:
                        foreach (var video in Children(child))
                        {
                            if (video.Id == 0xB0) width = ReadInt(video);
                            if (video.Id == 0xBA) height = ReadInt(video);
                        }
                        break;
                    case 0xE1:
                        foreach (var audio in Children(child))
                        {
                            if (audio.Id == 0x9F) channels = ReadInt(audio);
                            if (audio.Id == 0xB5) frequency = ReadFloat(audio);
                        }
                        break;
                }
            }

            if (number == 0)
                throw Invalid("Missing WebM track number.");
            if (type == 1)
            {
                if (Video.Number != 0 || codec != "V_AV1" || width <= 0 || height <= 0 ||
                    codecPrivate is not { Length: >= 4 } || codecPrivate[0] != 0x81)
                    throw Invalid("Invalid WebM AV1 track.");
                Video = new VideoTrack(number, width, height, codecPrivate);
            }
            else if (type == 2)
            {
                if (Audio.Number != 0 || codec != "A_OPUS" || channels is not (1 or 2) || frequency != 48000 ||
                    codecPrivate is not { Length: >= 19 } || !codecPrivate.AsSpan(0, 8).SequenceEqual("OpusHead"u8))
                    throw Invalid("Invalid WebM Opus track.");
                Audio = new AudioTrack(number, channels, frequency, codecPrivate, delay, preRoll);
            }
        }
    }

    private void ReadCues(Element cues)
    {
        foreach (var point in Children(cues))
        {
            if (point.Id != 0xBB)
                continue;
            ulong? time = null, videoPosition = null;
            foreach (var child in Children(point))
            {
                if (child.Id == 0xB3)
                    time = ReadUnsigned(child);
                if (child.Id != 0xB7)
                    continue;
                ulong track = 0;
                ulong? position = null;
                foreach (var field in Children(child))
                {
                    if (field.Id == 0xF7) track = ReadUnsigned(field);
                    if (field.Id == 0xF1) position = ReadUnsigned(field);
                }
                if (track == Video.Number)
                    videoPosition = position ?? throw Invalid("Missing WebM cue cluster position.");
            }
            if (time is null)
                throw Invalid("Missing WebM cue time.");
            if (videoPosition is not { } offset)
                continue;
            if (offset >= (ulong)(_segmentEnd - _segmentStart) || _cues.Count >= 100_000)
                throw Invalid("Invalid WebM cue table.");
            _stream.Position = _segmentStart + (long)offset;
            if (ReadElement(_segmentEnd).Id != Cluster)
                throw Invalid("WebM cue does not point to a cluster.");
            ToTimestamp(time.Value);
            _cues.Add((time.Value, offset));
        }
    }

    private long ReadClusterTimestamp(Element cluster)
    {
        _stream.Position = cluster.Data;
        while (_stream.Position < cluster.End)
        {
            var child = ReadElement(cluster.End);
            if (cluster.UnknownSize && IsSegmentElement(child.Id))
                break;
            if (child.Id == 0xE7)
                return ToTimestamp(ReadUnsigned(child));
            Skip(child);
        }
        throw Invalid("Missing WebM cluster timestamp.");
    }

    private Block ReadBlock(Element element)
    {
        _stream.Position = element.Data;
        ulong track = ReadVint(element.End, out _, maxLength: 8);
        if (track == 0 || element.End - _stream.Position < 4)
            throw Invalid("Truncated WebM block.");
        Span<byte> header = stackalloc byte[3];
        ReadExactly(header);
        if ((header[2] & 0x06) != 0)
            throw Invalid("Laced WebM blocks are unsupported.");
        long length = element.End - _stream.Position;
        if (length > MaxPacketBytes)
            throw Invalid("WebM block is too large.");
        return new Block(track, BinaryPrimitives.ReadInt16BigEndian(header), header[2], _stream.Position, (int)length);
    }

    private (Block Block, bool Keyframe, long Padding) ReadBlockGroup(Element group)
    {
        Block? block = null;
        bool keyframe = true;
        long padding = 0;
        foreach (var child in Children(group))
        {
            switch (child.Id)
            {
                case 0xA1 when block is null: block = ReadBlock(child); break;
                case 0xA1: throw Invalid("Duplicate WebM block.");
                case 0xFB: keyframe = false; break;
                case 0x75A2: padding = ReadSigned(child); break;
            }
        }
        return (block ?? throw Invalid("Missing WebM block."), keyframe, padding);
    }

    private long ToTimestamp(ulong value)
    {
        if (value > (ulong)long.MaxValue / _timestampScale)
            throw Invalid("WebM timestamp is out of range.");
        return (long)(value * _timestampScale);
    }

    private static bool IsSegmentElement(uint id) => id is Segment or Info or Tracks or Cues or Cluster
        or 0x114D9B74 or 0x1941A469 or 0x1043A770 or 0x1254C367;

    private void SkipUnknownCluster(Element cluster)
    {
        while (_stream.Position < cluster.End)
        {
            var child = ReadElement(cluster.End);
            if (IsSegmentElement(child.Id))
            {
                _stream.Position = child.Start;
                return;
            }
            Skip(child);
        }
    }

    private IEnumerable<Element> Children(Element parent)
    {
        if (parent.UnknownSize)
            throw Invalid("Unexpected unknown WebM element size.");
        long position = parent.Data;
        while (position < parent.End)
        {
            _stream.Position = position;
            var child = ReadElement(parent.End);
            if (child.UnknownSize)
                throw Invalid("Unexpected unknown WebM element size.");
            position = child.End;
            yield return child;
        }
    }

    private void Skip(Element item)
    {
        if (item.UnknownSize)
            throw Invalid("Unexpected unknown WebM element size.");
        _stream.Position = item.End;
    }

    private Element ReadElement(long parentEnd)
    {
        _cancellation.ThrowIfCancellationRequested();
        long start = _stream.Position;
        ulong id = ReadVint(parentEnd, out _, maxLength: 4, isId: true);
        ulong size = ReadVint(parentEnd, out int sizeLength, maxLength: 8);
        long data = _stream.Position;
        bool unknown = size == (1UL << (7 * sizeLength)) - 1;
        if (!unknown && size > (ulong)(parentEnd - data))
            throw Invalid("WebM element extends beyond its parent.");
        return new Element((uint)id, start, data, unknown ? parentEnd : data + (long)size, unknown);
    }

    private ulong ReadVint(long end, out int length, int maxLength, bool isId = false)
    {
        int first = ReadByte(end);
        int marker = 0x80;
        length = 1;
        while (marker != 0 && (first & marker) == 0)
        {
            marker >>= 1;
            length++;
        }
        if (length > maxLength)
            throw Invalid("Invalid EBML variable-length integer.");

        ulong value = (uint)(isId ? first : first & (marker - 1));
        for (int i = 1; i < length; i++)
            value = (value << 8) | (uint)ReadByte(end);
        if (isId && value == (1UL << (7 * length + 1)) - 1)
            throw Invalid("Reserved EBML element ID.");
        return value;
    }

    private int ReadByte(long end)
    {
        int value = _stream.Position < end ? _stream.ReadByte() : -1;
        return value >= 0 ? value : throw Invalid("Truncated WebM element.");
    }

    private ulong ReadUnsigned(Element item)
    {
        int length = IntegerLength(item);
        _stream.Position = item.Data;
        ulong value = 0;
        for (int i = 0; i < length; i++)
            value = (value << 8) | (uint)ReadByte(item.End);
        return value;
    }

    private long ReadSigned(Element item)
    {
        int shift = (8 - IntegerLength(item)) * 8;
        return (long)(ReadUnsigned(item) << shift) >> shift;
    }

    private int ReadInt(Element item) => ReadUnsigned(item) is var value && value <= int.MaxValue
        ? (int)value : throw Invalid("WebM integer is out of range.");

    private long ReadNonnegative(Element item) => ReadUnsigned(item) is var value && value <= long.MaxValue
        ? (long)value : throw Invalid("WebM integer is out of range.");

    private static int IntegerLength(Element item) => item.End - item.Data is >= 0 and <= 8
        ? (int)(item.End - item.Data) : throw Invalid("Invalid WebM integer length.");

    private double ReadFloat(Element item)
    {
        double value = (item.End - item.Data) switch
        {
            4 => BitConverter.Int32BitsToSingle((int)ReadUnsigned(item)),
            8 => BitConverter.Int64BitsToDouble((long)ReadUnsigned(item)),
            _ => throw Invalid("Invalid WebM float length."),
        };
        return double.IsFinite(value) ? value : throw Invalid("Invalid WebM floating-point value.");
    }

    private string ReadText(Element item) => Encoding.ASCII.GetString(ReadBytes(item, 256));

    private byte[] ReadBytes(Element item, int maximum)
    {
        long length = item.End - item.Data;
        if (length > maximum)
            throw Invalid("WebM metadata is too large.");
        _stream.Position = item.Data;
        var bytes = new byte[(int)length];
        ReadExactly(bytes);
        return bytes;
    }

    private void ReadExactly(Span<byte> bytes)
    {
        try { _stream.ReadExactly(bytes); }
        catch (EndOfStreamException) { throw Invalid("Truncated WebM data."); }
    }

    private static InvalidDataException Invalid(string message) => new(message);
}

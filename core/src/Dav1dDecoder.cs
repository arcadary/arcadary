using System.Runtime.InteropServices;

namespace Arcadary.Core;

internal sealed unsafe class Dav1dDecoder : IDisposable
{
    private const int MaxPixels = 4096 * 2304;
    private static readonly int Again = OperatingSystem.IsMacOS() ? -35 : -11;
    private nint _library, _context;
    private readonly delegate* unmanaged[Cdecl]<Data*, nuint, byte*> _create;
    private readonly delegate* unmanaged[Cdecl]<Data*, void> _unrefData;
    private readonly delegate* unmanaged[Cdecl]<nint, Data*, int> _send;
    private readonly delegate* unmanaged[Cdecl]<nint, Picture*, int> _getPicture;
    private readonly delegate* unmanaged[Cdecl]<Picture*, void> _unrefPicture;
    private readonly delegate* unmanaged[Cdecl]<nint, void> _flush;
    private readonly delegate* unmanaged[Cdecl]<nint*, void> _close;
    private Data _pending;
    private Picture _retainedPicture;

    internal readonly record struct Frame(long Timestamp, int Width, int Height, bool Bt709, bool FullRange,
        ReadOnlyMemory<byte> Y, ReadOnlyMemory<byte> U, ReadOnlyMemory<byte> V);

    internal Dav1dDecoder(string path)
    {
        _library = NativeLibrary.Load(path);
        try
        {
            var version = (delegate* unmanaged[Cdecl]<nint>)Export("dav1d_version");
            if (Marshal.PtrToStringUTF8(version()) != "1.5.5" || !Environment.Is64BitProcess)
                throw new InvalidDataException("Expected the 64-bit dav1d 1.5.5 build.");

            _create = (delegate* unmanaged[Cdecl]<Data*, nuint, byte*>)Export("dav1d_data_create");
            _unrefData = (delegate* unmanaged[Cdecl]<Data*, void>)Export("dav1d_data_unref");
            _send = (delegate* unmanaged[Cdecl]<nint, Data*, int>)Export("dav1d_send_data");
            _getPicture = (delegate* unmanaged[Cdecl]<nint, Picture*, int>)Export("dav1d_get_picture");
            _unrefPicture = (delegate* unmanaged[Cdecl]<Picture*, void>)Export("dav1d_picture_unref");
            _flush = (delegate* unmanaged[Cdecl]<nint, void>)Export("dav1d_flush");
            _close = (delegate* unmanaged[Cdecl]<nint*, void>)Export("dav1d_close");
            var defaults = (delegate* unmanaged[Cdecl]<Settings*, void>)Export("dav1d_default_settings");
            var open = (delegate* unmanaged[Cdecl]<nint*, Settings*, int>)Export("dav1d_open");

            Settings settings = default;
            defaults(&settings);
            settings.Threads = Math.Min(4, Environment.ProcessorCount);
            settings.MaxFrameDelay = 2;
            settings.FrameSizeLimit = MaxPixels;
            nint context = 0;
            int result = open(&context, &settings);
            _context = context;
            Check(result, "open");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private nint Export(string name) => NativeLibrary.GetExport(_library, name);

    internal bool HasPendingPacket => _pending.Bytes != 0;

    internal Span<byte> CreatePacket(int length, long timestamp)
    {
        fixed (Data* data = &_pending)
        {
            byte* buffer = _create(data, (nuint)length);
            if (buffer is null)
                throw new InvalidDataException("dav1d could not allocate an AV1 packet.");
            data->Properties.Timestamp = timestamp;
            return new Span<byte>(buffer, length);
        }
    }

    internal void SendPacket()
    {
        fixed (Data* data = &_pending)
        {
            int result = _send(_context, data);
            if (result != Again)
                Check(result, "decode packet");
        }
    }

    internal bool TryReceive(long targetTimestamp, ref byte[]? buffer, out Frame frame)
    {
        if (_retainedPicture.Ref != 0 && _retainedPicture.Properties.Timestamp > targetTimestamp)
            return TryTakeRetainedPicture(ref buffer, out frame);

        frame = default;
        while (true)
        {
            Picture picture = default;
            int result = _getPicture(_context, &picture);
            if (result == Again)
                return false;
            Check(result, "get picture");
            long timestamp = picture.Properties.Timestamp;
            if (timestamp < targetTimestamp)
            {
                ReleaseRetainedPicture();
                _retainedPicture = picture;
                continue;
            }

            // Present the picture that covers the seek target, then return its successor on the next read.
            if (timestamp > targetTimestamp && _retainedPicture.Ref != 0)
                (picture, _retainedPicture) = (_retainedPicture, picture);
            else
                ReleaseRetainedPicture();
            frame = CopyAndReleasePicture(ref picture, ref buffer);
            return true;
        }
    }

    internal bool TryTakeRetainedPicture(ref byte[]? buffer, out Frame frame)
    {
        frame = default;
        if (_retainedPicture.Ref == 0)
            return false;
        frame = CopyAndReleasePicture(ref _retainedPicture, ref buffer);
        return true;
    }

    private Frame CopyAndReleasePicture(ref Picture picture, ref byte[]? buffer)
    {
        try { return CopyPlanes(picture, ref buffer); }
        finally
        {
            fixed (Picture* native = &picture)
                _unrefPicture(native);
        }
    }

    private void ReleaseRetainedPicture()
    {
        if (_retainedPicture.Ref != 0)
            fixed (Picture* picture = &_retainedPicture)
                _unrefPicture(picture);
    }

    internal void Flush()
    {
        ReleasePacket();
        ReleaseRetainedPicture();
        _flush(_context);
    }

    private void ReleasePacket()
    {
        if (HasPendingPacket)
            fixed (Data* data = &_pending)
                _unrefData(data);
    }

    private static Frame CopyPlanes(in Picture picture, ref byte[]? buffer)
    {
        int width = picture.Width, height = picture.Height;
        if (picture.BitsPerComponent != 8 || picture.Layout != 1 || width <= 0 || height <= 0 ||
            (long)width * height > MaxPixels || picture.Sequence is null)
            throw new InvalidDataException("Expected an 8-bit AV1 I420 picture.");

        int chromaWidth = (width + 1) / 2, chromaHeight = (height + 1) / 2;
        int ySize = width * height, chromaSize = chromaWidth * chromaHeight;
        int size = ySize + 2 * chromaSize;
        if (buffer?.Length != size)
            buffer = new byte[size];

        var y = buffer.AsMemory(0, ySize);
        var u = buffer.AsMemory(ySize, chromaSize);
        var v = buffer.AsMemory(ySize + chromaSize, chromaSize);
        CopyPlane(picture.Y, picture.YStride, width, height, y.Span);
        CopyPlane(picture.U, picture.UvStride, chromaWidth, chromaHeight, u.Span);
        CopyPlane(picture.V, picture.UvStride, chromaWidth, chromaHeight, v.Span);
        return new Frame(picture.Properties.Timestamp, width, height,
            picture.Sequence->Matrix == 1, picture.Sequence->ColorRange != 0, y, u, v);
    }

    private static void CopyPlane(byte* source, nint stride, int width, int height, Span<byte> destination)
    {
        for (int row = 0; row < height; row++)
            new ReadOnlySpan<byte>(source + row * stride, width).CopyTo(destination.Slice(row * width, width));
    }

    private static void Check(int result, string operation)
    {
        if (result < 0)
            throw new InvalidDataException($"dav1d could not {operation} ({result}).");
    }

    public void Dispose()
    {
        if (_context != 0)
        {
            ReleasePacket();
            ReleaseRetainedPicture();
            nint context = _context;
            _close(&context);
            _context = 0;
        }
        if (_library != 0)
        {
            NativeLibrary.Free(_library);
            _library = 0;
        }
    }

    // The 64-bit C layout is from dav1d 1.5.5's dav1d.h, data.h, common.h and picture.h.
    [StructLayout(LayoutKind.Sequential)]
    private struct Settings
    {
        internal int Threads, MaxFrameDelay, ApplyGrain, OperatingPoint, AllLayers;
        internal uint FrameSizeLimit;
        internal nint AllocatorCookie, AllocatePicture, ReleasePicture, LoggerCookie, Log;
        internal int StrictCompliance, OutputInvisibleFrames, InloopFilters, DecodeFrameType;
        internal fixed byte Reserved[16];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataProps
    {
        internal long Timestamp, Duration, Offset;
        internal nuint Size;
        internal nint UserData, UserDataRef;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Data
    {
        internal nint Bytes;
        internal nuint Size;
        internal nint Ref;
        internal DataProps Properties;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Picture
    {
        internal SequenceHeader* Sequence;
        internal nint FrameHeader;
        internal byte* Y, U, V;
        internal nint YStride, UvStride;
        internal int Width, Height, Layout, BitsPerComponent;
        internal DataProps Properties;
        internal nint ContentLight, MasteringDisplay, ItuT35;
        internal nuint ItuT35Count;
        internal fixed ulong Reserved[4];
        internal nint FrameHeaderRef, SequenceRef, ContentLightRef, MasteringDisplayRef, ItuT35Ref;
        internal fixed ulong ReservedRefs[4];
        internal nint Ref, AllocatorData;
    }

    // Only this prefix of Dav1dSequenceHeader is read. The decoder owns the full struct.
    [StructLayout(LayoutKind.Sequential)]
    private struct SequenceHeader
    {
        internal byte Profile;
        internal int MaxWidth, MaxHeight, Layout, Primaries, Transfer, Matrix, ChromaPosition;
        internal byte HighBitDepth, ColorRange;
    }
}

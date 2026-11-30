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
    private byte[] _rgba = [];

    internal readonly record struct Frame(long Timestamp, int Width, int Height, ReadOnlyMemory<byte> Rgba);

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
            settings.MaxFrameDelay = 1;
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

    internal bool TrySend(ReadOnlySpan<byte> bytes, long timestamp)
    {
        Data data = default;
        byte* buffer = _create(&data, (nuint)bytes.Length);
        if (buffer is null)
            throw new InvalidDataException("dav1d could not allocate an AV1 packet.");
        try
        {
            bytes.CopyTo(new Span<byte>(buffer, bytes.Length));
            data.Properties.Timestamp = timestamp;
            int result = _send(_context, &data);
            if (result == Again)
                return false;
            Check(result, "decode packet");
            return true;
        }
        finally
        {
            _unrefData(&data);
        }
    }

    // The returned RGBA span is reused by the next successful receive.
    internal bool TryReceive(long minimumTimestamp, out Frame frame)
    {
        frame = default;
        while (true)
        {
            Picture picture = default;
            int result = _getPicture(_context, &picture);
            if (result == Again)
                return false;
            Check(result, "get picture");
            try
            {
                if (picture.Properties.Timestamp < minimumTimestamp)
                    continue;
                Convert(picture);
                frame = new Frame(picture.Properties.Timestamp, picture.Width, picture.Height, _rgba);
                return true;
            }
            finally
            {
                _unrefPicture(&picture);
            }
        }
    }

    internal void Flush() => _flush(_context);

    private void Convert(in Picture picture)
    {
        int width = picture.Width, height = picture.Height;
        if (picture.BitsPerComponent != 8 || picture.Layout != 1 || width <= 0 || height <= 0 ||
            (long)width * height > MaxPixels || picture.Sequence is null)
            throw new InvalidDataException("Expected an 8-bit AV1 I420 picture.");

        int size = width * height * 4;
        if (_rgba.Length != size)
            _rgba = new byte[size];

        bool bt709 = picture.Sequence->Matrix == 1;
        bool full = picture.Sequence->ColorRange != 0;
        int yScale = full ? 256 : 298;
        int yBias = full ? 0 : 16;
        var (rv, gu, gv, bu) = (bt709, full) switch
        {
            (true, true) => (403, 48, 120, 475),
            (true, false) => (459, 55, 136, 541),
            (false, true) => (359, 88, 183, 454),
            _ => (409, 100, 208, 516),
        };
        int output = 0;
        for (int row = 0; row < height; row++)
        {
            byte* y = picture.Y + row * picture.YStride;
            byte* u = picture.U + (row / 2) * picture.UvStride;
            byte* v = picture.V + (row / 2) * picture.UvStride;
            for (int x = 0; x < width; x++)
            {
                int luma = (y[x] - yBias) * yScale + 128;
                int cb = u[x / 2] - 128, cr = v[x / 2] - 128;
                _rgba[output++] = (byte)Math.Clamp((luma + rv * cr) >> 8, 0, 255);
                _rgba[output++] = (byte)Math.Clamp((luma - gu * cb - gv * cr) >> 8, 0, 255);
                _rgba[output++] = (byte)Math.Clamp((luma + bu * cb) >> 8, 0, 255);
                _rgba[output++] = 255;
            }
        }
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

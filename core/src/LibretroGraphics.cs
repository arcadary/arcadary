using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Arcadary.Core;

// RETRO_ENVIRONMENT_SET_HW_RENDER. Libretro supplies no userdata to its GL callbacks.
internal sealed unsafe class LibretroGraphics : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Callback
    {
        internal uint Type;
        internal delegate* unmanaged[Cdecl]<void> Reset;
        internal delegate* unmanaged[Cdecl]<nuint> Framebuffer;
        internal delegate* unmanaged[Cdecl]<byte*, nint> GetProcAddress;
        internal byte Depth, Stencil, BottomLeft;
        internal uint Major, Minor;
        internal byte Cache;
        internal delegate* unmanaged[Cdecl]<void> Destroy;
        internal byte Debug;
    }

    [ThreadStatic] private static LibretroGraphics? s_current;
    private readonly OffscreenGl _context;
    private readonly Callback _callback;
    private uint _framebuffer;
    private bool _initialized;
    private byte[] _pixels = [], _row = [];
    private delegate* unmanaged<uint, uint, void> _bindFramebuffer, _bindBuffer;
    private delegate* unmanaged<uint, int, void> _pixelStore;
    private delegate* unmanaged<uint, int*, void> _get;
    private delegate* unmanaged<int, int, int, int, uint, uint, void*, void> _read;

    private LibretroGraphics(OffscreenGl context, Callback callback) => (_context, _callback) = (context, callback);

    internal static LibretroGraphics? Create(void* data)
    {
        var request = (Callback*)data;
        if (request == null || request->Type is not (1 or 3) || request->Reset == null || s_current != null)
            return null;
        LibretroGraphics? graphics = null;
        try
        {
            bool core = request->Type == 3;
            int major = core ? (int)request->Major : 3, minor = core ? (int)request->Minor : 2;
            var context = OffscreenGl.Open(major, minor, core);
            graphics = new(context, *request);
            graphics.PrepareFramebuffer();
            request->Framebuffer = &Framebuffer;
            request->GetProcAddress = &GetProcAddress;
            s_current = graphics;
            return graphics;
        }
        catch (Exception)
        {
            // The core can negotiate a different context. Never unwind through the native callback.
            graphics?.Dispose();
            return null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nuint Framebuffer() => s_current?._framebuffer ?? 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint GetProcAddress(byte* symbol)
    {
        try { return symbol == null ? 0 : s_current?._context.Find(Marshal.PtrToStringUTF8((nint)symbol)!) ?? 0; }
        catch (Exception) { return 0; }
    }

    internal void Reset()
    {
        _callback.Reset();
        _initialized = true;
    }

    private nint Require(string name)
    {
        nint address = _context.Find(name);
        return address != 0 ? address : throw new EntryPointNotFoundException(name);
    }

    private void PrepareFramebuffer()
    {
        const uint framebuffer = 0x8D40, renderbuffer = 0x8D41;
        _bindFramebuffer = (delegate* unmanaged<uint, uint, void>)Require("glBindFramebuffer");
        _bindBuffer = (delegate* unmanaged<uint, uint, void>)Require("glBindBuffer");
        _pixelStore = (delegate* unmanaged<uint, int, void>)Require("glPixelStorei");
        _get = (delegate* unmanaged<uint, int*, void>)Require("glGetIntegerv");
        _read = (delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)Require("glReadPixels");
        var generate = (delegate* unmanaged<int, uint*, void>)Require("glGenFramebuffers");
        var status = (delegate* unmanaged<uint, uint>)Require("glCheckFramebufferStatus");
        uint id;
        generate(1, &id);
        _bindFramebuffer(framebuffer, id);
        Attach(0x8CE0, 0x8058); // GL_COLOR_ATTACHMENT0, RGBA8
        if (_callback.Stencil != 0)
            Attach(0x821A, 0x88F0); // GL_DEPTH_STENCIL_ATTACHMENT, DEPTH24_STENCIL8
        else if (_callback.Depth != 0)
            Attach(0x8D00, 0x81A6); // GL_DEPTH_ATTACHMENT, DEPTH_COMPONENT24
        if (id == 0 || status(framebuffer) != 0x8CD5)
            throw new EmulatorLoadException("Incomplete OpenGL framebuffer.");
        _framebuffer = id;
        _bindFramebuffer(framebuffer, 0);

        void Attach(uint attachment, uint format)
        {
            var create = (delegate* unmanaged<int, uint*, void>)Require("glGenRenderbuffers");
            var bind = (delegate* unmanaged<uint, uint, void>)Require("glBindRenderbuffer");
            var allocate = (delegate* unmanaged<uint, uint, int, int, void>)Require("glRenderbufferStorage");
            var attach = (delegate* unmanaged<uint, uint, uint, uint, void>)Require("glFramebufferRenderbuffer");
            uint buffer;
            create(1, &buffer);
            bind(renderbuffer, buffer);
            allocate(renderbuffer, format, NesSession.MaxFrameDimension, NesSession.MaxFrameDimension);
            attach(framebuffer, attachment, renderbuffer, buffer);
            bind(renderbuffer, 0);
        }
    }

    internal void ReadFrame(NesSession session, uint width, uint height)
    {
        if (width is 0 or > NesSession.MaxFrameDimension || height is 0 or > NesSession.MaxFrameDimension)
        {
            session.ReceiveVideo((void*)-1, 0, 0, 0);
            return;
        }
        session.PixelFormat = 1;
        fixed (byte* pixels = ReadPixels((int)width, (int)height))
            session.ReceiveVideo(pixels, width, height, width * 4);
    }

    internal ReadOnlySpan<byte> ReadPixels(int width, int height)
    {
        const uint readFramebuffer = 0x8CA8, packBuffer = 0x88EB;
        int stride = checked(width * 4), size = checked(stride * height);
        if (_pixels.Length != size) _pixels = new byte[size];
        int previousRead, previousBuffer;
        _get(0x8CAA, &previousRead);
        _get(0x88ED, &previousBuffer);
        _bindFramebuffer(readFramebuffer, _framebuffer);
        _bindBuffer(packBuffer, 0);
        // Reset the core's pack layout before writing into a tightly sized managed array.
        ReadOnlySpan<uint> pack = [0x0D05, 0x0D02, 0x0D03, 0x0D04]; // alignment, row length, skipped rows and pixels
        int* previous = stackalloc int[4];
        for (int i = 0; i < pack.Length; i++)
        {
            _get(pack[i], previous + i);
            _pixelStore(pack[i], i == 0 ? 1 : 0);
        }
        fixed (byte* data = _pixels)
            _read(0, 0, width, height, 0x80E1, 0x1401, data); // BGRA, unsigned byte
        for (int i = 0; i < pack.Length; i++) _pixelStore(pack[i], previous[i]);
        _bindBuffer(packBuffer, (uint)previousBuffer);
        _bindFramebuffer(readFramebuffer, (uint)previousRead);
        if (_callback.BottomLeft != 0)
        {
            if (_row.Length != stride) _row = new byte[stride];
            for (int y = 0; y < height / 2; y++)
            {
                var top = _pixels.AsSpan(y * stride, stride);
                var bottom = _pixels.AsSpan((height - 1 - y) * stride, stride);
                top.CopyTo(_row);
                bottom.CopyTo(top);
                _row.CopyTo(bottom);
            }
        }
        return _pixels;
    }

    public void Dispose()
    {
        if (_initialized && _callback.Destroy != null) _callback.Destroy();
        _initialized = false;
        s_current = null;
        _context.Dispose(); // The private context owns every attachment.
    }
}

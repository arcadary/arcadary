using System.Runtime.InteropServices;

namespace Arcadary.Core;

// Owned by the emulation thread. The window and GL context used by Godot stay on its render thread.
internal abstract unsafe class OffscreenGl : IDisposable
{
    internal static OffscreenGl Open(int major, int minor, bool core)
    {
        OffscreenGl context = OperatingSystem.IsMacOS() ? new Cgl() :
            OperatingSystem.IsWindows() ? new Wgl() : new Egl();
        try
        {
            context.Initialize(major, minor, core);
            return context;
        }
        catch
        {
            context.Dispose();
            throw;
        }
    }

    protected abstract void Initialize(int major, int minor, bool core);
    internal abstract nint Find(string name);
    public abstract void Dispose();

    private static void Require(bool success)
    {
        if (!success)
            throw new EmulatorLoadException("Could not start an offscreen OpenGL context.");
    }

    private sealed class Cgl : OffscreenGl
    {
        private const string Library = "/System/Library/Frameworks/OpenGL.framework/OpenGL";
        private nint _library, _context;

        protected override void Initialize(int major, int minor, bool core)
        {
            Require(major < 4 || major == 4 && minor <= 1);
            _library = NativeLibrary.Load(Library);
            // kCGLPFAOpenGLProfile, GL4 core, allow offline renderers.
            int* attributes = stackalloc int[] { 99, 0x4100, 96, 0 };
            Require(CGLChoosePixelFormat(attributes, out var format, out _) == 0 && format != 0);
            try { Require(CGLCreateContext(format, 0, out _context) == 0); }
            finally { CGLDestroyPixelFormat(format); }
            Require(CGLSetCurrentContext(_context) == 0);
        }

        internal override nint Find(string name) => NativeLibrary.TryGetExport(_library, name, out var address) ? address : 0;

        public override void Dispose()
        {
            if (_context != 0)
            {
                CGLSetCurrentContext(0);
                CGLDestroyContext(_context);
            }
            if (_library != 0) NativeLibrary.Free(_library);
        }

        [DllImport(Library)] private static extern int CGLChoosePixelFormat(int* attributes, out nint format, out int count);
        [DllImport(Library)] private static extern int CGLDestroyPixelFormat(nint format);
        [DllImport(Library)] private static extern int CGLCreateContext(nint format, nint share, out nint context);
        [DllImport(Library)] private static extern int CGLSetCurrentContext(nint context);
        [DllImport(Library)] private static extern int CGLDestroyContext(nint context);
    }

    private sealed class Egl : OffscreenGl
    {
        private const string Library = "libEGL.so.1";
        private nint _display, _surface, _context;

        protected override void Initialize(int major, int minor, bool core)
        {
            // Prefer a separate surfaceless Mesa display so eglTerminate cannot affect Godot's display.
            var display = eglGetPlatformDisplay(0x31DD, 0, null);
            if (display == 0 || eglInitialize(display, null, null) == 0)
            {
                display = eglGetDisplay(0);
                Require(display != 0 && eglInitialize(display, null, null) != 0);
            }
            _display = display;
            const int none = 0x3038, surfaceType = 0x3033, renderableType = 0x3040, openGL = 0x30A2;
            Require(eglBindAPI(openGL) != 0);
            int* configAttributes = stackalloc int[] { surfaceType, 1, renderableType, 8, none };
            Require(eglChooseConfig(display, configAttributes, out var config, 1, out int count) != 0 && count == 1);
            int* pbuffer = stackalloc int[] { 0x3057, 1, 0x3056, 1, none };
            _surface = eglCreatePbufferSurface(display, config, pbuffer);
            Require(_surface != 0);
            int* attributes = stackalloc int[] { 0x3098, major, 0x30FB, minor, 0x30FD, core ? 1 : 2, none };
            _context = eglCreateContext(display, config, 0, attributes);
            Require(_context != 0 && eglMakeCurrent(display, _surface, _surface, _context) != 0);
        }

        internal override nint Find(string name) => eglGetProcAddress(name);

        public override void Dispose()
        {
            if (_display == 0) return;
            eglMakeCurrent(_display, 0, 0, 0);
            if (_context != 0) eglDestroyContext(_display, _context);
            if (_surface != 0) eglDestroySurface(_display, _surface);
            eglTerminate(_display);
        }

        [DllImport(Library)] private static extern nint eglGetDisplay(nint native);
        [DllImport(Library)] private static extern nint eglGetPlatformDisplay(uint platform, nint native, nint* attributes);
        [DllImport(Library)] private static extern int eglInitialize(nint display, int* major, int* minor);
        [DllImport(Library)] private static extern int eglBindAPI(uint api);
        [DllImport(Library)] private static extern int eglChooseConfig(nint display, int* attributes, out nint config, int size, out int count);
        [DllImport(Library)] private static extern nint eglCreatePbufferSurface(nint display, nint config, int* attributes);
        [DllImport(Library)] private static extern nint eglCreateContext(nint display, nint config, nint share, int* attributes);
        [DllImport(Library)] private static extern int eglMakeCurrent(nint display, nint draw, nint read, nint context);
        [DllImport(Library)] private static extern int eglDestroyContext(nint display, nint context);
        [DllImport(Library)] private static extern int eglDestroySurface(nint display, nint surface);
        [DllImport(Library)] private static extern int eglTerminate(nint display);
        [DllImport(Library)] private static extern nint eglGetProcAddress(string name);
    }

    private sealed class Wgl : OffscreenGl
    {
        private const string Library = "opengl32.dll";
        private nint _library, _window, _dc, _context;

        protected override void Initialize(int major, int minor, bool core)
        {
            _library = NativeLibrary.Load(Library, typeof(Wgl).Assembly, DllImportSearchPath.System32);
            _window = CreateWindowExW(0, "STATIC", "", 0x80000000, 0, 0, 1, 1, 0, 0, 0, 0);
            Require(_window != 0);
            _dc = GetDC(_window);
            Require(_dc != 0);
            var format = new PixelFormat { Size = 40, Version = 1, Flags = 0x24, ColorBits = 32 };
            int index = ChoosePixelFormat(_dc, ref format);
            Require(index != 0 && SetPixelFormat(_dc, index, ref format));
            // WGL requires a current context to resolve its versioned context constructor.
            _context = wglCreateContext(_dc);
            Require(_context != 0 && wglMakeCurrent(_dc, _context));
            var create = (delegate* unmanaged<nint, nint, int*, nint>)Find("wglCreateContextAttribsARB");
            Require(create != null);
            int* attributes = stackalloc int[] { 0x2091, major, 0x2092, minor, 0x9126, core ? 1 : 2, 0 };
            nint versioned = create(_dc, 0, attributes);
            Require(versioned != 0);
            wglMakeCurrent(0, 0);
            wglDeleteContext(_context);
            _context = versioned;
            Require(wglMakeCurrent(_dc, _context));
        }

        internal override nint Find(string name)
        {
            nint address = wglGetProcAddress(name);
            if (address is not (0 or 1 or 2 or 3 or -1)) return address;
            return NativeLibrary.TryGetExport(_library, name, out address) ? address : 0;
        }

        public override void Dispose()
        {
            if (_context != 0)
            {
                wglMakeCurrent(0, 0);
                wglDeleteContext(_context);
            }
            if (_dc != 0) ReleaseDC(_window, _dc);
            if (_window != 0) DestroyWindow(_window);
            if (_library != 0) NativeLibrary.Free(_library);
        }

        [StructLayout(LayoutKind.Sequential, Size = 40)]
        private struct PixelFormat
        {
            internal ushort Size, Version;
            internal uint Flags;
            internal byte Type, ColorBits;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern nint CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y,
            int width, int height, nint parent, nint menu, nint instance, nint data);
        [DllImport("user32.dll")] private static extern nint GetDC(nint window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
        [DllImport("gdi32.dll")] private static extern int ChoosePixelFormat(nint dc, ref PixelFormat format);
        [DllImport("gdi32.dll")] private static extern bool SetPixelFormat(nint dc, int index, ref PixelFormat format);
        [DllImport(Library)] private static extern nint wglCreateContext(nint dc);
        [DllImport(Library)] private static extern bool wglMakeCurrent(nint dc, nint context);
        [DllImport(Library)] private static extern bool wglDeleteContext(nint context);
        [DllImport(Library)] private static extern nint wglGetProcAddress(string name);
    }
}

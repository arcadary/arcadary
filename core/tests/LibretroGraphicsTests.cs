using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed unsafe class LibretroGraphicsTests
{
    [ThreadStatic] private static int _resets, _destroys;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Reset() => _resets++;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Destroy() => _destroys++;

    [Fact]
    public void UnsupportedContextsLeaveTheCallbacksUntouched()
    {
        var request = new LibretroGraphics.Callback { Type = 6, Reset = &Reset };
        Assert.Null(LibretroGraphics.Create(&request));
        Assert.True(request.Framebuffer == null && request.GetProcAddress == null);
    }

    public static bool HasGraphics => Environment.GetEnvironmentVariable("ARCADARY_TEST_OPENGL") == "1";

    [Fact(Skip = "Set ARCADARY_TEST_OPENGL=1 on a host with desktop GL.", SkipUnless = nameof(HasGraphics))]
    public void ReadsTheCoresFramebufferInDisplayOrderAndRestoresPackState()
    {
        _resets = _destroys = 0;
        var request = new LibretroGraphics.Callback
        {
            Type = 3, Major = 3, Minor = 2, Depth = 1, Stencil = 1, BottomLeft = 1, Reset = &Reset, Destroy = &Destroy,
        };
        using (var graphics = LibretroGraphics.Create(&request))
        {
            Assert.NotNull(graphics);
            graphics.Reset();
            Assert.Equal(1, _resets);
            var lookup = request.GetProcAddress;
            nint Function(string name)
            {
                fixed (byte* text = System.Text.Encoding.ASCII.GetBytes(name + "\0"))
                    return lookup(text);
            }

            var bind = (delegate* unmanaged<uint, uint, void>)Function("glBindFramebuffer");
            var clearColor = (delegate* unmanaged<float, float, float, float, void>)Function("glClearColor");
            var clear = (delegate* unmanaged<uint, void>)Function("glClear");
            var enable = (delegate* unmanaged<uint, void>)Function("glEnable");
            var scissor = (delegate* unmanaged<int, int, int, int, void>)Function("glScissor");
            var store = (delegate* unmanaged<uint, int, void>)Function("glPixelStorei");
            var get = (delegate* unmanaged<uint, int*, void>)Function("glGetIntegerv");
            bind(0x8D40, (uint)request.Framebuffer());
            clearColor(1, 0, 0, 1);
            clear(0x4000);
            enable(0x0C11);
            scissor(0, 0, 1, 1);
            clearColor(0, 0, 1, 1);
            clear(0x4000);
            bind(0x8D40, 0);
            store(0x0D02, 5);
            Assert.Equal(new byte[] { 0, 0, 255, 255, 255, 0, 0, 255 }, graphics.ReadPixels(1, 2).ToArray());
            int length;
            get(0x0D02, &length);
            Assert.Equal(5, length);
        }
        Assert.Equal(1, _destroys);
    }
}

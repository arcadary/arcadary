using System.Runtime.InteropServices;

namespace Arcadary.Core;

internal static unsafe class CartridgeCompression
{
    internal const string Extension = ".zst";
    private const int Level = 9;
    private static readonly nint Library = Load();

    internal static bool IsAvailable => Library != 0;

    // Both target devices normally allocate library files in 4 KiB blocks.
    internal static long BlocksBytes(long length) => (length + 4095) / 4096 * 4096;

    internal static ReadOnlyMemory<byte> Compress(ReadOnlySpan<byte> image, long storedBytes)
    {
        if (!IsAvailable || BlocksBytes(storedBytes) <= 4096)
            return default;

        int capacity = (int)Math.Min(image.Length, BlocksBytes(storedBytes) - 4096);
        byte[] buffer = GC.AllocateUninitializedArray<byte>(capacity);
        var compress = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, nuint>)Export("ZSTD_compress");
        fixed (byte* source = image, destination = buffer)
        {
            nuint size = compress(destination, (nuint)capacity, source, (nuint)image.Length, Level);
            // libzstd returns an error code if the output does not fit.
            return size <= (nuint)capacity ? buffer.AsMemory(0, (int)size) : default;
        }
    }

    internal static byte[] Decompress(ReadOnlySpan<byte> frame, int maxBytes)
    {
        if (!IsAvailable)
            throw new InvalidDataException("This compressed cartridge needs the Zstandard library.");

        var getSize = (delegate* unmanaged[Cdecl]<byte*, nuint, ulong>)Export("ZSTD_getFrameContentSize");
        var getFrameSize = (delegate* unmanaged[Cdecl]<byte*, nuint, nuint>)Export("ZSTD_findFrameCompressedSize");
        var decompress = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint>)Export("ZSTD_decompress");
        fixed (byte* source = frame)
        {
            nuint length = (nuint)frame.Length;
            const ulong contentSizeUnknown = ulong.MaxValue;
            ulong size = getSize(source, length);
            bool sizeKnown = size != contentSizeUnknown;
            if (maxBytes <= 0 || size == 0 || (sizeKnown && size > (ulong)maxBytes) ||
                getFrameSize(source, length) != length)
                throw InvalidFrame();

            // Streaming encoders can omit the content size. The cartridge limit still bounds output.
            byte[] image = GC.AllocateUninitializedArray<byte>(sizeKnown ? (int)size : maxBytes);
            nuint decoded;
            fixed (byte* destination = image)
                decoded = decompress(destination, (nuint)image.Length, source, length);
            if (decoded == 0 || decoded > (nuint)image.Length || (sizeKnown && decoded != (nuint)size))
                throw InvalidFrame();
            if (decoded != (nuint)image.Length)
                Array.Resize(ref image, (int)decoded);
            return image;
        }
    }

    private static InvalidDataException InvalidFrame() => new("The stored Zstandard cartridge is damaged.");

    private static nint Export(string name) => NativeLibrary.GetExport(Library, name);

    private static nint Load()
    {
        string[] names = OperatingSystem.IsMacOS()
            ? ["libzstd.1.dylib", "/opt/homebrew/opt/zstd/lib/libzstd.1.dylib", "/usr/local/opt/zstd/lib/libzstd.1.dylib"]
            : OperatingSystem.IsLinux() ? ["libzstd.so.1"]
            : OperatingSystem.IsWindows() ? ["libzstd.dll"] : [];
        foreach (string name in names)
            if (NativeLibrary.TryLoad(name, out nint library))
                return library;
        return 0;
    }
}

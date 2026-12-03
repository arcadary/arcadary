using Godot;

namespace Arcadary.Client;

internal static class NativeLibraryPath
{
    internal static string Mesen => BesideExecutable("mesen_libretro.so");

    internal static string BesideExecutable(string filename) =>
        Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, filename);
}

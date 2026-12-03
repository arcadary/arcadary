using Arcadary.Core;
using Godot;

namespace Arcadary.Client;

internal static class NativeLibraryPath
{
    internal static string Mesen => BesideExecutable("mesen_libretro.so");

    internal static string ForSystem(GameSystem system) => system == GameSystem.Atari7800
        ? System.Environment.GetEnvironmentVariable("ARCADARY_PROSYSTEM") ??
            BesideExecutable(OS.GetName() == "macOS" ? "prosystem_libretro.dylib" : "prosystem_libretro.so")
        : Mesen;

    internal static string BesideExecutable(string filename) =>
        Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, filename);
}

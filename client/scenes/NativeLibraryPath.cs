using Arcadary.Core;
using Godot;

namespace Arcadary.Client;

internal static class NativeLibraryPath
{
    internal static string Mesen => BesideExecutable("mesen_libretro" + LibraryExtension);

    internal static string ForSystem(GameSystem system) => system switch
    {
        GameSystem.Atari7800 => CoreLibrary("ARCADARY_PROSYSTEM", "prosystem_libretro"),
        GameSystem.Atari2600 => CoreLibrary("ARCADARY_TIA", "tia_libretro"),
        GameSystem.Snes => CoreLibrary("ARCADARY_BSNES", "bsnes_libretro"),
        GameSystem.N64 => CoreLibrary("ARCADARY_MUPEN64PLUS", "mupen64plus_next_libretro"),
        GameSystem.Dreamcast => CoreLibrary("ARCADARY_FLYCAST", "flycast_libretro"),
        GameSystem.PlayStation => CoreLibrary("ARCADARY_SWANSTATION", "swanstation_libretro"),
        GameSystem.GameBoy or GameSystem.GameBoyColor => CoreLibrary("ARCADARY_SAMEBOY", "sameboy_libretro"),
        GameSystem.Amiga => CoreLibrary("ARCADARY_PUAE", "puae_libretro"),
        GameSystem.MegaDrive => CoreLibrary("ARCADARY_BLASTEM", "blastem_libretro"),
        GameSystem.Arcade => CoreLibrary("ARCADARY_MAME", "arcade_libretro"),
        GameSystem.C64 => CoreLibrary("ARCADARY_VICE", "vice_x64sc_libretro"),
        _ => Mesen,
    };

    private static string CoreLibrary(string variable, string name) =>
        System.Environment.GetEnvironmentVariable(variable) ??
        BesideExecutable(name + LibraryExtension);

    private static string LibraryExtension => OS.GetName() switch
    {
        "macOS" => ".dylib",
        "Windows" => ".dll",
        _ => ".so",
    };

    internal static string BesideExecutable(string filename) =>
        Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, filename);
}

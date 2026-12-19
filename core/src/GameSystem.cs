namespace Arcadary.Core;

public enum GameSystem
{
    Nes,
    Atari7800,
    Atari2600,
    Snes,
    N64,
    PlayStation,
    GameBoy,
    C64,
    GameBoyColor,
    Amiga,
    Arcade,
    MegaDrive,
    Dreamcast,
}

public static class GameSystems
{
    public static string Key(this GameSystem system) => system switch
    {
        GameSystem.Atari7800 => "atari7800",
        GameSystem.Atari2600 => "atari2600",
        GameSystem.Snes => "snes",
        GameSystem.N64 => "n64",
        GameSystem.PlayStation => "ps1",
        GameSystem.GameBoy => "gb",
        GameSystem.GameBoyColor => "gbc",
        GameSystem.C64 => "c64",
        GameSystem.Amiga => "amiga",
        GameSystem.Arcade => "arcade",
        GameSystem.MegaDrive => "megadrive",
        GameSystem.Dreamcast => "dreamcast",
        _ => "nes",
    };

    public static string Label(this GameSystem system) => system switch
    {
        GameSystem.Atari7800 => "Atari 7800",
        GameSystem.Atari2600 => "Atari 2600",
        GameSystem.Snes => "SNES",
        GameSystem.N64 => "Nintendo 64",
        GameSystem.PlayStation => "PlayStation",
        GameSystem.GameBoy => "Game Boy",
        GameSystem.GameBoyColor => "Game Boy Color",
        GameSystem.C64 => "Commodore 64",
        GameSystem.Amiga => "Amiga",
        GameSystem.Arcade => "Arcade",
        GameSystem.MegaDrive => "Sega Mega Drive",
        GameSystem.Dreamcast => "Dreamcast",
        _ => "NES",
    };

    internal static string LabelForKey(string? key) => key switch
    {
        "atari7800" => GameSystem.Atari7800.Label(),
        "atari2600" => GameSystem.Atari2600.Label(),
        "n64" => GameSystem.N64.Label(),
        "ps1" => GameSystem.PlayStation.Label(),
        "gb" => GameSystem.GameBoy.Label(),
        "gbc" => GameSystem.GameBoyColor.Label(),
        "c64" => GameSystem.C64.Label(),
        "amiga" => GameSystem.Amiga.Label(),
        "arcade" => GameSystem.Arcade.Label(),
        "megadrive" => GameSystem.MegaDrive.Label(),
        "dreamcast" => GameSystem.Dreamcast.Label(),
        { Length: > 0 } => key.ToUpperInvariant(),
        _ => GameSystem.Nes.Label(),
    };

    // Tia starts at 60 Hz even on PAL, until it has seen enough scanlines to detect the
    // region. A Tia recording uses the fixed 50 or 60 Hz clock of its captured video.
    public static bool CanReplayAtVideoRate(this GameSystem system, double? framesPerSecond) => system switch
    {
        GameSystem.Atari2600 => framesPerSecond is >= 49.5 and < 50.5 or >= 59.5 and < 60.5,
        GameSystem.Amiga => framesPerSecond is > 49.99 and < 50.01,
        GameSystem.Dreamcast => false,
        _ => true,
    };

    internal static string CoreName(this GameSystem system) => system switch
    {
        GameSystem.Atari7800 => "ProSystem",
        GameSystem.Atari2600 => "Tia",
        GameSystem.Snes => "bsnes",
        GameSystem.N64 => "Mupen64Plus-Next",
        GameSystem.PlayStation => "SwanStation",
        GameSystem.GameBoy or GameSystem.GameBoyColor => "SameBoy",
        GameSystem.C64 => "VICE x64sc",
        GameSystem.Amiga => "PUAE",
        GameSystem.Arcade => "MAME",
        GameSystem.MegaDrive => "BlastEm",
        GameSystem.Dreamcast => "Flycast",
        _ => "Mesen",
    };

    public static GameSystem LibraryGroup(this GameSystem system) =>
        system == GameSystem.GameBoyColor ? GameSystem.GameBoy : system;

    public static string LibraryGroupKey(string system) => system == "gbc" ? "gb" : system;

    internal const string CartridgeArchiveExtension = ".zip";
    internal const string DreamcastDiscExtension = ".dreamcast.chd";
    internal const string ArcadeZipExtension = ".arcade.zip";
    internal static readonly string[] CartridgeFileExtensions =
        [".nes", ".a78", ".bin", ".a26", ".sfc", ".smc", ".z64", ".v64", ".n64", ".gb", ".gbc", ".crt", ".d64", ".t64", ".tap", ".g64", ".nib", ".adf", ".md", ".gen", ".smd"];
    internal static readonly string[] GameFileExtensions = [..CartridgeFileExtensions, ".chd", CartridgeArchiveExtension];
    // Keep an existing source authoritative until a verified replacement has removed it.
    internal static readonly string[] LibraryFileExtensions =
        [..CartridgeFileExtensions, ".chd", DreamcastDiscExtension, ArcadeZipExtension, ..CartridgeFileExtensions.Select(extension => extension + CartridgeArchiveExtension),
            ..CartridgeFileExtensions.Select(extension => extension + CartridgeCompression.Extension)];

    internal static bool IsCartridgeWrapper(string extension) =>
        extension is CartridgeArchiveExtension or CartridgeCompression.Extension;

    internal static string WithoutArchiveExtension(string path)
    {
        string suffix = Path.GetExtension(path);
        return IsCartridgeWrapper(suffix) ? path[..^suffix.Length] : path;
    }

    internal static GameSystem ForExtension(string extension) => WithoutArchiveExtension(extension) switch
    {
        ".a78" or ".bin" => GameSystem.Atari7800,
        ".a26" => GameSystem.Atari2600,
        ".sfc" or ".smc" => GameSystem.Snes,
        ".z64" or ".v64" or ".n64" => GameSystem.N64,
        ".chd" => GameSystem.PlayStation,
        DreamcastDiscExtension => GameSystem.Dreamcast,
        ".gb" => GameSystem.GameBoy,
        ".gbc" => GameSystem.GameBoyColor,
        ".crt" or ".d64" or ".t64" or ".tap" or ".g64" or ".nib" => GameSystem.C64,
        ".adf" => GameSystem.Amiga,
        ".md" or ".gen" or ".smd" => GameSystem.MegaDrive,
        ".arcade" => GameSystem.Arcade,
        _ => GameSystem.Nes,
    };

    internal static bool IsSupported(string? key) => key is "nes" or "atari7800" or "atari2600" or "snes" or "n64" or "ps1" or "gb" or "gbc" or "c64" or "amiga" or "arcade" or "megadrive" or "dreamcast";
}

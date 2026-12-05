namespace Arcadary.Core;

public enum GameSystem
{
    Nes,
    Atari7800,
    Atari2600,
    Snes,
}

public static class GameSystems
{
    public static string Key(this GameSystem system) => system switch
    {
        GameSystem.Atari7800 => "atari7800",
        GameSystem.Atari2600 => "atari2600",
        GameSystem.Snes => "snes",
        _ => "nes",
    };

    public static string Label(this GameSystem system) => system switch
    {
        GameSystem.Atari7800 => "Atari 7800",
        GameSystem.Atari2600 => "Atari 2600",
        GameSystem.Snes => "SNES",
        _ => "NES",
    };

    internal static string LabelForKey(string? key) => key switch
    {
        "atari7800" => GameSystem.Atari7800.Label(),
        "atari2600" => GameSystem.Atari2600.Label(),
        { Length: > 0 } => key.ToUpperInvariant(),
        _ => GameSystem.Nes.Label(),
    };

    // Tia starts at 60 Hz even on PAL, until it has seen enough scanlines to detect the
    // region. A Tia recording uses the fixed 50 or 60 Hz clock of its captured video.
    public static bool CanReplayAtVideoRate(this GameSystem system, double? framesPerSecond) =>
        system != GameSystem.Atari2600 || framesPerSecond is >= 49.5 and < 50.5 or >= 59.5 and < 60.5;

    internal static string CoreName(this GameSystem system) => system switch
    {
        GameSystem.Atari7800 => "ProSystem",
        GameSystem.Atari2600 => "Tia",
        GameSystem.Snes => "bsnes",
        _ => "Mesen",
    };

    internal static readonly string[] CartridgeExtensions = [".nes", ".a78", ".bin", ".a26", ".sfc", ".smc"];

    internal static GameSystem ForExtension(string extension) => extension switch
    {
        ".a78" or ".bin" => GameSystem.Atari7800,
        ".a26" => GameSystem.Atari2600,
        ".sfc" or ".smc" => GameSystem.Snes,
        _ => GameSystem.Nes,
    };

    internal static bool IsSupported(string? key) => key is "nes" or "atari7800" or "atari2600" or "snes";
}

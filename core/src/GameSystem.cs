namespace Arcadary.Core;

public enum GameSystem
{
    Nes,
    Atari7800,
    Atari2600,
}

public static class GameSystems
{
    public static string Key(this GameSystem system) => system switch
    {
        GameSystem.Atari7800 => "atari7800",
        GameSystem.Atari2600 => "atari2600",
        _ => "nes",
    };

    public static string Label(this GameSystem system) => system switch
    {
        GameSystem.Atari7800 => "Atari 7800",
        GameSystem.Atari2600 => "Atari 2600",
        _ => "NES",
    };

    internal static string LabelForKey(string? key) => key switch
    {
        "atari7800" => GameSystem.Atari7800.Label(),
        "atari2600" => GameSystem.Atari2600.Label(),
        { Length: > 0 } => key.ToUpperInvariant(),
        _ => GameSystem.Nes.Label(),
    };

    internal static string CoreName(this GameSystem system) => system switch
    {
        GameSystem.Atari7800 => "ProSystem",
        GameSystem.Atari2600 => "Tia",
        _ => "Mesen",
    };

    internal static readonly string[] CartridgeExtensions = [".nes", ".a78", ".bin", ".a26"];

    internal static GameSystem ForExtension(string extension) => extension switch
    {
        ".a78" or ".bin" => GameSystem.Atari7800,
        ".a26" => GameSystem.Atari2600,
        _ => GameSystem.Nes,
    };

    internal static bool IsSupported(string? key) => key is "nes" or "atari7800" or "atari2600";
}

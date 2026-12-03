namespace Arcadary.Core;

public enum GameSystem
{
    Nes,
    Atari7800,
}

public static class GameSystems
{
    public static string Key(this GameSystem system) => system == GameSystem.Atari7800 ? "atari7800" : "nes";

    public static string Label(this GameSystem system) => system == GameSystem.Atari7800 ? "Atari 7800" : "NES";

    internal static string CoreName(this GameSystem system) => system == GameSystem.Atari7800 ? "ProSystem" : "Mesen";

    internal static readonly string[] CartridgeExtensions = [".nes", ".a78", ".bin"];

    internal static GameSystem ForExtension(string extension) => extension == ".nes" ? GameSystem.Nes : GameSystem.Atari7800;

    internal static bool IsSupported(string? key) => key is "nes" or "atari7800";
}

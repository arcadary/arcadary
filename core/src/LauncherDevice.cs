namespace Arcadary.Core;

public enum LauncherDevice { Other, SteamMachine, SteamDeck }

public static class LauncherDevices
{
    /// <summary>The device running this process. Anything not recognised as a Steam device is another computer.</summary>
    public static LauncherDevice Detect() =>
        Detect(Environment.GetEnvironmentVariable("SteamDeck"), "/sys/class/dmi/id");

    // SteamOS also runs on ordinary PCs and reports the Deck variant on a Steam Machine, so only the hardware tells them apart.
    internal static LauncherDevice Detect(string? steamDeck, string dmi) =>
        ReadDmi(dmi, "sys_vendor") == "Valve" && ReadDmi(dmi, "product_name") == "Fremont" ? LauncherDevice.SteamMachine
        : steamDeck == "1" ? LauncherDevice.SteamDeck
        : LauncherDevice.Other;

    public static string Name(this LauncherDevice device) => device switch
    {
        LauncherDevice.SteamMachine => "Steam Machine",
        LauncherDevice.SteamDeck => "Steam Deck",
        _ => "computer",
    };

    /// <summary>The catalog records results for Steam devices only.</summary>
    public static bool ShowsVerification(this LauncherDevice device) => device != LauncherDevice.Other;

    internal static NesCatalogVerificationResult? ResultFor(this NesCatalogVerification? verification, LauncherDevice device) =>
        device switch
        {
            LauncherDevice.SteamMachine => verification?.SteamMachine,
            LauncherDevice.SteamDeck => verification?.SteamDeck,
            _ => null,
        };

    private static string? ReadDmi(string directory, string name)
    {
        try { return File.ReadAllText(Path.Combine(directory, name)).Trim(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}

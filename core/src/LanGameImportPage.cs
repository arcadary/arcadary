namespace Arcadary.Core;

internal static class LanGameImportPage
{
    private static readonly string Html = Read("index.html")
        .Replace("/* INLINE_STYLES */", Read("library.css"), StringComparison.Ordinal)
        .Replace("/* INLINE_SCRIPT */", Read("library.js"), StringComparison.Ordinal);

    internal static string ForDevice(LauncherDevice device) => Html
        .Replace("DEVICE_NAME", device.Name(), StringComparison.Ordinal)
        .Replace("DEVICE_VERIFIES", device.ShowsVerification() ? "true" : "false", StringComparison.Ordinal);

    private static string Read(string name)
    {
        using var stream = typeof(LanGameImportPage).Assembly.GetManifestResourceStream("LanPage." + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

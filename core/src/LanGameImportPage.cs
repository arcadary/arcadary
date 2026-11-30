namespace Arcadary.Core;

internal static class LanGameImportPage
{
    private static readonly string Html = Read("index.html")
        .Replace("/* INLINE_STYLES */", Read("library.css"), StringComparison.Ordinal)
        .Replace("/* INLINE_SCRIPT */", Read("library.js"), StringComparison.Ordinal);

    internal static string ForDevice(string name) => Html.Replace("DEVICE_NAME", name, StringComparison.Ordinal);

    private static string Read(string name)
    {
        using var stream = typeof(LanGameImportPage).Assembly.GetManifestResourceStream("LanPage." + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

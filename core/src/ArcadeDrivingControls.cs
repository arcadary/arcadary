namespace Arcadary.Core;

internal static class ArcadeDrivingControls
{
    private static readonly Lazy<HashSet<string>> Drivers = new(() =>
    {
        using var resource = typeof(ArcadeDrivingControls).Assembly.GetManifestResourceStream("Arcadary.ArcadeDriving.txt")!;
        using var reader = new StreamReader(resource);
        return new(reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
    });

    internal static bool Supports(string? shortname) => shortname is not null && Drivers.Value.Contains(shortname);

    // MAME also binds cabinet buttons 1 and 2 to full pedal presses. Keep gears independent of the triggers.
    internal static void Configure(string scratch)
    {
        string directory = Directory.CreateDirectory(Path.Combine(scratch, "mame", "cfg")).FullName;
        File.WriteAllText(Path.Combine(directory, "default.cfg"), """
            <mameconfig version="10">
                <system name="default">
                    <input>
                        <port type="P1_PEDAL"><newseq type="increment">NONE</newseq></port>
                        <port type="P1_PEDAL2"><newseq type="increment">NONE</newseq></port>
                        <port type="P2_PEDAL"><newseq type="increment">NONE</newseq></port>
                        <port type="P2_PEDAL2"><newseq type="increment">NONE</newseq></port>
                    </input>
                </system>
            </mameconfig>
            """);
    }
}

using System.IO.Compression;

namespace Arcadary.Core;

public sealed class ArcadePartsException : EmulatorLoadException
{
    internal ArcadePartsException(string message) : base(message) { }
}

/// <summary>
/// Chips that several arcade games share, such as the Neo Geo BIOS or Galaga's Namco 51xx. MAME keeps them in ZIPs of
/// their own, so a game's ZIP alone does not start.
/// </summary>
internal static class ArcadeParts
{
    internal readonly record struct Chip(string Zip, string Name, long Size, string Sha1);

    /// <summary>The shared chips each driver needs. A driver that is not listed needs none.</summary>
    internal static readonly Lazy<Dictionary<string, Chip[]>> Needs = new(Load);

    private static readonly Lazy<ILookup<string, Chip>> Known = new(() =>
        Needs.Value.Values.Distinct().SelectMany(chips => chips).Distinct().ToLookup(chip => chip.Sha1, StringComparer.Ordinal));
    private static readonly Lazy<HashSet<long>> Sizes = new(() => [.. Known.Value.SelectMany(chips => chips).Select(chip => chip.Size)]);

    private static Dictionary<string, Chip[]> Load()
    {
        using var resource = typeof(ArcadeParts).Assembly.GetManifestResourceStream("Arcadary.ArcadeParts.gz")!;
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var needs = new Dictionary<string, Chip[]>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            string[] columns = line.Split('\t');
            Chip[] chips = [.. columns[0].Split('|').Select(Parse)];
            foreach (string driver in columns[1].Split(' '))
                needs.Add(driver, chips);
        }
        return needs;
    }

    private static Chip Parse(string text)
    {
        string[] fields = text.Split(':');
        int slash = fields[0].IndexOf('/');
        return new(fields[0][..slash], fields[0][(slash + 1)..], long.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture), fields[2]);
    }

    /// <summary>The shared chips in a ZIP, by SHA-1, and how many of its other files are not shared chips.</summary>
    internal static (Dictionary<string, byte[]> Chips, int Others) Read(Stream content)
    {
        var chips = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        int others = 0;
        content.Position = 0;
        using var archive = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > NesCore.MaxArcadeEntries)
            return (chips, archive.Entries.Count);
        foreach (var entry in archive.Entries.Where(entry => !NesCore.IgnoreEntry(entry)))
        {
            // A chip is known by its size first, so a large game is not read twice.
            if (Sizes.Value.Contains(entry.Length) && ReadEntry(entry) is { } bytes && GameChecksum.Sha1(bytes) is var sha1 && Known.Value.Contains(sha1))
                chips.TryAdd(sha1, bytes);
            else
                others++;
        }
        return (chips, others);
    }

    private static byte[]? ReadEntry(ZipArchiveEntry entry)
    {
        byte[] bytes = new byte[entry.Length];
        using var input = entry.Open();
        return input.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) == bytes.Length && input.ReadByte() == -1 ? bytes : null;
    }

    internal static IReadOnlyList<string> ZipsOf(IEnumerable<string> sha1s) =>
        [.. sha1s.SelectMany(sha1 => Known.Value[sha1]).Select(chip => chip.Zip + ".zip").Distinct().Order(StringComparer.Ordinal)];

    internal static string Missing(IReadOnlyList<string> zips) =>
        $"This game also needs {(zips.Count == 1 ? zips[0] : string.Join(", ", zips.SkipLast(1)) + " and " + zips[^1])}. Add {(zips.Count == 1 ? "it" : "them")} in Add games.";
}

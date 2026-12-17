using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Arcadary.Core;

internal static class ArcadeChipIndex
{
    internal static readonly Lazy<Dictionary<string, string?>> Sets = new(Load);

    private static Dictionary<string, string?> Load()
    {
        using var resource = typeof(ArcadeChipIndex).Assembly.GetManifestResourceStream("Arcadary.ArcadeChips.gz")!;
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var sets = new Dictionary<string, string?>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            string key = line[..64];
            if (!sets.TryAdd(key, line[65..]))
                sets[key] = null; // Identical ROMs alone cannot distinguish these drivers.
        }
        return sets;
    }

    /// <summary>Whether MAME knows a set with exactly these chips. The driver is null when several share them.</summary>
    internal static bool TryMatch(IEnumerable<string> chips, out string? driver) => Sets.Value.TryGetValue(Signature(chips), out driver);

    internal static string Signature(IEnumerable<string> chips)
    {
        string chipList = string.Concat(chips.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(chipList)));
    }
}

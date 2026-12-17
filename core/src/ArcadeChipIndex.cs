using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Arcadary.Core;

internal static class ArcadeChipIndex
{
    private static readonly Lazy<Dictionary<string, string?>> Sets = new(Load);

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

    internal static string? Match(IEnumerable<string> chips)
    {
        string signature = string.Concat(chips.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        return Sets.Value.GetValueOrDefault(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(signature))));
    }
}

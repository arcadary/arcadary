using System.Collections.Frozen;
using System.Text.Json;

namespace Arcadary.Core;

public sealed record AllTimeRank(int Rank, IReadOnlyList<string> Systems);

public static class AllTimeRanking
{
    internal static FrozenDictionary<string, AllTimeRank> Bundled { get; } = LoadBundled();

    public static IEnumerable<KeyValuePair<string, AllTimeRank>> Entries => Bundled;

    public static AllTimeRank? Find(string? catalogGameId) =>
        catalogGameId is not null ? Bundled.GetValueOrDefault(catalogGameId) : null;

    private static FrozenDictionary<string, AllTimeRank> LoadBundled()
    {
        using var json = typeof(AllTimeRanking).Assembly.GetManifestResourceStream("Arcadary.AllTimeRank.json")
            ?? throw new InvalidDataException("The bundled all-time ranking is missing.");
        return Load(json);
    }

    internal static FrozenDictionary<string, AllTimeRank> Load(Stream json)
    {
        using var data = JsonDocument.Parse(json);
        var root = data.RootElement;
        if (root.GetProperty("version").GetInt32() != 1)
            throw new InvalidDataException("Unsupported all-time ranking version.");

        var rows = root.GetProperty("entries");
        var entries = new Dictionary<string, AllTimeRank>(StringComparer.Ordinal);
        var ranks = new HashSet<int>();
        foreach (var row in rows.EnumerateArray())
        {
            int rank = row.GetProperty("rank").GetInt32();
            if (rank < 1 || !ranks.Add(rank))
                throw new InvalidDataException("All-time ranks must be unique positive numbers.");

            string? game = row.GetProperty("game").GetString();
            var systems = row.GetProperty("systems").Deserialize<string[]>() ?? [];
            if (string.IsNullOrWhiteSpace(game) || systems.Length == 0 || systems.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("An all-time rank needs a catalog game ID and at least one system.");
            if (!entries.TryAdd(game, new AllTimeRank(rank, Array.AsReadOnly(systems))))
                throw new InvalidDataException($"Multiple all-time ranks for game '{game}'.");
        }

        return entries.ToFrozenDictionary(StringComparer.Ordinal);
    }
}

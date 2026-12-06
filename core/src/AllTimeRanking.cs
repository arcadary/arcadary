using System.Collections.Frozen;
using System.Text.Json;

namespace Arcadary.Core;

public sealed record AllTimeRank(int Rank, IReadOnlyList<string> Systems);
public sealed record RankedGame(string Game, string Title, int Rank, IReadOnlyList<string> Systems);

public static class AllTimeRanking
{
    public static IReadOnlyList<RankedGame> Entries { get; } = LoadBundled();

    private static readonly FrozenDictionary<string, AllTimeRank> ByGame = Entries
        .GroupBy(entry => entry.Game, StringComparer.Ordinal)
        .ToFrozenDictionary(group => group.Key, group => new AllTimeRank(group.First().Rank,
            Array.AsReadOnly(group.SelectMany(entry => entry.Systems).Distinct().ToArray())), StringComparer.Ordinal);

    public static AllTimeRank? Find(string? catalogGameId) =>
        catalogGameId is not null ? ByGame.GetValueOrDefault(catalogGameId) : null;

    private static IReadOnlyList<RankedGame> LoadBundled()
    {
        using var json = typeof(AllTimeRanking).Assembly.GetManifestResourceStream("Arcadary.AllTimeRank.json")
            ?? throw new InvalidDataException("The bundled all-time ranking is missing.");
        return Load(json);
    }

    internal static IReadOnlyList<RankedGame> Load(Stream json)
    {
        using var data = JsonDocument.Parse(json);
        var root = data.RootElement;
        if (root.GetProperty("version").GetInt32() != 1)
            throw new InvalidDataException("Unsupported all-time ranking version.");

        var entries = new List<RankedGame>();
        var ranks = new HashSet<int>();
        foreach (var row in root.GetProperty("entries").EnumerateArray())
        {
            int rank = row.GetProperty("rank").GetInt32();
            if (rank < 1 || !ranks.Add(rank))
                throw new InvalidDataException("All-time ranks must be unique positive numbers.");

            string? game = row.GetProperty("game").GetString();
            var systems = row.GetProperty("systems").Deserialize<string[]>() ?? [];
            if (string.IsNullOrWhiteSpace(game) || systems.Length == 0 || systems.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("An all-time rank needs a catalog game ID and at least one system.");
            var title = row.TryGetProperty("title", out var value) ? value.GetString() : null;
            entries.Add(new(game, title ?? game, rank, Array.AsReadOnly(systems)));
        }
        return Array.AsReadOnly(entries.OrderBy(entry => entry.Rank).ToArray());
    }
}

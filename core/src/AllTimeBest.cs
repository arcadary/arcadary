namespace Arcadary.Core;

/// <summary>How a ranked game shows on one system of the All-time best list.</summary>
public enum BestChip { None, Released, Owned }

public sealed record BestListRow(RankedGame Entry, bool Owned, IReadOnlyList<BestChip> Chips);

public sealed record BestListView(IReadOnlyList<BestListRow> Rows, int Owned, int Total, string Counter);

/// <summary>The rules of the All-time best tab: system chips, the system filter and the counter.</summary>
public static class AllTimeBest
{
    /// <summary>The filter order and the fixed chip slots, from the left. A new launcher system adds an entry.</summary>
    public static IReadOnlyList<GameSystem> Systems => Slots;

    private static readonly GameSystem[] Slots = [GameSystem.Nes, GameSystem.Snes, GameSystem.Atari2600, GameSystem.Atari7800];

    public static string ChipLabel(GameSystem system) => system switch
    {
        GameSystem.Atari2600 => "2600",
        GameSystem.Atari7800 => "7800",
        _ => system.Label(),
    };

    /// <summary>The systems each catalog game is in the library on.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<GameSystem>> OwnedSystems(IEnumerable<NesGameDetails> library) =>
        library.Where(game => game.GameId is not null).GroupBy(game => game.GameId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (IReadOnlySet<GameSystem>)group
                .SelectMany(NesCore.OwnedFiles).Select(file => file.System).ToHashSet(), StringComparer.Ordinal);

    /// <summary>
    /// A game's chips cover every system it came out on: the shipped systems of all its ranks plus any system
    /// it is in the library on. A system filter keeps the ranks of games that came out on that system.
    /// </summary>
    public static BestListView Build(IReadOnlyList<RankedGame> entries,
        IReadOnlyDictionary<string, IReadOnlySet<GameSystem>> owned, GameSystem? system, bool ownedOnly)
    {
        var released = entries.GroupBy(entry => entry.Game, StringComparer.Ordinal).ToDictionary(group => group.Key,
            group => group.SelectMany(entry => entry.Systems).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        int slot = system is { } chosen ? Array.IndexOf(Slots, chosen) : -1;
        var rows = new List<BestListRow>();
        int total = 0, ownedCount = 0;
        foreach (var entry in entries)
        {
            var ownedOn = owned.GetValueOrDefault(entry.Game);
            var chips = Slots.Select(candidate => ownedOn?.Contains(candidate) == true ? BestChip.Owned
                : released[entry.Game].Contains(candidate.Key()) ? BestChip.Released : BestChip.None).ToArray();
            if (slot >= 0 && chips[slot] == BestChip.None)
                continue;
            bool counts = slot >= 0 ? chips[slot] == BestChip.Owned : ownedOn is not null;
            total++;
            if (counts)
                ownedCount++;
            if (!ownedOnly || counts)
                rows.Add(new(entry, ownedOn is not null, Array.AsReadOnly(chips)));
        }
        string label = system is { } name ? $"{name.Label()} " : string.Empty;
        return new(rows, ownedCount, total, $"You have {ownedCount} of {total} {label}games");
    }
}

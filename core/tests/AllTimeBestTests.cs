using System.Collections.Generic;
using System.Linq;
using Xunit;
using static Arcadary.Core.BestChip;

namespace Arcadary.Core.Tests;

public sealed class AllTimeBestTests
{
    private static readonly RankedGame[] Ranking =
    [
        new("everywhere", "Everywhere", 1, ["arcade", "nes", "atari2600", "atari7800"]),
        new("snes-only", "SNES Only", 2, ["snes"]),
        new("nes-game", "NES Game", 3, ["nes"]),
        new("port", "Port", 4, ["nes"]),
        new("atari-pair", "Atari Pair", 5, ["atari7800", "atari2600"]),
        new("port", "Port Again", 9, ["atari7800"]),
    ];

    private static readonly Dictionary<string, IReadOnlySet<GameSystem>> Library = new()
    {
        ["everywhere"] = new HashSet<GameSystem> { GameSystem.Nes, GameSystem.Atari7800 },
        ["nes-game"] = new HashSet<GameSystem> { GameSystem.Nes, GameSystem.Atari2600 },
        ["port"] = new HashSet<GameSystem> { GameSystem.Atari7800 },
    };

    [Fact]
    public void ChipsKeepFixedSlotsAndFillTheSystemsInTheLibrary()
    {
        Assert.Equal(new[] { "NES", "2600", "7800" }, AllTimeBest.Systems.Select(AllTimeBest.ChipLabel));
        var rows = AllTimeBest.Build(Ranking, Library, null, ownedOnly: false).Rows.ToDictionary(row => row.Entry.Rank);

        Assert.Equal(new[] { 1, 2, 3, 4, 5, 9 }, rows.Keys);
        Assert.Equal(new[] { Owned, Released, Owned }, rows[1].Chips);
        // A ranked game outside the launcher's systems keeps its row with empty slots.
        Assert.Equal(new[] { None, None, None }, rows[2].Chips);
        Assert.False(rows[2].Owned);
        // A system the game is in the library on counts as one it came out on.
        Assert.Equal(new[] { Owned, Owned, None }, rows[3].Chips);
        // Every rank of one game shows all the systems it came out on.
        Assert.Equal(new[] { Released, None, Owned }, rows[4].Chips);
        Assert.Equal(rows[4].Chips, rows[9].Chips);
        Assert.Equal(new[] { None, Released, Released }, rows[5].Chips);
        Assert.False(rows[5].Owned);
    }

    [Fact]
    public void ASystemFilterKeepsGlobalRanksAndTheCounterFollowsIt()
    {
        var all = AllTimeBest.Build(Ranking, Library, null, ownedOnly: false);
        Assert.Equal("You have 4 of 6 games", all.Counter);
        Assert.Equal((4, 6), (all.Owned, all.Total));

        var atari7800 = AllTimeBest.Build(Ranking, Library, GameSystem.Atari7800, ownedOnly: false);
        Assert.Equal(new[] { 1, 4, 5, 9 }, atari7800.Rows.Select(row => row.Entry.Rank));
        Assert.Equal("You have 3 of 4 Atari 7800 games", atari7800.Counter);

        var nes = AllTimeBest.Build(Ranking, Library, GameSystem.Nes, ownedOnly: false);
        Assert.Equal(new[] { 1, 3, 4, 9 }, nes.Rows.Select(row => row.Entry.Rank));
        Assert.Equal("You have 2 of 4 NES games", nes.Counter);
        // Owned on another system, the game still reads as in the library.
        Assert.True(nes.Rows.Single(row => row.Entry.Rank == 4).Owned);
    }

    [Fact]
    public void InLibraryOnlyCombinesWithTheSystemFilter()
    {
        Assert.Equal(new[] { 1, 3, 4, 9 },
            AllTimeBest.Build(Ranking, Library, null, ownedOnly: true).Rows.Select(row => row.Entry.Rank));

        var nes = AllTimeBest.Build(Ranking, Library, GameSystem.Nes, ownedOnly: true);
        Assert.Equal(new[] { 1, 3 }, nes.Rows.Select(row => row.Entry.Rank));
        Assert.Equal("You have 2 of 4 NES games", nes.Counter);

        Assert.Equal(new[] { 3 }, AllTimeBest.Build(Ranking, Library, GameSystem.Atari2600, ownedOnly: true).Rows
            .Select(row => row.Entry.Rank));
    }

    [Fact]
    public void OwnedSystemsCollectEveryCopyOfAGame()
    {
        static NesReleaseDetails Copy(string sha1, string extension) =>
            new(null, new NesLibraryGame(sha1, "Copy") { Extension = extension }, true, null, null);
        var nes = Copy("a", ".nes");
        var library = new[]
        {
            new NesGameDetails(null, "two-systems", [nes, Copy("b", ".a78")], nes, NesCatalogState.Found),
            new NesGameDetails(null, null, [Copy("c", ".a26")], Copy("c", ".a26"), NesCatalogState.NotFound),
        };

        var owned = AllTimeBest.OwnedSystems(library);
        Assert.Equal(new[] { "two-systems" }, owned.Keys);
        Assert.Equal(new[] { GameSystem.Nes, GameSystem.Atari7800 }, owned["two-systems"].Order());
    }

    [Fact]
    public void TheBundledRankingFiltersBySystem()
    {
        var none = new Dictionary<string, IReadOnlySet<GameSystem>>();
        Assert.Equal("You have 0 of 1000 games", AllTimeBest.Build(AllTimeRanking.Entries, none, null, false).Counter);

        var atari2600 = AllTimeBest.Build(AllTimeRanking.Entries, none, GameSystem.Atari2600, false);
        var last = atari2600.Rows[^1];
        Assert.Equal((1000, "E.T. the Extra-Terrestrial"), (last.Entry.Rank, last.Entry.Title));
        Assert.Equal(new[] { None, Released, None }, last.Chips);
        Assert.DoesNotContain(AllTimeBest.Build(AllTimeRanking.Entries, none, GameSystem.Nes, false).Rows,
            row => row.Entry.Rank == 1000);
    }
}

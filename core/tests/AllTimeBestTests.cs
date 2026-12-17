using System.Collections.Generic;
using System.Linq;
using Xunit;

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
        new("arcade-only", "Arcade Only", 10, ["arcade"]),
    ];

    private static readonly Dictionary<string, IReadOnlySet<string>> Library = new()
    {
        ["everywhere"] = new HashSet<string> { "nes", "atari7800" },
        ["nes-game"] = new HashSet<string> { "nes", "atari2600" },
        ["port"] = new HashSet<string> { "atari7800" },
        ["snes-only"] = new HashSet<string> { "snes" },
    };

    [Fact]
    public void ChipsShowOnlyApplicableSystemsInDisplayOrderWithLocalOwnership()
    {
        var rows = AllTimeBest.Build(Ranking, Library, null, false).Rows.ToDictionary(row => row.Entry.Rank);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 9, 10 }, rows.Keys);
        Assert.Equal(new BestSystemChip[] { new("arcade", false), new("atari2600", false),
            new("atari7800", true), new("nes", true) }, rows[1].Chips);
        Assert.Equal(new BestSystemChip("arcade", false), Assert.Single(rows[10].Chips));
        Assert.False(rows[10].Owned);
        Assert.Equal(new BestSystemChip[] { new("atari2600", true), new("nes", true) }, rows[3].Chips);
        Assert.Equal(new BestSystemChip[] { new("atari7800", true), new("nes", false) }, rows[4].Chips);
        Assert.Equal(rows[4].Chips, rows[9].Chips);
    }

    [Fact]
    public void CompactChipsPreferLocalCopiesThenTheFilterAndTheRecommendedSystem()
    {
        RankedGame game = new("mixed", "Mixed", 42, ["gb", "amiga", "nes", "c64", "ps1", "arcade"]);
        var owned = new Dictionary<string, IReadOnlySet<string>> { ["mixed"] = new HashSet<string> { "nes" } };
        var row = Assert.Single(AllTimeBest.Build([game], owned, "c64", false).Rows);
        Assert.Equal(new[] { "nes", "c64", "gb", "amiga", "ps1", "arcade" },
            row.PreferredChips("c64").Select(chip => chip.System));
        Assert.Equal(new[] { "nes", "c64", "gb", "arcade", "amiga", "ps1" },
            row.PreferredChips("c64", arcadeAvailable: true).Select(chip => chip.System));
    }

    [Fact]
    public void ASystemFilterKeepsGlobalRanksAndTheCounterFollowsIt()
    {
        var all = AllTimeBest.Build(Ranking, Library, null, ownedOnly: false);
        Assert.Equal("5 of 7 in library", all.Counter);
        Assert.Equal((5, 7), (all.Owned, all.Total));

        var atari7800 = AllTimeBest.Build(Ranking, Library, "atari7800", ownedOnly: false);
        Assert.Equal(new[] { 1, 4, 5, 9 }, atari7800.Rows.Select(row => row.Entry.Rank));
        Assert.Equal("3 of 4 in library", atari7800.Counter);

        var nes = AllTimeBest.Build(Ranking, Library, "nes", ownedOnly: false);
        Assert.Equal(new[] { 1, 3, 4, 9 }, nes.Rows.Select(row => row.Entry.Rank));
        Assert.Equal("2 of 4 in library", nes.Counter);
        var snes = AllTimeBest.Build(Ranking, Library, "snes", ownedOnly: false);
        Assert.Equal(new[] { 2 }, snes.Rows.Select(row => row.Entry.Rank));
        Assert.Equal("1 of 1 in library", snes.Counter);
        // Owned on another system, the game still reads as in the library.
        Assert.True(nes.Rows.Single(row => row.Entry.Rank == 4).Owned);
    }

    [Fact]
    public void TheGameBoyFilterIncludesColorReleasesAndCountsThemAsOwned()
    {
        RankedGame[] ranking = [new("color", "Color", 1, ["gbc"]), new("dual", "Dual", 2, ["gb", "gbc"])];
        var owned = new Dictionary<string, IReadOnlySet<string>> { ["color"] = new HashSet<string> { "gbc" } };
        var view = AllTimeBest.Build(ranking, owned, "gb", ownedOnly: false);

        Assert.Equal("1 of 2 in library", view.Counter);
        Assert.Equal(new BestSystemChip("gb", true), Assert.Single(view.Rows[0].Chips));
        Assert.Equal(new BestSystemChip("gb", false), Assert.Single(view.Rows[1].Chips));
        Assert.DoesNotContain("gbc", AllTimeBest.Systems);
    }

    [Fact]
    public void InLibraryOnlyCombinesWithTheSystemFilter()
    {
        Assert.Equal(new[] { 1, 2, 3, 4, 9 },
            AllTimeBest.Build(Ranking, Library, null, ownedOnly: true).Rows.Select(row => row.Entry.Rank));

        var nes = AllTimeBest.Build(Ranking, Library, "nes", ownedOnly: true);
        Assert.Equal(new[] { 1, 3 }, nes.Rows.Select(row => row.Entry.Rank));
        Assert.Equal("2 of 4 in library", nes.Counter);

        Assert.Equal(new[] { 3 }, AllTimeBest.Build(Ranking, Library, "atari2600", ownedOnly: true).Rows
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
        Assert.Equal(new[] { "atari7800", "nes" }, owned["two-systems"].Order());
    }

    [Fact]
    public void TheBundledRankingFiltersBySystem()
    {
        var none = new Dictionary<string, IReadOnlySet<string>>();
        Assert.Equal("0 of 1,000 in library", AllTimeBest.Build(AllTimeRanking.Entries, none, null, false).Counter);

        foreach (var system in AllTimeRanking.Entries.SelectMany(entry => entry.Systems).Select(GameSystems.LibraryGroupKey).Distinct())
            Assert.Contains(system, AllTimeBest.Systems);
        var kungFu = AllTimeBest.Build(AllTimeRanking.Entries, none, "atari7800", false).Rows.Single(row => row.Entry.Game == "kung-fu");
        Assert.Equal(723, kungFu.Entry.Rank);
        Assert.Equal(new[] { "atari2600", "atari7800", "nes" }, kungFu.Chips.Select(chip => chip.System));
        Assert.All(kungFu.Chips, chip => Assert.False(chip.Owned));
        Assert.Empty(AllTimeBest.Build(Ranking, Library, "ps1", false).Rows);

        var atari2600 = AllTimeBest.Build(AllTimeRanking.Entries, none, "atari2600", false);
        var last = atari2600.Rows[^1];
        Assert.Equal((994, "Outlaw"), (last.Entry.Rank, last.Entry.Title));
        Assert.Equal(new BestSystemChip("atari2600", false), Assert.Single(last.Chips));
        Assert.DoesNotContain(AllTimeBest.Build(AllTimeRanking.Entries, none, "nes", false).Rows,
            row => row.Entry.Rank == 1000);
    }
}

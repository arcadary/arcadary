using System.IO;
using System.Linq;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class AllTimeRankingTests
{
    [Fact]
    public void BundledMasterListsEveryPositionAndResolvesLibraryGames()
    {
        var ranks = AllTimeRanking.Entries;
        Assert.Equal(Enumerable.Range(1, 1000), ranks.Select(entry => entry.Rank));
        Assert.Distinct(ranks.Select(entry => entry.Game));
        Assert.Equal("Tetris", ranks[0].Title);
        Assert.Equal("gb", ranks[0].Systems[0]);
        Assert.Equal("Sonic Spinball", ranks[^1].Title);
        Assert.Equal(63, AllTimeRanking.Find("super-mario-bros-3")?.Rank);
        Assert.Equal("atari2600", AllTimeRanking.Find("pitfall")?.Systems[0]);
        Assert.Equal(new[] { "atari7800" }, AllTimeRanking.Find("ninja-golf")?.Systems);

        var kungFu = Assert.IsType<AllTimeRank>(AllTimeRanking.Find("kung-fu"));
        Assert.Equal(724, kungFu.Rank);
        Assert.Equal(new[] { "nes" }, kungFu.Systems);

        Assert.Equal((4, "boulder-dash", "c64"), (ranks[3].Rank, ranks[3].Game, ranks[3].Systems[0]));
        Assert.Equal((9, "speedball-2-brutal-deluxe", "amiga"), (ranks[8].Rank, ranks[8].Game, ranks[8].Systems[0]));
        var zak = Assert.IsType<AllTimeRank>(AllTimeRanking.Find("zak-mckracken-and-the-alien-mindbenders"));
        Assert.Equal(978, zak.Rank);
        Assert.Equal(new[] { "c64", "pc" }, zak.Systems);
        var bionicCommando = Assert.IsType<AllTimeRank>(AllTimeRanking.Find("bionic-commando"));
        Assert.Equal(146, bionicCommando.Rank);
        Assert.Equal(new[] { "nes", "gb" }, bionicCommando.Systems);
        Assert.Null(AllTimeRanking.Find("bionic-commando-game-boy"));
        Assert.Equal("ps1", AllTimeRanking.Find("doom")?.Systems[0]);
        // Hardware scope keeps later releases on eligible systems.
        Assert.Equal("dreamcast", AllTimeRanking.Find("rez")?.Systems[0]);
        Assert.Equal("gbc", AllTimeRanking.Find("shantae")?.Systems[0]);
        Assert.Null(AllTimeRanking.Find("halo-combat-evolved"));
        Assert.Null(AllTimeRanking.Find("unranked-game"));
        Assert.Null(AllTimeRanking.Find(null));
    }

    [Fact]
    public void ARankingShippedForOneSystemKeepsGlobalRankNumbers()
    {
        using var json = new MemoryStream("""
            {"version":1,"entries":[
                {"rank":2,"game":"nes-game","systems":["nes"]},
                {"rank":3,"game":"both-systems","systems":["nes"]}
            ]}
            """u8.ToArray());
        var ranking = AllTimeRanking.Load(json);

        Assert.Equal(2, ranking.Single(entry => entry.Game == "nes-game").Rank);
        Assert.Equal(3, ranking.Single(entry => entry.Game == "both-systems").Rank);
        Assert.Throws<InvalidDataException>(() => AllTimeRanking.Load(new MemoryStream("""
            {"version":1,"entries":[{"rank":2,"game":"a","systems":["nes"]},{"rank":2,"game":"b","systems":["nes"]}]}
            """u8.ToArray())));
    }

    [Fact]
    public void FilteringAMixedRankingKeepsTheSameRankForBothSystems()
    {
        using var json = new MemoryStream("""
            {"version":1,"entries":[
                {"rank":1,"game":"snes-game","systems":["snes"]},
                {"rank":2,"game":"nes-game","systems":["nes"]},
                {"rank":3,"game":"both-systems","systems":["nes","snes"]}
            ]}
            """u8.ToArray());
        var ranking = AllTimeRanking.Load(json);

        Assert.Equal(3, ranking.Single(entry => entry.Game == "both-systems").Rank);
        Assert.Equal(new[] { 1, 3 }, ranking.Where(entry => entry.Systems.Contains("snes"))
            .Select(entry => entry.Rank).Order());
        Assert.Equal(new[] { 2, 3 }, ranking.Where(entry => entry.Systems.Contains("nes"))
            .Select(entry => entry.Rank).Order());
    }
}

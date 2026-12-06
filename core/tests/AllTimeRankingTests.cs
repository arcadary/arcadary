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
        Assert.Equal("Tetris", ranks[0].Title);
        Assert.Equal("gb", ranks[0].Systems[0]);
        Assert.Equal("E.T. the Extra-Terrestrial", ranks[^1].Title);
        Assert.Equal(13, AllTimeRanking.Find("super-mario-bros-3")?.Rank);
        Assert.Equal("atari2600", AllTimeRanking.Find("pitfall")?.Systems[0]);
        Assert.Equal(new[] { "atari7800" }, AllTimeRanking.Find("ninja-golf")?.Systems);

        var kungFu = Assert.IsType<AllTimeRank>(AllTimeRanking.Find("kung-fu"));
        Assert.Equal(810, kungFu.Rank);
        Assert.Equal(new[] { "nes" }, kungFu.Systems);

        var halo = Assert.IsType<AllTimeRank>(AllTimeRanking.Find("halo-combat-evolved"));
        Assert.Equal(14, halo.Rank);
        Assert.Equal(new[] { "xbox" }, halo.Systems);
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

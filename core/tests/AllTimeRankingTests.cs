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
        Assert.Equal("n64", Assert.Single(ranks[0].Systems));
        Assert.Equal("The Legend of Zelda: Ocarina of Time", ranks[0].Title);
        Assert.Equal("E.T. the Extra-Terrestrial", ranks[^1].Title);
        Assert.Equal(new[] { 602, 935 }, ranks.Where(entry => entry.Game == "kung-fu").Select(entry => entry.Rank));
        Assert.Equal(7, AllTimeRanking.Find("super-mario-bros-3")?.Rank);
        Assert.Equal(new[] { "atari2600" }, AllTimeRanking.Find("pitfall")?.Systems);
        Assert.Equal(new[] { "atari7800" }, AllTimeRanking.Find("ninja-golf")?.Systems);

        var kungFu = Assert.IsType<AllTimeRank>(AllTimeRanking.Find("kung-fu"));
        Assert.Equal(602, kungFu.Rank);
        Assert.Equal(new[] { "nes", "atari7800" }, kungFu.Systems);

        var iceHockey = Assert.IsType<AllTimeRank>(AllTimeRanking.Find("ice-hockey"));
        Assert.Equal(953, iceHockey.Rank);
        Assert.Equal(new[] { "nes" }, iceHockey.Systems);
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

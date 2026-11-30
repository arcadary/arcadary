using System;
using System.Linq;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class NesPlaythroughTests
{
    private const string Media = "https://media.arcadary.org/";

    [Fact]
    public void SelectsTheFirstPlayableVideoByPositionForTheDefaultReleaseSystem()
    {
        NesCatalogVideo[] videos =
        [
            Video("nes", 5, new NesCatalogChapter(0, "Second NES video", Media + "second.ogv")),
            Video("c64", 0, new NesCatalogChapter(0, "C64 video", Media + "c64.ogv")),
            Video("nes", 0, new NesCatalogChapter(0, "Earlier document", null)),
            Video("nes", 2, new NesCatalogChapter(0, "First NES video", Media + "first.ogv")),
        ];
        var game = new NesGamePage(null, null, null, null, null, null, null, null, null, null, null, null, videos);
        var nes = new NesReleaseDetails(new("nes", "USA", null, null, null, null, null, null), null, false, null, null);
        var c64 = nes with { Catalog = nes.Catalog! with { System = "c64" } };
        var details = new NesGameDetails(game, null, [c64, nes], nes, NesCatalogState.Found);

        Assert.Equal(Media + "first.ogv", Assert.Single(details.Playthrough!.Chapters).Url);
        Assert.Equal(Media + "c64.ogv", Assert.Single((details with { Default = c64 }).Playthrough!.Chapters).Url);
        Assert.Null((details with { Default = nes with { Catalog = null } }).Playthrough);
    }

    [Fact]
    public void MapsOnlyUsableChapterFilesAndAdvancesInTimelineOrder()
    {
        var video = Video("nes", 0,
            new(60, "End", Media + "end.ogv"),
            new(10, "Legacy chapter", null),
            new(15, "Wrong format", Media + "clip.webm"),
            new(20, "Wrong host", "https://example.org/clip.ogv"),
            new(0, "Start", Media + "start.OGV?version=2"));

        var playthrough = NesPlaythrough.Select([video], "nes")!;
        Assert.Equal(new[] { Media + "start.OGV?version=2", Media + "end.ogv" }, playthrough.Chapters.Select(chapter => chapter.Url));
        Assert.Equal(new[] { 0d, 60d }, playthrough.Chapters.Select(chapter => chapter.Start));
        Assert.Equal(1, playthrough.NextChapter(0));
        Assert.Null(playthrough.NextChapter(1));
        Assert.Null(playthrough.NextChapter(-1));
    }

    [Fact]
    public void HidesLegacyPlaythroughsWithoutAChapterFile()
    {
        var video = Video("nes", 0, new NesCatalogChapter(0, "Legacy chapter", null)) with { Url = Media + "index.m3u8" };
        Assert.Null(NesPlaythrough.Select([video], "nes"));
        Assert.Null(NesPlaythrough.Select([video with { Chapters = null }], "nes"));
    }

    [Theory]
    [InlineData(12, 10, 30, 22)]
    [InlineData(12, -10, 30, 2)]
    [InlineData(2, -10, 30, 0)]
    [InlineData(25, 10, 30, 30)]
    [InlineData(0, 10, 0, 0)]
    public void ClampsSeeksToTheLocalChapter(double position, double offset, double length, double expected)
    {
        if (length > 0 && expected == length)
            expected = Math.BitDecrement(length);
        Assert.Equal(expected, NesPlaythrough.SeekPosition(position, offset, length));
    }

    private static NesCatalogVideo Video(string system, int position, params NesCatalogChapter[] chapters) =>
        new(null, system, null, null, position, 120, chapters, null);
}

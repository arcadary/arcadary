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
            Video("nes", 5, new NesCatalogChapter(0, "Second NES video", Media + "second.webm")),
            Video("c64", 0, new NesCatalogChapter(0, "C64 video", Media + "c64.webm")),
            Video("nes", 0, new NesCatalogChapter(0, "Earlier document", null)),
            Video("nes", 2, new NesCatalogChapter(0, "First NES video", Media + "first.webm")),
        ];
        var game = new NesGamePage(null, null, null, null, null, null, null, null, null, null, null, null, videos);
        var nes = new NesReleaseDetails(new("nes", "USA", null, null, null, null, null, null), null, false, null, null);
        var c64 = nes with { Catalog = nes.Catalog! with { System = "c64" } };
        var details = new NesGameDetails(game, null, [c64, nes], nes, NesCatalogState.Found);

        Assert.Equal(Media + "first.webm", Assert.Single(details.Playthrough!.Chapters).Url);
        Assert.Equal(Media + "c64.webm", Assert.Single((details with { Default = c64 }).Playthrough!.Chapters).Url);
        Assert.Null((details with { Default = nes with { Catalog = null } }).Playthrough);
    }

    [Fact]
    public void SelectsOnlyUsableWebmChaptersInTimelineOrder()
    {
        var video = Video("nes", 0,
            new(60, null, Media + "end.webm"),
            new(10, "Legacy chapter", null),
            new(15, "Wrong format", Media + "clip.ogv"),
            new(20, "Wrong host", "https://example.org/clip.webm"),
            new(0, "Start", Media + "start.WEBM?version=2"));

        var playthrough = Assert.IsType<NesPlaythrough>(NesPlaythrough.Select([video], "nes"));
        Assert.Equal(new[] { Media + "start.WEBM?version=2", Media + "end.webm" }, playthrough.Chapters.Select(chapter => chapter.Url));
        Assert.Equal(new double[] { 0, 60 }, playthrough.Chapters.Select(chapter => chapter.Start));
        Assert.Equal(new[] { "Start", string.Empty }, playthrough.Chapters.Select(chapter => chapter.Title));
    }

    [Fact]
    public void HidesLegacyPlaythroughsWithoutAChapterFile()
    {
        var video = Video("nes", 0, new NesCatalogChapter(0, "Legacy chapter", null));
        Assert.Null(NesPlaythrough.Select([video], "nes"));
        Assert.Null(NesPlaythrough.Select([video with { Chapters = null }], "nes"));
    }

    private static NesCatalogVideo Video(string system, int position, params NesCatalogChapter[] chapters) =>
        new(null, system, null, null, position, 120, chapters);
}

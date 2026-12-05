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
            Video("atari7800", 0, new NesCatalogChapter(0, "Atari 7800 video", Media + "atari.webm")),
            Video("nes", 0, new NesCatalogChapter(0, "Earlier document", null)),
            Video("nes", 2, new NesCatalogChapter(0, "First NES video", Media + "first.webm")) with { IsSample = true },
        ];
        var game = new NesGamePage(null, null, null, null, null, null, null, null, null, null, null, null, videos);
        var nes = new NesReleaseDetails(new("nes", "USA", null, null, null, null, null, null),
            new NesLibraryGame(new string('a', 40), "NES copy"), false, null, null);
        var atari = new NesReleaseDetails(new("atari7800", "USA", null, null, null, null, null, null),
            new NesLibraryGame(new string('b', 40), "Atari copy") { Extension = ".a78" }, false, null, null);
        var details = new NesGameDetails(game, null, [atari, nes], nes, NesCatalogState.Found);

        var choices = (details with { Default = atari }).GetPlaythroughs();
        Assert.Equal(new[] { "nes", "atari7800" }, choices.Systems.Select(system => system.Key));
        Assert.Equal(0, details.GetPlaythroughs().StartIndex);
        Assert.Equal(1, choices.StartIndex);
        Assert.True(choices.Systems[0].Video.IsSample);
        Assert.False(choices.Systems[1].Video.IsSample);
        Assert.Equal(Media + "first.webm", Assert.Single(choices.Systems[0].Video.Chapters).Url);
        Assert.Equal(Media + "atari.webm", Assert.Single(choices.Systems[1].Video.Chapters).Url);
        Assert.Null(choices.MissingDefaultSystemLabel);

        var nesOnly = (details with { Releases = [atari with { LocalGame = null }, nes] }).GetPlaythroughs();
        Assert.Equal("nes", Assert.Single(nesOnly.Systems).Key);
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

    [Fact]
    public void FallsBackToTheFirstOwnedSystemWithAPlayableVideoAndReportsASingleMissingDefault()
    {
        var details = NesGameDetails.Local(new NesLibraryGame(new string('a', 40), "Local copy") { Extension = ".a78" });
        var ownedNes = new NesReleaseDetails(null, new NesLibraryGame(new string('b', 40), "NES copy"), false, null, null);
        var ownedAtari2600 = new NesReleaseDetails(null,
            new NesLibraryGame(new string('c', 40), "Atari 2600 copy") { Extension = ".a26" }, false, null, null);
        var atari = Video("atari2600", 2, new NesCatalogChapter(0, "Atari", Media + "atari.webm"));
        var nes = Video("nes", 0, new NesCatalogChapter(0, "NES", Media + "nes.webm"));
        var unavailable = Video("atari7800", 0, new NesCatalogChapter(0, "Legacy chapter", null));
        var game = new NesGamePage(null, null, null, null, null, null, null, null, null, null, null, null, [unavailable, atari, nes]);
        var owned = details with { Catalog = game, Releases = [details.Default, ownedNes, ownedAtari2600] };

        var multiple = owned.GetPlaythroughs();
        Assert.Equal("atari2600", multiple.Systems[multiple.StartIndex].Key);
        Assert.Null(multiple.MissingDefaultSystemLabel);

        var single = (owned with { Catalog = game with { Videos = [unavailable, atari] } }).GetPlaythroughs();
        Assert.Equal("atari2600", Assert.Single(single.Systems).Key);
        Assert.Equal("Atari 7800", single.MissingDefaultSystemLabel);

        var notOwned = (owned with { Releases = [details.Default, ownedNes] }).GetPlaythroughs();
        Assert.Equal("nes", Assert.Single(notOwned.Systems).Key);

        var none = (owned with { Catalog = game with { Videos = [unavailable] } }).GetPlaythroughs();
        Assert.Empty(none.Systems);
        Assert.Null(none.MissingDefaultSystemLabel);
    }

    [Fact]
    public void OffersARecordingOnlyForTheShownVideoOnAnOwnedRelease()
    {
        var video = Video("nes", 0, new NesCatalogChapter(0, "Start", Media + "start.webm")) with { Id = "video-1" };
        var game = new NesGamePage(null, null, null, null, null, null, null, null, null, null, null, null, [video]);
        var recorded = new NesReleaseDetails(new("nes", "USA", null, null, null, null, null, null,
            [new("recording-2", "video-2"), new("recording-1", "video-1")]),
            new NesLibraryGame(new string('a', 40), "Local copy"), true, null, null);
        var details = new NesGameDetails(game, null, [recorded], recorded, NesCatalogState.Found);

        var owned = Assert.Single(details.GetPlaythroughs().Systems);
        Assert.Equal("recording-1", owned.RecordingId);
        Assert.Equal(recorded.LocalGame, owned.RecordingGame);
        var sample = details with { Catalog = game with { Videos = [video with { IsSample = true }] } };
        Assert.Null(Assert.Single(sample.GetPlaythroughs().Systems).RecordingId);

        var unowned = recorded with { LocalGame = null, OwnedFiles = [] };
        Assert.Empty((details with { Default = unowned, Releases = [unowned] }).GetPlaythroughs().Systems);

        var atari = recorded with
        {
            Catalog = recorded.Catalog! with { System = "atari7800" },
            LocalGame = recorded.LocalGame! with { Extension = ".a78" },
        };
        var alternate = Assert.Single((details with { Default = atari, Releases = [atari, unowned, recorded] }).GetPlaythroughs().Systems);
        Assert.Equal(recorded.LocalGame, alternate.RecordingGame);
        Assert.Equal("recording-1", alternate.RecordingId);

        var otherVideo = recorded.Catalog! with { Recordings = [new("recording-2", "video-2")] };
        var noMatch = details with { Default = recorded with { Catalog = otherVideo } };
        Assert.Null(Assert.Single(noMatch.GetPlaythroughs().Systems).RecordingId);
    }

    [Theory]
    [InlineData(0.24f, 0)]
    [InlineData(0.25f, 4)]
    [InlineData(0.50f, 6)]
    [InlineData(0.75f, 8)]
    [InlineData(0.94f, 8)]
    [InlineData(0.95f, 12)]
    public void MapsStickDeflectionToSignedWindSpeed(float deflection, int speed)
    {
        Assert.Equal(speed, NesPlaythrough.WindSpeed(deflection));
        Assert.Equal(-speed, NesPlaythrough.WindSpeed(-deflection));
    }

    private static NesCatalogVideo Video(string system, int position, params NesCatalogChapter[] chapters) =>
        new(null, system, null, null, position, 120, chapters);
}

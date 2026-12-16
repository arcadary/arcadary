using System;
using System.Linq;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class NesPlaythroughTests
{
    private const string Media = "https://media.arcadary.org/";

    [Fact]
    public void ListsEveryPlayableVideoByPositionWithinEachOwnedSystem()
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

        var duplicate = videos[0] with { Position = 6 };
        var repeated = details with { Catalog = game with { Videos = [.. videos, duplicate] } };
        Assert.Equal(3, repeated.GetPlaythroughs().Systems.Count);
        var choices = (details with { Default = atari }).GetPlaythroughs();
        Assert.Equal(new[] { "nes", "nes", "atari7800" }, choices.Systems.Select(system => system.Key));
        Assert.Equal(0, details.GetPlaythroughs().StartIndex);
        Assert.Equal(2, choices.StartIndex);
        Assert.True(choices.Systems[0].Video.IsSample);
        Assert.False(choices.Systems[1].Video.IsSample);
        Assert.Equal(Media + "first.webm", Assert.Single(choices.Systems[0].Video.Chapters).Url);
        Assert.Equal(Media + "second.webm", Assert.Single(choices.Systems[1].Video.Chapters).Url);
        Assert.Equal(Media + "atari.webm", Assert.Single(choices.Systems[2].Video.Chapters).Url);

        var nesOnly = (details with { Releases = [atari with { LocalGame = null }, nes] }).GetPlaythroughs();
        Assert.Equal(new[] { "nes", "nes" }, nesOnly.Systems.Select(system => system.Key));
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

        var playthrough = Assert.IsType<NesPlaythrough>(NesPlaythrough.FromVideo(video));
        Assert.Equal(new[] { Media + "start.WEBM?version=2", Media + "end.webm" }, playthrough.Chapters.Select(chapter => chapter.Url));
        Assert.Equal(new double[] { 0, 60 }, playthrough.Chapters.Select(chapter => chapter.Start));
        Assert.Equal(new[] { "Start", string.Empty }, playthrough.Chapters.Select(chapter => chapter.Title));
    }

    [Fact]
    public void HidesLegacyPlaythroughsWithoutAChapterFile()
    {
        var video = Video("nes", 0, new NesCatalogChapter(0, "Legacy chapter", null));
        Assert.Null(NesPlaythrough.FromVideo(video));
        Assert.Null(NesPlaythrough.FromVideo(video with { Chapters = null }));
    }

    [Fact]
    public void FallsBackToTheFirstOwnedSystemWithAPlayableVideo()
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

        var recordedNes = ownedNes with { Catalog = new("nes", "USA", null, null, null, null, null, null,
            [new("recording", "nes-video")]) };
        var recorded = nes with { Id = "nes-video" };
        var withReplay = owned with
        {
            Releases = [details.Default, recordedNes, ownedAtari2600],
            Catalog = game with { Videos = [atari, recorded, recorded with { Position = 3 }] }
        };
        var replay = withReplay.GetPlaythroughs();
        Assert.Equal(2, replay.Systems.Count);
        Assert.Equal("recording", replay.Systems[1].RecordingId);
        Assert.Equal("atari2600", replay.Systems[replay.StartIndex].Key);
        Assert.Equal(1, (withReplay with { Default = recordedNes }).GetPlaythroughs().StartIndex);

        var single = (owned with { Catalog = game with { Videos = [unavailable, atari] } }).GetPlaythroughs();
        Assert.Equal("atari2600", Assert.Single(single.Systems).Key);
        Assert.Equal(0, single.StartIndex);

        var notOwned = (owned with { Releases = [details.Default, ownedNes] }).GetPlaythroughs();
        Assert.Equal("nes", Assert.Single(notOwned.Systems).Key);

        var none = (owned with { Catalog = game with { Videos = [unavailable] } }).GetPlaythroughs();
        Assert.Empty(none.Systems);
        Assert.Equal(-1, none.StartIndex);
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
        var noRecording = recorded with { Catalog = otherVideo };
        var noMatch = details with { Releases = [noRecording], Default = noRecording };
        Assert.Null(Assert.Single(noMatch.GetPlaythroughs().Systems).RecordingId);
    }

    [Theory]
    [InlineData("nes", ".nes")]
    [InlineData("atari2600", ".a26")]
    [InlineData("atari7800", ".a78")]
    [InlineData("snes", ".sfc")]
    public void EachVideoFindsItsOwnRecordingAcrossInstalledReleases(string system, string extension)
    {
        var video = Video(system, 0, new NesCatalogChapter(0, "Start", Media + "start.webm")) with { Id = "v1", Title = "Game 1" };
        var other = video with { Id = "v2", Title = "Game 2", Position = 1 };
        var catalog = new NesGamePage(null, null, null, null, null, null, null, null, null, null, null, null, [other, video]);
        var file = new NesLibraryGame(new string('a', 40), "US game") { Extension = extension };
        var usa = new NesReleaseDetails(new(system, "USA", null, null, null, null, [new(file.FileSha1, "verified")], null,
            [new("us-game-one", "v1"), new("us-game-two", "v2")]), file, true, null, null);
        var europe = new NesReleaseDetails(usa.Catalog! with { Region = "Europe", Files = [new(new string('b', 40), "verified")], Recordings = [new("eu-game-two", "v2")] },
            file with { FileSha1 = new string('b', 40) }, true, null, null);

        var choices = new NesGameDetails(catalog, null, [usa, europe], europe, NesCatalogState.Found).GetPlaythroughs();
        Assert.Collection(choices.Systems,
            first =>
            {
                Assert.EndsWith("Game 1", first.Label);
                Assert.Equal(("us-game-one", file), (first.RecordingId, first.RecordingGame));
            },
            second =>
            {
                Assert.EndsWith("Game 2", second.Label);
                Assert.Equal(("eu-game-two", europe.LocalGame), (second.RecordingId, second.RecordingGame));
            });
    }

    [Fact]
    public void Atari7800PayloadMatchesWithAnUnlistedHeaderRemainWatchable()
    {
        var video = Video("atari7800", 0, new NesCatalogChapter(0, "Start", Media + "start.webm")) with { Id = "v1" };
        var game = new NesGamePage(null, null, null, null, null, null, null, null, null, null, null, null, [video]);
        var file = new NesLibraryGame(new string('a', 40), "Header variant") { Extension = ".a78" };
        var release = new NesReleaseDetails(new("atari7800", "USA", null, null, null, null,
            [new(new string('b', 40), "verified")], null, [new("r1", "v1")]), file, false, null, null);
        var choices = new NesGameDetails(game, null, [release], release, NesCatalogState.Found).GetPlaythroughs();
        Assert.Null(Assert.Single(choices.Systems).RecordingGame);
    }

    [Theory]
    [InlineData("Version 1.0", "Paradox Crack")]
    [InlineData("Version 1.1", "Zenith Crack")]
    public void AmigaVersionHeadsRegionlessRelease(string version, string label)
    {
        var catalog = new NesCatalogRelease("amiga", null, version, label, null, null, null, null);
        var release = new NesReleaseDetails(catalog, null, true, null, null);
        Assert.Equal((version, label), (release.DisplayName, release.Subtitle));
    }

    [Fact]
    public void AmigaHandoffSelectsTheExactBootDiskAndRequiresTheRecordedSet()
    {
        var boot = new NesLibraryGame(new string('a', 40), "Recorded boot") { Extension = ".adf" };
        var disk2 = new NesLibraryGame(new string('b', 40), "Recorded disk 2") { Extension = ".adf" };
        var preferred = new NesLibraryGame(new string('c', 40), "Alternate boot") { Extension = ".adf" };
        var video = Video("amiga", 0, new NesCatalogChapter(0, "Opening", Media + "start.webm")) with { Id = "v1" };
        var game = new NesGamePage(null, null, null, null, null, null, null, null, null, null, null, null, [video]);
        var reference = new NesCatalogRecording("r1", "v1", new("a500-1.3", [boot.FileSha1, disk2.FileSha1]));
        var catalog = new NesCatalogRelease("amiga", null, null, null, null, null, null, null, [reference]);
        var release = new NesReleaseDetails(catalog, preferred, true, null, null) { OwnedFiles = [preferred, boot, disk2] };
        NesPlaythroughSystem Entry(NesReleaseDetails row) => Assert.Single(
            new NesGameDetails(game, null, [row], row, NesCatalogState.Found).GetPlaythroughs().Systems);

        Assert.Equal(boot, Entry(release).RecordingGame);
        Assert.Equal("r1", Entry(release).RecordingId);
        Assert.Null(Entry(release with { OwnedFiles = [preferred, boot] }).RecordingId);
        var shared = release with { OwnedFiles = [preferred, boot], InstalledAmigaRecordingDisks = new[] { disk2.FileSha1 }.ToHashSet() };
        Assert.Equal(boot, Entry(shared).RecordingGame);
        Assert.Null(Entry(shared with { OwnedFiles = [preferred] }).RecordingId);
        Assert.Null(Entry(release with { Catalog = catalog with { Recordings = [reference with { AmigaSetup = null }] } }).RecordingId);
    }

    [Fact]
    public void FootageAndReplayUseIndependentSameSystemEvidenceForInstalledAndCatalogReleases()
    {
        var video = Video("snes", 0, new NesCatalogChapter(0, "Opening", Media + "start.webm")) with { Id = "v1" };
        var file = new NesLibraryGame(new string('a', 40), "Japan copy") { Extension = ".sfc" };
        var catalog = new NesCatalogRelease("snes", "Japan", null, "Regional title", null, null, null, null);
        var japan = new NesReleaseDetails(catalog, file, true, null, null);
        Assert.Equal(("Japan", "Regional title"), (japan.DisplayName, japan.Subtitle));
        Assert.Equal((false, false), japan.VideoIndicators([video]));
        var compatible = japan with { Catalog = catalog with { Recordings = [new("r1", "v1")] } };
        Assert.Equal((false, true), compatible.VideoIndicators([video]));

        var source = new NesReleaseDetails(compatible.Catalog! with { Region = "USA", RecordedVideoIds = ["v1"] },
            null, false, null, null);
        Assert.Equal((true, true), source.VideoIndicators([video]));
        Assert.Equal((true, false), source.VideoIndicators([video with { IsSample = true }]));
        Assert.Equal((false, false), source.VideoIndicators([video with { System = "nes" }]));
        Assert.Equal((false, false), source.VideoIndicators([video with { Id = "v2" }]));
        Assert.Equal((false, false), source.VideoIndicators(null));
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

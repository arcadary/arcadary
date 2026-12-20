using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class NesCatalogTests : IDisposable
{
    private const string ExactSha1 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string CatalogSha1 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string ExactFileRoute = "/v1/files/" + ExactSha1 + ".json";
    private const string FileRoute = "/v1/files/" + CatalogSha1 + ".json";
    private const string GameRoute = "/v1/games/game-1.json";
    private const string CoverUrl = "https://media.arcadary.org/catalog/cover.png";
    private const string ChapterUrl = "https://media.arcadary.org/videos/opening/chapter-001.webm";
    private static readonly NesIdentity Identity = new(ExactSha1, CatalogSha1);
    private readonly string _data = Directory.CreateTempSubdirectory("arcadary-catalog-tests-").FullName;
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void ControlsScreenMappingsKeepOnlyAuthoredActiveActions()
    {
        NesCatalogControl action = new("a", "Use power", "Hold to charge.");
        var mappings = NesCatalogControl.ActiveMappings([
            null,
            new(null, "Missing button", null),
            new("b", "Unassigned", null),
            new("z", "Not used by this game", null),
            new("dpad", " ", null),
            action,
            new("a", "Duplicate", null),
        ]);

        Assert.Equal(action, Assert.Single(mappings).Value);
    }

    [Fact]
    public void ButtonsWithTheSameActionShareOneRow()
    {
        var mappings = NesCatalogControl.ActiveMappings([
            new("a", "Fire", "Shoots one missile."), new("b", "fire ", null), new("x", "Fire", null), new("y", "Jump", null),
        ]);

        var rows = NesCatalogControl.GroupByAction(["a", "y", "b", "z", "x"], button => button, mappings)
            .Select(row => string.Join(",", row)).ToArray();

        Assert.Equal(["a,b,x", "y"], rows);
    }

    [Fact]
    public void MissingOrInactiveControlsHaveNoMappings()
    {
        Assert.Empty(NesCatalogControl.ActiveMappings(null));
        Assert.Empty(NesCatalogControl.ActiveMappings([]));
        Assert.Empty(NesCatalogControl.ActiveMappings([
            null, new("b", "Not Used.", null), new("dpad", "Unassigned", null), new("c64-keyboard", null, null),
        ]));
    }

    [Fact]
    public void MatchedReleaseControlsTakePrecedenceOverGameControls()
    {
        const string json = """
            {
              "controls": [{"button":"dpad","action":"Game-wide action"}],
              "releases": [
                {"system":"c64","region":"Europe","controls":[{"button":"b","action":"Rotate"}]},
                {"system":"c64","region":"North America"},
                {"system":"nes","region":"USA"}
              ]
            }
            """;
        var game = JsonSerializer.Deserialize<NesGamePage>(json,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;
        var europe = game.Releases![0];
        var northAmerica = game.Releases[1];

        Assert.Equal("Rotate", Assert.Single(game.ControlsFor(GameSystem.C64, europe)!).Action);
        Assert.Null(game.ControlsFor(GameSystem.C64, northAmerica));
        Assert.Null(game.ControlsFor(GameSystem.C64));
        Assert.Equal("Game-wide action", Assert.Single(game.ControlsFor(GameSystem.Nes, europe)!).Action);

        var c64Only = game with { Releases = [europe, northAmerica] };
        Assert.Equal("Game-wide action", Assert.Single(c64Only.ControlsFor(GameSystem.C64, northAmerica)!).Action);
    }

    [Fact]
    public async Task RankedBrowseUsesTheOptedInGameDocumentCacheWithoutLookingUpAFile()
    {
        const string id = "super-mario-bros-3";
        var tag = new EntityTagHeaderValue("\"ranked-page\"");
        var transport = new CatalogTransport(request =>
        {
            Assert.Equal($"/v1/games/{id}.json", request.RequestUri!.AbsolutePath);
            if (request.Headers.IfNoneMatch.Count > 0)
            {
                Assert.Equal(tag, Assert.Single(request.Headers.IfNoneMatch));
                return new HttpResponseMessage(HttpStatusCode.NotModified) { Headers = { ETag = tag } };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(GameJson.Replace("game-1", id)),
                Headers = { ETag = tag },
            };
        });
        using var core = new NesCore(_data, transport: transport);
        Assert.Null(await core.LookupRankedGameAsync(id, Cancellation));
        await core.SetCatalogConsentAsync(true, Cancellation);
        Assert.Null(await core.LookupRankedGameAsync("unranked-game", Cancellation));
        Assert.Equal(0, transport.Requests);
        Assert.Equal(id, (await core.LookupRankedGameAsync(id, Cancellation))?.Id);
        Assert.Equal("Platform Game", core.GetCachedRankedGame(id)?.Title);
        Assert.Equal(id, (await core.LookupRankedGameAsync(id, Cancellation))?.Id);
        Assert.Equal(2, transport.Requests);
        await core.SetCatalogConsentAsync(false, Cancellation);
        Assert.Null(core.GetCachedRankedGame(id));
        Assert.Null(await core.LookupRankedGameAsync(id, Cancellation));
        Assert.Equal(2, transport.Requests);
    }

    [Fact]
    public async Task LookupJoinsTheHeaderlessFileMatchAndGameDocument()
    {
        var transport = new CatalogTransport(Document);
        using var core = new NesCore(_data, transport: transport);
        Assert.Null(core.CatalogConsent);
        Assert.Null(await core.LookupAsync(Identity, Cancellation));
        Assert.Equal(0, transport.Requests);

        await core.SetCatalogConsentAsync(true, Cancellation);

        var result = Assert.IsType<NesCatalogLookup>(await core.LookupAsync(Identity, Cancellation));
        Assert.False(result.IsCached);
        Assert.False(result.IsExactFile);
        Assert.Equal(new NesCatalogMatch(CatalogSha1, "verified", "nes", "USA", null, "game-1"), result.File);
        var game = Assert.IsType<NesGamePage>(result.Game);
        Assert.Equal(new NesCatalogPicture("nes", "title", 1, 256, 240, "Recorded licence", CoverUrl), game.CoverPicture);

        var release = Assert.Single(game.Releases!);
        Assert.Same(release, result.MatchedRelease);
        Assert.Equal(new NesCatalogRecording("recording-1", "video-1"), Assert.Single(release.Recordings!));
        Assert.Equal(new NesCatalogVerificationResult("works", null, "Mesen 1", new DateTimeOffset(2026, 11, 29, 21, 0, 0, TimeSpan.Zero)),
            release.Verification?.Emulator);

        var video = Assert.Single(game.Videos!);
        Assert.Equal(new NesCatalogChapter(0, "Start", ChapterUrl), Assert.Single(video.Chapters!));
        Assert.Equal(new NesCatalogControl("a", "Jump", "Hold to jump higher."), Assert.Single(game.Controls!));
    }

    [Fact]
    public async Task RegisteredExactFileTakesPrecedenceOverTheHeaderlessLookup()
    {
        using var core = new NesCore(_data, transport: new CatalogTransport(request =>
        {
            if (request.RequestUri!.AbsolutePath == ExactFileRoute)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(FileJson.Replace(CatalogSha1, ExactSha1)),
                };
            Assert.Equal(GameRoute, request.RequestUri.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(GameJson.Replace(CatalogSha1, ExactSha1)),
            };
        }, handleExact: true));
        await core.SetCatalogConsentAsync(true, Cancellation);

        var result = Assert.IsType<NesCatalogLookup>(await core.LookupAsync(Identity, Cancellation));
        Assert.True(result.IsExactFile);
        Assert.Equal(ExactSha1, result.File.Sha1);
        Assert.NotNull(result.MatchedRelease);
    }

    [Fact]
    public async Task ReopenedCoreRevalidatesBothDocumentsUsingTheirOwnETags()
    {
        await SeedCacheAsync();
        var transport = new CatalogTransport(request =>
        {
            var expected = TagFor(request);
            Assert.Equal(expected, Assert.Single(request.Headers.IfNoneMatch));
            return new HttpResponseMessage(HttpStatusCode.NotModified) { Headers = { ETag = expected } };
        });
        using var core = new NesCore(_data, transport: transport);
        Assert.True(core.CatalogConsent);

        var cached = Assert.IsType<NesCatalogLookup>(core.GetCachedGame(Identity));
        Assert.True(cached.IsCached);
        Assert.Equal("Platform Game", cached.Game?.Title);
        Assert.Equal(0, transport.Requests);

        var result = Assert.IsType<NesCatalogLookup>(await core.LookupAsync(Identity, Cancellation));
        Assert.False(result.IsCached);
        Assert.Equal("verified", result.File.Status);
        Assert.Equal("Platform Game", result.Game?.Title);
        Assert.Equal(3, transport.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReopenedCoreUsesCachedPageWhenOfflineOrServiceFails(bool offline)
    {
        // File responses without a validator can still identify the cached game when offline.
        await SeedCacheAsync(fileTag: false);
        using var core = new NesCore(_data, transport: new CatalogTransport(_ => offline
            ? throw new HttpRequestException("Offline")
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        var result = Assert.IsType<NesCatalogLookup>(await core.LookupAsync(Identity, Cancellation));
        Assert.True(result.IsCached);
        Assert.Equal(CatalogSha1, result.File.Sha1);
        Assert.Equal("Platform Game", result.Game?.Title);
    }

    [Theory]
    [InlineData(FileRoute)]
    [InlineData(GameRoute)]
    public async Task NotFoundEvictsOnlyTheRequestedDocument(string missingRoute)
    {
        await SeedCacheAsync();
        using (var core = new NesCore(_data, transport: new CatalogTransport(request =>
        {
            Assert.Equal(TagFor(request), Assert.Single(request.Headers.IfNoneMatch));
            return new HttpResponseMessage(request.RequestUri!.AbsolutePath == missingRoute
                ? HttpStatusCode.NotFound : HttpStatusCode.NotModified);
        })))
        {
            Assert.Null((await core.LookupAsync(Identity, Cancellation))?.Game);
        }

        using var reopened = new NesCore(_data, transport: new CatalogTransport(request =>
        {
            if (request.RequestUri!.AbsolutePath == missingRoute)
                Assert.Empty(request.Headers.IfNoneMatch);
            else
                Assert.Equal(TagFor(request), Assert.Single(request.Headers.IfNoneMatch));
            throw new HttpRequestException("Offline");
        }));
        var result = await reopened.LookupAsync(Identity, Cancellation);
        if (missingRoute == FileRoute)
            Assert.Null(result);
        else
            Assert.Null(Assert.IsType<NesCatalogLookup>(result).Game);
    }

    [Theory]
    [InlineData(GameRoute, "game-1", "game-2")]
    [InlineData(FileRoute, CatalogSha1, ExactSha1)]
    [InlineData(FileRoute, "nes", "snes")]
    public async Task MismatchedDocumentPreservesOfflineBodyAndValidator(string route, string from, string to)
    {
        await SeedCacheAsync();
        using (var core = new NesCore(_data, transport: new CatalogTransport(request =>
        {
            if (request.RequestUri!.AbsolutePath != route)
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent((route == FileRoute ? FileJson : GameJson).Replace(from, to)),
                Headers = { ETag = new EntityTagHeaderValue("\"wrong\"") },
            };
        })))
            await Assert.ThrowsAsync<InvalidDataException>(() => core.LookupAsync(Identity, Cancellation));

        using var reopened = new NesCore(_data, transport: new CatalogTransport(request =>
        {
            Assert.Equal(TagFor(request), Assert.Single(request.Headers.IfNoneMatch));
            throw new HttpRequestException("Offline");
        }));
        var result = Assert.IsType<NesCatalogLookup>(await reopened.LookupAsync(Identity, Cancellation));
        Assert.True(result.IsCached);
        Assert.Equal("Platform Game", result.Game?.Title);
    }

    [Fact]
    public async Task UnreadableBodyAfterNotModifiedRetriesWithoutValidator()
    {
        await SeedCacheAsync();
        var directory = Path.Combine(_data, "cache", "documents");
        var path = Assert.Single(Directory.GetFiles(directory), file => File.ReadAllText(file).Contains("Platform Game"));
        File.WriteAllText(path, "\"game\"\n{");
        var transport = new CatalogTransport(request =>
        {
            if (request.Headers.IfNoneMatch.Count != 0)
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            Assert.Equal(GameRoute, request.RequestUri!.AbsolutePath);
            return Document(request);
        });
        using var core = new NesCore(_data, transport: transport);
        Assert.Equal("Platform Game", (await core.LookupAsync(Identity, Cancellation))?.Game?.Title);
        Assert.Equal(4, transport.Requests);
        Assert.Equal("Platform Game", core.GetCachedGame(Identity)?.Game?.Title);
    }

    [Fact]
    public async Task OversizedDocumentIsRejectedBeforeCaching()
    {
        using var core = new NesCore(_data, transport: new CatalogTransport(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[1024 * 1024 + 1]),
        }));
        await core.SetCatalogConsentAsync(true, Cancellation);

        await Assert.ThrowsAsync<InvalidDataException>(() => core.LookupAsync(Identity, Cancellation));
        Assert.False(Directory.Exists(Path.Combine(_data, "cache")));
    }

    [Theory]
    [InlineData(CoverUrl, ".png", "media")]
    [InlineData("https://media.arcadary.org/catalog/poster.webp", ".webp", "media")]
    [InlineData(ChapterUrl, ".webm", "videos")]
    public async Task ConcurrentMediaDownloadsReturnTheSamePathAndAreReusedAfterRestart(string url, string extension, string cache)
    {
        byte[] bytes = [1, 2, 3];
        var releaseResponses = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new CatalogTransport(request =>
        {
            Assert.Equal(url, request.RequestUri!.AbsoluteUri);
            Assert.Empty(request.Headers.IfNoneMatch);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }, releaseResponses.Task);
        string path;
        using (var core = new NesCore(_data, transport: transport))
        {
            Assert.Null(core.GetCachedScreenshotPath(url));
            Assert.Null(await core.GetMediaPathAsync(url, Cancellation));
            Assert.Equal(0, transport.Requests);
            await core.SetCatalogConsentAsync(true, Cancellation);

            Assert.Null(core.GetCachedScreenshotPath(url));
            var first = extension != ".webm"
                ? core.GetScreenshotPathAsync(url, Cancellation)
                : core.GetMediaPathAsync(url, Cancellation);
            var second = core.GetMediaPathAsync(url, Cancellation);
            releaseResponses.SetResult();
            var paths = await Task.WhenAll(first, second);
            path = Assert.IsType<string>(paths[0]);
            Assert.Equal(path, paths[1]);
            Assert.Equal(extension, Path.GetExtension(path));
            Assert.Equal(Path.Combine(_data, "cache", cache), Path.GetDirectoryName(path));
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }

        using var reopened = new NesCore(_data, transport: new CatalogTransport(_ => throw new InvalidOperationException("Unexpected media request.")));
        Assert.Equal(extension != ".webm" ? path : null, reopened.GetCachedScreenshotPath(url));
        Assert.Equal(path, await reopened.GetMediaPathAsync(url, Cancellation));
        await reopened.SetCatalogConsentAsync(false, Cancellation);
        Assert.Null(reopened.GetCachedScreenshotPath(url));
        Assert.Null(await reopened.GetScreenshotPathAsync(url, Cancellation));
        Assert.Null(await reopened.GetMediaPathAsync(url, Cancellation));
    }

    [Fact]
    public async Task ScreenshotRequestsRejectWebm()
    {
        var transport = new CatalogTransport(_ => throw new InvalidOperationException("Unexpected media request."));
        using var core = new NesCore(_data, transport: transport);
        await core.SetCatalogConsentAsync(true, Cancellation);

        Assert.Null(core.GetCachedScreenshotPath(ChapterUrl));
        await Assert.ThrowsAsync<ArgumentException>(() => core.GetScreenshotPathAsync(ChapterUrl, Cancellation));
        Assert.Equal(0, transport.Requests);
    }

    [Fact]
    public void PosterAndLandscapeArtworkBelongToTheGameAndStayOutOfTheGallery()
    {
        NesCatalogPicture Picture(string? system, string kind, int width, int height) =>
            new(system, kind, 0, width, height, null, $"https://media.arcadary.org/{system}-{kind}.webp");
        var title = Picture("nes", "title", 256, 240);
        var poster = Picture(null, "poster", 848, 1264);
        var landscape = Picture(null, "landscape", 1584, 672);
        var game = new NesGamePage("game-1", "Game", null, null, null, null, null, null, null, poster, null,
            [landscape, poster, title], null);

        Assert.Equal(landscape, game.LandscapePicture);
        foreach (var system in new[] { GameSystem.Nes, GameSystem.Snes })
        {
            Assert.Equal(poster, game.PosterPictureFor(system));
            Assert.Equal(poster, game.LibraryPictureFor(system));
        }
        Assert.Equal(title, Assert.Single(game.GalleryPicturesFor(GameSystem.Nes)));
        Assert.Empty(game.GalleryPicturesFor(GameSystem.Snes));
        Assert.Equal(title, game.DetailsPictureFor(GameSystem.Nes));

        var withoutPoster = game with { CoverPicture = title, Pictures = [landscape, title] };
        Assert.Null(withoutPoster.PosterPictureFor(GameSystem.Nes));
        Assert.Equal(title, withoutPoster.LibraryPictureFor(GameSystem.Nes));
        Assert.Null(withoutPoster.LibraryPictureFor(GameSystem.Snes));

        // A cached page may still carry a portrait cover for one system.
        var cover = Picture("snes", "gameplay", 552, 828);
        var cached = withoutPoster with { CoverPicture = cover };
        Assert.Equal(cover, cached.PosterPictureFor(GameSystem.Snes));
        Assert.Null(cached.PosterPictureFor(GameSystem.Nes));
    }

    [Theory]
    [InlineData("http://media.arcadary.org/cover.png")]
    [InlineData("https://elsewhere.example/cover.png")]
    [InlineData("https://media.arcadary.org.elsewhere.example/cover.png")]
    [InlineData("https://user@media.arcadary.org/cover.png")]
    [InlineData("https://@media.arcadary.org/cover.png")]
    [InlineData("https://media.arcadary.org:8443/cover.png")]
    public async Task MediaOutsideTheAllowedOriginIsRefused(string url)
    {
        var transport = new CatalogTransport(_ => throw new InvalidOperationException("Unexpected media request."));
        using var core = new NesCore(_data, transport: transport);
        await core.SetCatalogConsentAsync(true, Cancellation);

        Assert.Null(core.GetCachedScreenshotPath(url));
        await Assert.ThrowsAsync<ArgumentException>(() => core.GetScreenshotPathAsync(url, Cancellation));
        await Assert.ThrowsAsync<ArgumentException>(() => core.GetMediaPathAsync(url, Cancellation));
        Assert.Equal(0, transport.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScreenshotCacheHitsRefreshRecencyAcrossBothFolders(bool cachedOnly)
    {
        const string nextChapter = "https://media.arcadary.org/videos/opening/chapter-002.webm";
        var transport = new CatalogTransport(_ => MediaResponse());
        using var catalog = new NesCatalog(new Uri("https://api.arcadary.org"), _data, transport, mediaCacheBytes: 6);
        string cover = await catalog.GetScreenshotPathAsync(CoverUrl, Cancellation);
        string chapter = await catalog.GetMediaPathAsync(ChapterUrl, Cancellation);
        Assert.Equal(Path.Combine(_data, "media"), Path.GetDirectoryName(cover));
        Assert.Equal(Path.Combine(_data, "videos"), Path.GetDirectoryName(chapter));
        var older = DateTime.UnixEpoch.AddDays(1);
        var newer = older.AddDays(1);
        File.SetLastWriteTimeUtc(cover, older);
        File.SetLastWriteTimeUtc(chapter, newer);
        var hit = cachedOnly
            ? catalog.GetCachedScreenshotPath(CoverUrl)
            : await catalog.GetScreenshotPathAsync(CoverUrl, Cancellation);
        Assert.Equal(cover, hit);
        Assert.True(File.GetLastWriteTimeUtc(cover) > newer);
        Assert.Equal(2, transport.Requests);

        string written = await catalog.GetMediaPathAsync(nextChapter, Cancellation);
        Assert.True(File.Exists(written));
        Assert.True(File.Exists(cover));
        Assert.False(File.Exists(chapter));
    }

    [Fact]
    public async Task ScreenshotDownloadEvictsAnOlderChapterAcrossBothFolders()
    {
        using var catalog = new NesCatalog(new Uri("https://api.arcadary.org"), _data,
            new CatalogTransport(_ => MediaResponse()), mediaCacheBytes: 6);
        string chapter = await catalog.GetMediaPathAsync(ChapterUrl, Cancellation);
        string cover = await catalog.GetScreenshotPathAsync(CoverUrl, Cancellation);
        File.SetLastWriteTimeUtc(chapter, DateTime.UnixEpoch.AddDays(1));
        File.SetLastWriteTimeUtc(cover, DateTime.UnixEpoch.AddDays(2));

        string written = await catalog.GetScreenshotPathAsync(CoverUrl + "?version=2", Cancellation);

        Assert.True(File.Exists(written));
        Assert.True(File.Exists(cover));
        Assert.False(File.Exists(chapter));
    }

    [Fact]
    public async Task KeepsTheNewDownloadEvenWhenItAloneExceedsTheCacheCap()
    {
        using var catalog = new NesCatalog(new Uri("https://api.arcadary.org"), _data,
            new CatalogTransport(_ => MediaResponse()), mediaCacheBytes: 2);
        string cover = await catalog.GetScreenshotPathAsync(CoverUrl, Cancellation);
        Assert.Equal(3, new FileInfo(cover).Length);

        string chapter = await catalog.GetMediaPathAsync(ChapterUrl, Cancellation);
        Assert.Equal(3, new FileInfo(chapter).Length);
        Assert.False(File.Exists(cover));
    }

    [Fact]
    public async Task MediaRemainsProtectedUntilItsLastLeaseIsReleased()
    {
        using var catalog = new NesCatalog(new Uri("https://api.arcadary.org"), _data,
            new CatalogTransport(_ => MediaResponse()), mediaCacheBytes: 3);
        using var first = await catalog.AcquireMediaAsync(ChapterUrl, Cancellation);
        using var second = await catalog.AcquireMediaAsync(ChapterUrl, Cancellation);
        Assert.Equal(first.Path, second.Path);

        first.Dispose();
        first.Dispose();
        string cover = await catalog.GetScreenshotPathAsync(CoverUrl, Cancellation);
        File.SetLastWriteTimeUtc(cover, DateTime.UnixEpoch.AddDays(1));
        Assert.True(File.Exists(second.Path));

        second.Dispose();
        Assert.False(File.Exists(second.Path));
        Assert.True(File.Exists(cover));
    }

    [Fact]
    public async Task ClearsOnlyUnprotectedFilesInTheSelectedMediaCache()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new CatalogTransport(_ => MediaResponse(), release.Task);
        using var core = new NesCore(_data, transport: transport);
        await core.SetCatalogConsentAsync(true, Cancellation);

        string video = Write("cache/videos/old.webm", 2);
        string picture = Write("cache/media/cover.png", 3);
        string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ChapterUrl)));
        string[] retained =
        [
            Write("cache/videos/download.tmp", 4),
            Write("cache/media/download.TMP", 5),
            Write("library/" + ExactSha1 + ".nes", 6),
            Write("saves/" + ExactSha1 + ".srm", 7),
            Write("saves/" + ExactSha1 + ".state", 8),
            Write("config/default-releases/game", 9),
            Write("cache/recordings/replay.json", 10),
        ];

        var request = core.GetMediaPathAsync(ChapterUrl, Cancellation);
        string protectedVideo = Write($"cache/videos/{key}.webm", 11);
        try
        {
            Assert.Equal(1, transport.Requests);
            Assert.Equal(2, core.ClearCachedVideos());
            Assert.False(File.Exists(video));
            Assert.True(File.Exists(picture));
            Assert.Equal(3, core.ClearCachedPictures());
            Assert.False(File.Exists(picture));
            Assert.True(File.Exists(protectedVideo));
            Assert.All(retained, path => Assert.True(File.Exists(path), path));
        }
        finally { release.SetResult(); }

        Assert.Equal(Path.GetFullPath(protectedVideo), Path.GetFullPath(await request));
        Assert.Equal(11, core.ClearCachedVideos());
        Assert.Equal(0, core.ClearCachedVideos());
        Assert.Equal(0, core.ClearCachedPictures());

        string Write(string relativePath, int bytes)
        {
            string path = Path.Combine(_data, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[bytes]);
            return path;
        }
    }

    [Fact]
    public async Task WarmCacheTrimsToTheCurrentBudgetOnFirstMediaHit()
    {
        var origin = new Uri("https://api.arcadary.org");
        string cover, chapter;
        using (var catalog = new NesCatalog(origin, _data, new CatalogTransport(_ => MediaResponse()), mediaCacheBytes: 6))
        {
            cover = await catalog.GetScreenshotPathAsync(CoverUrl, Cancellation);
            chapter = await catalog.GetMediaPathAsync(ChapterUrl, Cancellation);
        }
        File.SetLastWriteTimeUtc(cover, DateTime.UnixEpoch.AddDays(1));

        using var reopened = new NesCatalog(origin, _data,
            new CatalogTransport(_ => throw new InvalidOperationException("Unexpected media request.")), mediaCacheBytes: 3);

        Assert.Equal(cover, reopened.GetCachedScreenshotPath(CoverUrl));
        Assert.True(File.Exists(cover));
        Assert.False(File.Exists(chapter));
    }

    [Fact]
    public async Task KeepsTitlePosterAndCoverWhileGalleryMediaRotatesAfterRestart()
    {
        const string titleUrl = "https://media.arcadary.org/catalog/title.png";
        const string posterUrl = "https://media.arcadary.org/catalog/poster.webp";
        const string galleryUrl = "https://media.arcadary.org/catalog/gallery.png";
        var origin = new Uri("https://api.arcadary.org");
        string game = $$"""
            {
              "id":"game-1",
              "cover_picture":{"kind":"gameplay","url":"{{CoverUrl}}"},
              "pictures":[{"kind":"title","url":"{{titleUrl}}"},{"kind":"poster","url":"{{posterUrl}}"},{"kind":"gameplay","url":"{{galleryUrl}}"}]
            }
            """;
        var transport = new CatalogTransport(request => request.RequestUri!.AbsolutePath == GameRoute
            ? new(HttpStatusCode.OK) { Content = new StringContent(game) }
            : MediaResponse());
        string title, poster, cover, gallery, chapter;
        using (var catalog = new NesCatalog(origin, _data, transport, mediaCacheBytes: 15))
        {
            await catalog.RefreshGameAsync("game-1", Cancellation);
            title = await catalog.GetScreenshotPathAsync(titleUrl, Cancellation);
            poster = await catalog.GetScreenshotPathAsync(posterUrl, Cancellation);
            cover = await catalog.GetScreenshotPathAsync(CoverUrl, Cancellation);
            gallery = await catalog.GetScreenshotPathAsync(galleryUrl, Cancellation);
            chapter = await catalog.GetMediaPathAsync(ChapterUrl, Cancellation);
        }
        File.SetLastWriteTimeUtc(title, DateTime.UnixEpoch.AddDays(1));
        File.SetLastWriteTimeUtc(poster, DateTime.UnixEpoch.AddDays(1));
        File.SetLastWriteTimeUtc(cover, DateTime.UnixEpoch.AddDays(2));
        File.SetLastWriteTimeUtc(gallery, DateTime.UnixEpoch.AddDays(3));

        var reopenedTransport = new CatalogTransport(request => request.RequestUri!.AbsolutePath == GameRoute
            ? new(HttpStatusCode.OK) { Content = new StringContent(game) }
            : MediaResponse());
        using var reopened = new NesCatalog(origin, _data, reopenedTransport, mediaCacheBytes: 12);
        Assert.Equal(chapter, await reopened.GetMediaPathAsync(ChapterUrl, Cancellation));
        Assert.Equal(0, reopenedTransport.Requests);
        Assert.True(File.Exists(title));
        Assert.True(File.Exists(poster));
        Assert.True(File.Exists(cover));
        Assert.False(File.Exists(gallery));

        game = game.Replace($$"""{"kind":"gameplay","url":"{{CoverUrl}}"}""", "null");
        await reopened.RefreshGameAsync("game-1", Cancellation);
        Assert.Equal(gallery, await reopened.GetScreenshotPathAsync(galleryUrl, Cancellation));
        Assert.False(File.Exists(cover));
        Assert.True(File.Exists(poster));
        Assert.True(File.Exists(title));
    }

    [Fact]
    public async Task FailedMediaTransferLeavesNoPartialFileAndCanBeRetried()
    {
        var failure = new IOException("Media transfer interrupted.");
        var transport = new CatalogTransport(request =>
        {
            Assert.Equal(CoverUrl, request.RequestUri!.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new InterruptedMediaStream(failure)) };
        });
        using (var core = new NesCore(_data, transport: transport))
        {
            await core.SetCatalogConsentAsync(true, Cancellation);
            var error = await Assert.ThrowsAsync<HttpRequestException>(() => core.GetMediaPathAsync(CoverUrl, Cancellation));
            Assert.Same(failure, error.InnerException);
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(_data, "cache", "media")));
        }

        byte[] bytes = [4, 5, 6];
        using var reopened = new NesCore(_data, transport: new CatalogTransport(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
        }));
        var path = Assert.IsType<string>(await reopened.GetMediaPathAsync(CoverUrl, Cancellation));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenPlaythroughReportsConsentOffOrOfflineBeforeLoadingDav1d(bool consent)
    {
        var failure = new HttpRequestException("Offline");
        var transport = new CatalogTransport(_ => throw failure);
        using var core = new NesCore(_data, transport: transport);
        await core.SetCatalogConsentAsync(consent, Cancellation);
        using var player = core.OpenPlaythrough("unused", Playthrough());

        var state = await StartAndWaitForError(player);
        if (consent)
        {
            Assert.Equal("Not available offline", state.Error);
            Assert.Same(failure, state.ErrorDetail);
            Assert.Equal(1, transport.Requests);
        }
        else
        {
            Assert.Equal("Chapter unavailable", state.Error);
            Assert.Equal("Catalog access is disabled.", Assert.IsType<InvalidOperationException>(state.ErrorDetail).Message);
            Assert.Equal(0, transport.Requests);
        }
    }

    [Fact]
    public async Task OpenPlaythroughReportsInterruptedResponseReadsAsOffline()
    {
        var failure = new HttpIOException(HttpRequestError.ResponseEnded, "Media transfer interrupted.");
        using var core = new NesCore(_data, transport: new CatalogTransport(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new InterruptedMediaStream(failure)),
        }));
        await core.SetCatalogConsentAsync(true, Cancellation);
        using var player = core.OpenPlaythrough("unused", Playthrough());

        var state = await StartAndWaitForError(player);
        Assert.Equal("Not available offline", state.Error);
        Assert.Same(failure, Assert.IsType<HttpRequestException>(state.ErrorDetail).InnerException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenPlaythroughReportsLocalFileAndFormatFailuresAsChapterUnavailable(bool blockCacheDirectory)
    {
        using var core = new NesCore(_data, transport: new CatalogTransport(_ => MediaResponse()));
        await core.SetCatalogConsentAsync(true, Cancellation);
        if (blockCacheDirectory)
        {
            string cache = Directory.CreateDirectory(Path.Combine(_data, "cache")).FullName;
            File.WriteAllText(Path.Combine(cache, "videos"), "Blocks directory creation");
        }
        using var player = core.OpenPlaythrough("unused", Playthrough());

        var state = await StartAndWaitForError(player);
        Assert.Equal("Chapter unavailable", state.Error);
        if (blockCacheDirectory)
            Assert.IsAssignableFrom<IOException>(state.ErrorDetail);
        else
            Assert.IsType<InvalidDataException>(state.ErrorDetail);
    }

    [Fact]
    public async Task SteadyMediaTransferCanOutlastTheRequestDeadline()
    {
        byte[] bytes = [1, 2, 3, 4, 5, 6, 7, 8];
        using var catalog = new NesCatalog(new Uri("https://api.arcadary.org"), _data,
            new CatalogTransport(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new PacedMediaStream(bytes, TimeSpan.FromMilliseconds(75))),
            }), mediaHeadersTimeout: TimeSpan.FromMilliseconds(250), mediaInactivityTimeout: TimeSpan.FromMilliseconds(350));

        var path = Assert.IsType<string>(await catalog.GetMediaPathAsync(ChapterUrl, Cancellation));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task StalledMediaTransferTimesOutAndLeavesNoPartialFile()
    {
        using var catalog = new NesCatalog(new Uri("https://api.arcadary.org"), _data,
            new CatalogTransport(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new PacedMediaStream([1, 2], Timeout.InfiniteTimeSpan)),
            }), mediaInactivityTimeout: TimeSpan.FromMilliseconds(250));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            catalog.GetMediaPathAsync(ChapterUrl, Cancellation).WaitAsync(TimeSpan.FromSeconds(5), Cancellation));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_data, "videos")));
    }

    [Fact]
    public async Task RetainedPicturesStillRespectTheCacheBudget()
    {
        const string other = "https://media.arcadary.org/catalog/poster.webp";
        using var catalog = new NesCatalog(new Uri("https://api.arcadary.org"), _data,
            new CatalogTransport(request => request.RequestUri!.AbsolutePath == GameRoute
                ? new(HttpStatusCode.OK) { Content = new StringContent($$"""
                    {"id":"game-1","cover_picture":{"url":"{{CoverUrl}}"},"pictures":[{"kind":"poster","url":"{{other}}"}]}
                    """) }
                : MediaResponse()), mediaCacheBytes: 3);
        await catalog.RefreshGameAsync("game-1", Cancellation);
        string first = await catalog.GetScreenshotPathAsync(CoverUrl, Cancellation);
        string second = await catalog.GetScreenshotPathAsync(other, Cancellation);
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(second));
    }

    [Theory]
    [InlineData(CoverUrl, 16)]
    [InlineData(ChapterUrl, 480)]
    public async Task OversizedMediaIsRejectedBeforePublishing(string url, int limitMiB)
    {
        using var core = new NesCore(_data, transport: new CatalogTransport(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([]) { Headers = { ContentLength = limitMiB * 1024 * 1024 + 1 } },
        }));
        await core.SetCatalogConsentAsync(true, Cancellation);

        await Assert.ThrowsAsync<InvalidDataException>(() => core.GetMediaPathAsync(url, Cancellation));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_data, "cache"), "*", SearchOption.AllDirectories));
    }

    private async Task SeedCacheAsync(bool fileTag = true)
    {
        using var core = new NesCore(_data, transport: new CatalogTransport(request =>
        {
            var response = Document(request);
            if (!fileTag && request.RequestUri!.AbsolutePath == FileRoute)
                response.Headers.ETag = null;
            return response;
        }));
        await core.SetCatalogConsentAsync(true, Cancellation);
        Assert.NotNull((await core.LookupAsync(Identity, Cancellation))?.Game);
    }

    private static EntityTagHeaderValue TagFor(HttpRequestMessage request) => request.RequestUri!.AbsolutePath switch
    {
        FileRoute => new EntityTagHeaderValue("\"file\"", isWeak: true),
        GameRoute => new EntityTagHeaderValue("\"game\""),
        _ => throw new InvalidOperationException("Unexpected catalog route."),
    };

    private static HttpResponseMessage Document(HttpRequestMessage request)
    {
        Assert.Equal("https://api.arcadary.org", request.RequestUri!.GetLeftPart(UriPartial.Authority));
        Assert.Empty(request.Headers.IfNoneMatch);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Headers = { ETag = TagFor(request) },
            Content = new StringContent(request.RequestUri.AbsolutePath == FileRoute ? FileJson : GameJson),
        };
    }

    private const string FileJson = $$"""
        { "sha1":"{{CatalogSha1}}", "status":"verified", "game_id":"game-1", "system":"nes", "region":"USA" }
        """;

    private const string GameJson = $$"""
        {
          "id":"game-1", "title":"Platform Game",
          "controls":[{"button":"a","action":"Jump","detail":"Hold to jump higher."}],
          "cover_picture":{"system":"nes","kind":"title","position":1,"width":256,"height":240,"licence":"Recorded licence","url":"{{CoverUrl}}"},
          "releases":[{
            "system":"nes","files":[{"sha1":"{{CatalogSha1}}","status":"verified"}],
            "verification":{
              "emulator":{"status":"works", "core_version":"Mesen 1", "tested_at":"2026-11-29T21:00:00Z"}
            },
            "recordings":[{"id":"recording-1","video_id":"video-1"}]
          }],
          "videos":[{
            "chapters":[{"start":0,"title":"Start","url":"{{ChapterUrl}}"}]
          }]
        }
        """;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    private static HttpResponseMessage MediaResponse() =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };

    private static NesPlaythrough Playthrough() =>
        NesPlaythrough.FromVideo(new(null, "nes", null, null, 0, null, [new(0, "Opening", ChapterUrl)]))!;

    private static async Task<PlaythroughPlayer.PlaybackState> StartAndWaitForError(PlaythroughPlayer player)
    {
        player.Play();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (player.Error is null)
            await Task.Delay(2, timeout.Token);
        return player.State;
    }

    private sealed class InterruptedMediaStream(IOException failure) : MemoryStream([1, 2, 3])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position == 0 ? base.ReadAsync(buffer, cancellationToken) : throw failure;
    }

    private sealed class PacedMediaStream(byte[] bytes, TimeSpan interval) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position > 0)
                await Task.Delay(interval, cancellationToken);
            return await base.ReadAsync(buffer[..1], cancellationToken);
        }
    }

    private sealed class CatalogTransport(Func<HttpRequestMessage, HttpResponseMessage> respond, Task releaseResponses = null,
        bool handleExact = false) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            if (!handleExact && request.RequestUri!.AbsolutePath == ExactFileRoute)
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (releaseResponses is not null)
                await releaseResponses.WaitAsync(cancellationToken);
            return respond(request);
        }
    }
}

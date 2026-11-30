using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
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
        Assert.Equal(new NesCatalogVerificationResult("works", null, "Mesen 1", new DateTimeOffset(2026, 11, 29, 21, 0, 0, TimeSpan.Zero)),
            release.Verification?.Emulator);

        var video = Assert.Single(game.Videos!);
        Assert.Equal(new NesCatalogChapter(0, "Start", ChapterUrl), Assert.Single(video.Chapters!));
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
            var first = extension == ".png"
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
        Assert.Equal(extension == ".png" ? path : null, reopened.GetCachedScreenshotPath(url));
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

    [Fact]
    public async Task FailedMediaTransferLeavesNoPartialFileAndCanBeRetried()
    {
        var transport = new CatalogTransport(request =>
        {
            Assert.Equal(CoverUrl, request.RequestUri!.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new InterruptedMediaStream()) };
        });
        using (var core = new NesCore(_data, transport: transport))
        {
            await core.SetCatalogConsentAsync(true, Cancellation);
            await Assert.ThrowsAsync<IOException>(() => core.GetMediaPathAsync(CoverUrl, Cancellation));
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
    public async Task OversizedMediaIsRejectedBeforePublishing()
    {
        using var core = new NesCore(_data, transport: new CatalogTransport(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([]) { Headers = { ContentLength = 480 * 1024 * 1024 + 1 } },
        }));
        await core.SetCatalogConsentAsync(true, Cancellation);

        await Assert.ThrowsAsync<InvalidDataException>(() => core.GetMediaPathAsync(CoverUrl, Cancellation));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_data, "cache", "media")));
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
          "cover_picture":{"system":"nes","kind":"title","position":1,"width":256,"height":240,"licence":"Recorded licence","url":"{{CoverUrl}}"},
          "releases":[{
            "system":"nes","files":[{"sha1":"{{CatalogSha1}}","status":"verified"}],
            "verification":{
              "emulator":{"status":"works", "core_version":"Mesen 1", "tested_at":"2026-11-29T21:00:00Z"}
            }
          }],
          "videos":[{
            "chapters":[{"start":0,"title":"Start","url":"{{ChapterUrl}}"}]
          }]
        }
        """;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    private sealed class InterruptedMediaStream() : MemoryStream([1, 2, 3])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position == 0 ? base.ReadAsync(buffer, cancellationToken) : throw new IOException("Media transfer interrupted.");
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

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class LanGameImportSessionTests
{
    [Fact]
    public void StartupErrorsIdentifyTheRecoveryAction()
    {
        static string Windows(Exception error) => LanGameImportSession.StartupError(error, true);
        Assert.Contains("denied", Windows(new HttpListenerException(5)));
        Assert.Contains("in use", Windows(new HttpListenerException(183)));
        Assert.Contains("IPv4", Windows(new InvalidOperationException()));
        Assert.Contains("1234", Windows(new HttpListenerException(1234)));
        Assert.Contains("in use", LanGameImportSession.StartupError(new HttpListenerException(98), false));
        Assert.Contains("denied", LanGameImportSession.StartupError(new HttpListenerException(13), false));
    }

    [Fact]
    public void StartingOnAPortInUseExplainsTheConflict()
    {
        var data = Directory.CreateTempSubdirectory("arcadary-port-in-use-");
        try
        {
            using var core = new NesCore(data.FullName);
            using var other = new TcpListener(IPAddress.Loopback, 0);
            other.Start();
            var error = Assert.ThrowsAny<Exception>(() =>
                LanGameImportSession.StartLoopback(core, LauncherDevice.SteamMachine, ((IPEndPoint)other.LocalEndpoint).Port));
            Assert.Contains("in use", LanGameImportSession.StartupError(error, OperatingSystem.IsWindows()));
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public async Task AddGamesAutoStartIsOptInAndPersistsAlongsideCatalogConsent()
    {
        var data = Directory.CreateTempSubdirectory("arcadary-add-games-");
        try
        {
            using var core = new NesCore(data.FullName);
            Assert.False(core.StartAddGamesAutomatically);

            var cancellation = TestContext.Current.CancellationToken;
            await core.SetCatalogConsentAsync(true, cancellation);
            core.StartAddGamesAutomatically = true;

            using var reopened = new NesCore(data.FullName);
            Assert.True(reopened.StartAddGamesAutomatically);
            Assert.True(reopened.CatalogConsent);
            await reopened.SetCatalogConsentAsync(false, cancellation);
            Assert.True(reopened.StartAddGamesAutomatically);
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void ReadsEveryIpv4AnswerFromTheNetworkResolver()
    {
        const string output = "mydevice.home: 192.168.1.7 -- link: wlan0\n                   192.168.1.8 -- link: 3\n";
        Assert.Equal(new[] { IPAddress.Parse("192.168.1.7"), IPAddress.Parse("192.168.1.8") },
            LanHostnameLookup.ReadAddresses(output));
    }

    [Theory]
    [InlineData("192.168.1.7", "192.168.1.7", "mydevice", 1)]
    [InlineData("192.168.1.7,192.168.1.8", "192.168.1.7", "mydevice.local", 2)]
    [InlineData("", "127.0.0.1", "192.168.1.7", 2)]
    public async Task PrefersNamesThatResolveOnlyToTheDevice(string shortNameAddresses, string localNameAddresses,
        string expectedHost, int expectedLookups)
    {
        string[] names = ["mydevice", "mydevice.local"];
        List<string> lookups = [];
        var url = await LanGameImportSession.ResolveAddressAsync(names, [IPAddress.Parse("192.168.1.7")],
            (name, _) =>
            {
                lookups.Add(name);
                var answers = name == names[0] ? shortNameAddresses : localNameAddresses;
                return Task.FromResult(Array.ConvertAll(answers.Split(',', StringSplitOptions.RemoveEmptyEntries), IPAddress.Parse));
            }, TestContext.Current.CancellationToken);

        Assert.Equal($"http://{expectedHost}:8080/", url.AbsoluteUri);
        Assert.Equal(names[..expectedLookups], lookups);
    }

    [Theory]
    [InlineData("GET", "/api/library")]
    [InlineData("GET", "/api/game?id=0000000000000000000000000000000000000000")]
    [InlineData("GET", "/api/picture")]
    [InlineData("POST", "/api/favorite")]
    [InlineData("POST", "/api/remove")]
    [InlineData("POST", "/api/start-automatically")]
    [InlineData("POST", "/upload?name=test.nes")]
    [InlineData("POST", "/disconnect")]
    public async Task RefusesMissingAndInvalidTokensWithoutReplyData(string method, string path)
    {
        using var browser = new Browser();
        foreach (string? token in new[] { null, new string('A', 64) })
        {
            using var reply = await browser.SendAsync(method, path, token);
            Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
            Assert.Equal("", await reply.Content.ReadAsStringAsync(Cancellation));
        }
    }

    [Fact]
    public async Task PairingKeepsTheCodeFlowAndDisconnectRevokesOnlyThatBrowser()
    {
        using var browser = new Browser(pairingOpen: false);
        using var page = await browser.SendAsync("GET", "/");
        var html = await page.Content.ReadAsStringAsync(Cancellation);
        Assert.Contains("Connect to your Steam Deck", html);
        Assert.Contains("On Steam Deck", html);
        Assert.Contains("Filter games", html);
        Assert.Contains("Start automatically", html);
        Assert.DoesNotContain("Last played", html);
        Assert.Contains("id=\"sort-all-time\"", html);
        Assert.Contains("<option value=\"allTimeRank\">Sort: All-time</option>", html);
        Assert.DoesNotContain("INLINE_", html);
        Assert.DoesNotContain("<script src", html);
        Assert.DoesNotContain("https://", html);
        Assert.Contains("connect-src 'self'", Assert.Single(page.Headers.GetValues("Content-Security-Policy")));

        using var hidden = await browser.SendAsync("POST", "/pair", code: browser.Session.Code);
        Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
        using var requested = await browser.SendAsync("POST", "/pair/request");
        Assert.Equal(HttpStatusCode.NoContent, requested.StatusCode);
        Assert.True(browser.Session.TakePairingRequest());
        browser.Session.SetPairingOpen(true);
        string wrongCode = browser.Session.Code == "000000" ? "000001" : "000000";
        using var wrong = await browser.SendAsync("POST", "/pair", code: wrongCode);
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal("The code did not match.", (await JsonAsync(wrong)).GetProperty("error").GetString());

        string first = await browser.PairAsync();
        string second = await browser.PairAsync();
        Assert.NotEqual(first, second);
        Assert.True(browser.Session.IsPaired);
        browser.Session.SetPairingOpen(false);
        using var afterClose = await browser.SendAsync("GET", "/api/library", second);
        Assert.Equal(HttpStatusCode.OK, afterClose.StatusCode);
        using var crossOrigin = await browser.SendAsync("POST", "/api/start-automatically", second,
            """{"enabled":true}""", origin: "http://example.com");
        Assert.Equal(HttpStatusCode.Forbidden, crossOrigin.StatusCode);
        Assert.False(browser.Core.StartAddGamesAutomatically);

        using var disconnected = await browser.SendAsync("POST", "/disconnect", first);
        Assert.Equal(HttpStatusCode.NoContent, disconnected.StatusCode);
        using var revoked = await browser.SendAsync("GET", "/api/library", first);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        using var remaining = await browser.SendAsync("GET", "/api/library", second);
        Assert.Equal(HttpStatusCode.OK, remaining.StatusCode);
        Assert.True(browser.Session.IsPaired);
        using var last = await browser.SendAsync("POST", "/disconnect", second);
        Assert.False(browser.Session.IsPaired);
    }

    [Fact]
    public async Task PairedLibraryUploadsFiltersPrivateDataAndPersistsWrites()
    {
        using var browser = new Browser();
        string token = await browser.PairAsync();
        byte[] cartridge = Cartridge(1);
        var upload = "/upload?name=" + Uri.EscapeDataString("<Example>.nes");
        using var added = await browser.SendAsync("POST", upload, token, bytes: cartridge);
        var addedJson = await JsonAsync(added);
        Assert.Equal("Added", addedJson.GetProperty("result").GetString());
        string id = addedJson.GetProperty("fileSha1").GetString()!;
        using var duplicate = await browser.SendAsync("POST", upload, token, bytes: cartridge);
        Assert.Equal("Already in your library", (await JsonAsync(duplicate)).GetProperty("result").GetString());
        using var rejected = await browser.SendAsync("POST", "/upload?name=bad.nes", token, bytes: [1, 2, 3]);
        Assert.Equal("Not a supported game file", (await JsonAsync(rejected)).GetProperty("result").GetString());

        using var library = await browser.SendAsync("GET", "/api/library", token);
        var libraryJson = await JsonAsync(library);
        Assert.False(libraryJson.GetProperty("startAutomatically").GetBoolean());
        Assert.False(libraryJson.GetProperty("catalogEnabled").GetBoolean());
        Assert.False(libraryJson.TryGetProperty("device", out _));
        var row = Assert.Single(libraryJson.GetProperty("games").EnumerateArray());
        Assert.Equal("<Example>", row.GetProperty("title").GetString());
        Assert.Equal("NES", row.GetProperty("system").GetString());
        Assert.False(row.GetProperty("favorite").GetBoolean());
        Assert.False(row.GetProperty("verified").GetBoolean());
        Assert.Equal(1, row.GetProperty("releases").GetInt32());
        Assert.InRange(row.GetProperty("added").GetDateTimeOffset(), DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);

        using var game = await browser.SendAsync("GET", "/api/game?id=" + id, token);
        var gameJson = await JsonAsync(game);
        Assert.Equal("NotLookedUp", gameJson.GetProperty("catalogState").GetString());
        Assert.Equal(JsonValueKind.Null, gameJson.GetProperty("verification").ValueKind);
        var release = Assert.Single(gameJson.GetProperty("releases").EnumerateArray());
        Assert.True(release.GetProperty("isDefault").GetBoolean());
        Assert.Equal("<Example>.nes", Assert.Single(release.GetProperty("files").EnumerateArray()).GetProperty("name").GetString());
        using var unavailable = await browser.SendAsync("GET", "/api/game?id=" + new string('0', 40), token);
        Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);

        browser.Core.ShareAnonymousUsageData = true;
        using var favorite = await browser.SendAsync("POST", "/api/favorite", token,
            JsonSerializer.Serialize(new { games = new[] { id }, favorite = true }));
        Assert.Equal(HttpStatusCode.OK, favorite.StatusCode);
        Assert.True(browser.Session.TakeLibraryChange());
        Assert.False(browser.Session.TakeLibraryChange());
        using var setting = await browser.SendAsync("POST", "/api/start-automatically", token, """{"enabled":true}""");
        Assert.True((await JsonAsync(setting)).GetProperty("startAutomatically").GetBoolean());

        using var reopened = new NesCore(browser.Data);
        Assert.True(reopened.IsFavorite(Assert.Single(reopened.ListLibraryGames(LauncherDevice.SteamDeck))));
        Assert.Single(reopened.ListFavorites(reopened.ListLibraryGames(LauncherDevice.SteamDeck)));
        Assert.True(reopened.StartAddGamesAutomatically);
        Assert.True(reopened.ShareAnonymousUsageData);
        Assert.Null(reopened.CatalogConsent);

        using var unfavorite = await browser.SendAsync("POST", "/api/favorite", token,
            JsonSerializer.Serialize(new { games = new[] { id }, favorite = false }));
        Assert.Equal(HttpStatusCode.OK, unfavorite.StatusCode);
        Assert.True(browser.Session.TakeLibraryChange());
        Assert.False(reopened.IsFavorite(Assert.Single(reopened.ListLibraryGames(LauncherDevice.SteamDeck))));
        Assert.Empty(reopened.ListFavorites(reopened.ListLibraryGames(LauncherDevice.SteamDeck)));
        using var disabled = await browser.SendAsync("POST", "/api/start-automatically", token, """{"enabled":false}""");
        Assert.False((await JsonAsync(disabled)).GetProperty("startAutomatically").GetBoolean());
        Assert.False(reopened.StartAddGamesAutomatically);
    }

    [Theory]
    [InlineData("/api/favorite", """{"games":["../wrong"],"favorite":true}""")]
    [InlineData("/api/favorite", """{"games":["0000000000000000000000000000000000000000"]}""")]
    [InlineData("/api/remove", """{"files":[]}""")]
    [InlineData("/api/remove", """{"files":["../../original.nes"]}""")]
    [InlineData("/api/start-automatically", """{"enabled":"true"}""")]
    [InlineData("/api/start-automatically", """{"wrong":true}""")]
    [InlineData("/api/start-automatically", "{")]
    public async Task RejectsInvalidCommands(string path, string json)
    {
        using var browser = new Browser();
        string token = await browser.PairAsync();
        using var reply = await browser.SendAsync("POST", path, token, json);
        Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
        Assert.False(browser.Core.StartAddGamesAutomatically);
        Assert.Empty(browser.Core.ListGames());
    }

    [Fact]
    public async Task RemovesExactlyTheConfirmedFilesAndAcceptsABulkSelection()
    {
        using var browser = new Browser();
        string token = await browser.PairAsync();
        string first = browser.Import(1);
        string second = browser.Import(2);
        string third = browser.Import(3);
        string[] selected = [first, second];
        using var bulk = await browser.SendAsync("POST", "/api/remove", token,
            JsonSerializer.Serialize(new { files = selected }));
        Assert.Equal(HttpStatusCode.OK, bulk.StatusCode);
        Assert.True(browser.Session.TakeLibraryChange());
        Assert.Equal(third, Assert.Single(browser.Core.ListGames()).FileSha1);
        string finalCopy = JsonSerializer.Serialize(new { files = new[] { third } });
        using var release = await browser.SendAsync("POST", "/api/remove", token, finalCopy);
        Assert.Equal(HttpStatusCode.OK, release.StatusCode);
        Assert.Empty(browser.Core.ListGames());

        using var repeated = await browser.SendAsync("POST", "/api/remove", token, finalCopy);
        Assert.Equal(HttpStatusCode.NotFound, repeated.StatusCode);
    }

    [Fact]
    public async Task UnexpectedRequestFailureReturnsGenericJsonAndKeepsServing()
    {
        var transport = new Catalog { Failure = new InvalidOperationException("Private cartridge details") };
        using var browser = new Browser(transport: transport);
        string file = browser.Import(1);
        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        string token = await browser.PairAsync();

        using var failed = await browser.SendAsync("GET", "/api/game?id=" + file, token);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal("application/json", failed.Content.Headers.ContentType?.MediaType);
        Assert.Equal("""{"error":"The launcher could not complete that request."}""",
            await failed.Content.ReadAsStringAsync(Cancellation));
        using var next = await browser.SendAsync("POST", "/api/start-automatically", token, """{"enabled":true}""");
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.True((await JsonAsync(next)).GetProperty("startAutomatically").GetBoolean());
    }

    [Fact]
    public async Task AFailedCatalogLookupIsRetriedOnALaterRefresh()
    {
        var catalog = new Catalog { Failure = new HttpRequestException("Offline") };
        using var browser = new Browser(transport: catalog);
        string file = browser.Import(1);
        catalog.Game = new NesGamePage("example", "Catalog title", null, null, null, null, null, null,
            null, null, [CatalogRelease("USA", file)], null, null);
        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        var files = browser.Core.ListGames();

        await browser.Core.RefreshLibraryCatalogAsync(files);
        Assert.Null(Assert.Single(browser.Core.ListLibraryGames(LauncherDevice.SteamDeck)).Catalog);

        catalog.Failure = null;
        await browser.Core.RefreshLibraryCatalogAsync(files);
        var game = Assert.Single(browser.Core.ListLibraryGames(LauncherDevice.SteamDeck));
        Assert.Equal("Catalog title", game.Title);
        Assert.True(game.ShowVerifiedChip);
    }

    [Fact]
    public async Task LibraryRefreshesChangedAndMissingCoversInTheSameSession()
    {
        const string titleUrl = "https://media.arcadary.org/title.png";
        const string portraitUrl = "https://media.arcadary.org/portrait.png";
        var title = new NesCatalogPicture("nes", "title", 0, 256, 240, null, titleUrl);
        var portrait = new NesCatalogPicture("nes", "gameplay", 1, 552, 828, null, portraitUrl);
        var catalog = new Catalog();
        using var browser = new Browser(transport: catalog);
        string file = browser.Import(1);
        catalog.Game = new NesGamePage("example", "Catalog title", null, null, null, null, null, null,
            null, title, [CatalogRelease("USA", file)], [title], null);
        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        var files = browser.Core.ListGames();
        Assert.True(await browser.Core.RefreshLibraryCatalogAsync(files));
        Assert.Equal(title, Assert.Single(browser.Core.ListLibraryGames(LauncherDevice.SteamDeck)).Catalog?.LibraryPictureFor(GameSystem.Nes));
        Assert.True(File.Exists(browser.Core.GetCachedScreenshotPath(titleUrl)));
        Assert.Null(browser.Core.GetCachedScreenshotPath(portraitUrl));

        catalog.Game = catalog.Game with { CoverPicture = portrait, Pictures = [title, portrait] };
        Assert.True(await browser.Core.RefreshLibraryCatalogAsync(files));

        var refreshed = Assert.Single(browser.Core.ListLibraryGames(LauncherDevice.SteamDeck)).Catalog!;
        Assert.Equal(portrait, refreshed.LibraryPictureFor(GameSystem.Nes));
        Assert.Equal(title, refreshed.DetailsPictureFor(GameSystem.Nes));
        var portraitPath = browser.Core.GetCachedScreenshotPath(portraitUrl);
        Assert.NotNull(portraitPath);
        Assert.True(File.Exists(portraitPath));

        File.Delete(portraitPath);
        Assert.True(await browser.Core.RefreshLibraryCatalogAsync(files));
        Assert.True(File.Exists(portraitPath));
        Assert.False(await browser.Core.RefreshLibraryCatalogAsync(files));

        using var offline = new NesCore(browser.Data, transport: new Catalog { Failure = new HttpRequestException("Offline") });
        Assert.False(await offline.RefreshLibraryCatalogAsync(offline.ListGames()));
        Assert.Equal(portrait, Assert.Single(offline.ListLibraryGames(LauncherDevice.SteamDeck)).Catalog?.LibraryPictureFor(GameSystem.Nes));
        Assert.True(File.Exists(offline.GetCachedScreenshotPath(portraitUrl)));
    }

    [Fact]
    public async Task LibraryArtworkFallsBackToTheFirstScreenshotInGalleryOrder()
    {
        var first = new NesCatalogPicture("nes", "gameplay", 1, 256, 240, null, "https://media.arcadary.org/first.png");
        var later = first with { Position = 2, Url = "https://media.arcadary.org/later.png" };
        var catalog = new Catalog();
        using var browser = new Browser(transport: catalog);
        string file = browser.Import(1);
        catalog.Game = new NesGamePage("example", "Catalog title", null, null, null, null, null, null,
            null, null, [CatalogRelease("USA", file)], [later, first], null);
        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        await browser.Core.RefreshLibraryCatalogAsync(browser.Core.ListGames());

        Assert.Equal(first, Assert.Single(browser.Core.ListLibraryGames(LauncherDevice.SteamDeck)).Catalog?.LibraryPictureFor(GameSystem.Nes));
        Assert.True(File.Exists(browser.Core.GetCachedScreenshotPath(first.Url!)));
        Assert.Null(browser.Core.GetCachedScreenshotPath(later.Url!));
    }

    [Fact]
    public async Task LibraryAndGameJsonCarryTheBundledGlobalRank()
    {
        var catalog = new Catalog();
        using var browser = new Browser(transport: catalog);
        string file = browser.Import(1);
        catalog.Game = new NesGamePage("mega-man-2", "Mega Man 2", null, null, null, null, null, null,
            1988, null, [CatalogRelease("USA", file)], null, null);
        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        await browser.Core.LookupAsync(file, Cancellation);
        catalog.Failure = new HttpRequestException("Offline");
        string token = await browser.PairAsync();

        using var library = await browser.SendAsync("GET", "/api/library", token);
        var row = Assert.Single((await JsonAsync(library)).GetProperty("games").EnumerateArray());
        Assert.Equal(58, row.GetProperty("allTimeRank").GetInt32());
        Assert.Equal(2, catalog.Requests);

        using var game = await browser.SendAsync("GET", "/api/game?id=" + file, token);
        Assert.Equal(58, (await JsonAsync(game)).GetProperty("game").GetProperty("allTimeRank").GetInt32());

        await browser.Core.SetCatalogConsentAsync(false, Cancellation);
        using var privateLibrary = await browser.SendAsync("GET", "/api/library", token);
        var local = Assert.Single((await JsonAsync(privateLibrary)).GetProperty("games").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, local.GetProperty("allTimeRank").ValueKind);
    }

    [Fact]
    public async Task DropsAnEquivalentChecksumButImportsAnotherRelease()
    {
        var first = Cartridge(1);
        var alternate = Cartridge(2);
        var japan = Cartridge(3);
        var firstIdentity = NesCore.Identify(first);
        var alternateIdentity = NesCore.Identify(alternate);
        var japanIdentity = NesCore.Identify(japan);
        var catalog = new Catalog
        {
            Game = new NesGamePage("example", "Catalog title", null, null, null, null, null, null, null, null,
                [CatalogRelease("USA", firstIdentity.CatalogSha1, alternateIdentity.CatalogSha1),
                    CatalogRelease("Japan", japanIdentity.CatalogSha1)], null, null),
        };
        using var browser = new Browser(transport: catalog);
        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        string token = await browser.PairAsync();

        using var added = await browser.SendAsync("POST", "/upload?name=USA.nes", token, bytes: first);
        Assert.Equal("Added", (await JsonAsync(added)).GetProperty("result").GetString());
        using var duplicate = await browser.SendAsync("POST", "/upload?name=Alternate.nes", token, bytes: alternate);
        Assert.Equal("Already in your library", (await JsonAsync(duplicate)).GetProperty("result").GetString());
        using var other = await browser.SendAsync("POST", "/upload?name=Japan.nes", token, bytes: japan);
        Assert.Equal("Added", (await JsonAsync(other)).GetProperty("result").GetString());

        var game = Assert.Single(browser.Core.ListLibraryGames(LauncherDevice.SteamDeck));
        Assert.Equal(2, game.Releases.Count(release => release.LocalGame is not null));
        Assert.Equal(new[] { japanIdentity.FileSha1, firstIdentity.FileSha1 }, browser.Core.ListGames().Select(file => file.FileSha1));
    }

    [Fact]
    public async Task ImportsAtariHeadersOfflineAndRequiresAnExactAtariMatchForRawCartridges()
    {
        byte[] ntsc = Atari7800Tests.Cartridge();
        byte[] pal = Atari7800Tests.Cartridge(pal: true);
        byte[] raw = ntsc[128..];
        byte[] otherSystem = Cartridge(1);
        byte[] descriptor = new byte[512];
        "ProSystem\nSUPER\n"u8.CopyTo(descriptor);
        string payloadSha1 = GameChecksum.Sha1(raw);
        var catalog = new Catalog
        {
            Game = new NesGamePage("example", "Catalog title", null, null, null, null, null, null, null, null,
                [CatalogRelease("USA", payloadSha1, GameChecksum.Sha1(descriptor)) with { System = "atari7800" },
                    CatalogRelease("USA", GameChecksum.Sha1(otherSystem))], null, null),
        };
        using var browser = new Browser(transport: catalog);
        string token = await browser.PairAsync();

        Assert.Equal("Added", await Upload("NTSC.A78", ntsc));
        Assert.Equal("Added", await Upload("PAL.a78", pal));
        Assert.Equal("Already in your library", await Upload("Same.a78", ntsc));
        Assert.Equal("Not a supported game file", await Upload("Truncated.a78", ntsc[..^1]));
        Assert.Equal("Catalog lookup is required to identify an Atari .bin", await Upload("Raw.bin", raw));
        Assert.Equal(0, catalog.Requests);

        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        Assert.Equal("Added", await Upload("Raw.bin", raw));
        Assert.Equal("No Atari cartridge catalog match for this .bin", await Upload("Wrong.bin", otherSystem));
        Assert.Equal("Not a supported game file", await Upload("Descriptor.bin", descriptor));
        var a78 = browser.Core.ListGames().First(file => file.Title == "NTSC");
        var lookup = await browser.Core.LookupAsync(a78.FileSha1, Cancellation);
        Assert.NotNull(lookup);
        Assert.Equal(payloadSha1, lookup.File.Sha1);
        Assert.False(lookup.IsExactFile);

        var game = Assert.Single(browser.Core.ListLibraryGames(LauncherDevice.SteamDeck));
        Assert.Equal(3, game.Releases.Count(release => release.LocalGame is not null));
        Assert.True(Assert.Single(game.Releases, release => release.LocalGame?.Extension == ".bin").VerifiedCopy);
        Assert.All(game.Releases.Where(release => release.LocalGame?.Extension == ".a78"),
            release => Assert.False(release.VerifiedCopy));

        using var list = await browser.SendAsync("GET", "/api/library", token);
        var summary = Assert.Single((await JsonAsync(list)).GetProperty("games").EnumerateArray());
        Assert.Equal("Atari 7800", summary.GetProperty("system").GetString());
        Assert.Equal(1, summary.GetProperty("releases").GetInt32());
        Assert.Equal(3, summary.GetProperty("files").GetArrayLength());

        await browser.Core.SetCatalogConsentAsync(false, Cancellation);
        int requests = catalog.Requests;
        using var reopened = new NesCore(browser.Data, transport: new Catalog());
        var installedRaw = Assert.Single(reopened.ListGames(), file => file.Extension == ".bin");
        Assert.Equal(GameSystem.Atari7800, installedRaw.System);
        Assert.Equal("Already in your library", await Upload("Raw.bin", raw));
        Assert.Equal(requests, catalog.Requests);

        async Task<string?> Upload(string name, byte[] bytes)
        {
            using var response = await browser.SendAsync("POST", "/upload?name=" + Uri.EscapeDataString(name), token, bytes: bytes);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await JsonAsync(response)).GetProperty("result").GetString();
        }
    }

    [Fact]
    public async Task RawAtariImportDistinguishesAnUnavailableCatalogFromAMissingMatch()
    {
        var catalog = new Catalog();
        using var browser = new Browser(transport: catalog);
        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        string token = await browser.PairAsync();
        byte[] raw = Atari7800Tests.Cartridge()[128..];

        using var missing = await browser.SendAsync("POST", "/upload?name=Raw.bin", token, bytes: raw);
        Assert.Equal("No Atari cartridge catalog match for this .bin", (await JsonAsync(missing)).GetProperty("result").GetString());

        catalog.Failure = new HttpRequestException("Offline");
        using var unavailable = await browser.SendAsync("POST", "/upload?name=Raw.bin", token, bytes: raw);
        Assert.Equal("Atari catalog lookup failed. Try adding this .bin again.",
            (await JsonAsync(unavailable)).GetProperty("result").GetString());
        Assert.Empty(browser.Core.ListGames());
    }

    [Fact]
    public async Task ImportsAtari2600OfflineAndStoresOnlyIdentifiedRaw2600FilesAsA26()
    {
        byte[] ntsc = Atari2600Tests.Cartridge();
        byte[] pal = Atari2600Tests.Cartridge(pal: true);
        string palSha1 = GameChecksum.Sha1(pal);
        byte[] atari7800 = Atari7800Tests.Cartridge()[128..];
        string atari7800Sha1 = GameChecksum.Sha1(atari7800);
        var catalog = new Catalog
        {
            Game = new NesGamePage("example", "Catalog title", null, null, null, null, null, null, null, null,
                [CatalogRelease("Europe", palSha1) with { System = "atari2600" },
                    CatalogRelease("USA", atari7800Sha1) with { System = "atari7800" }], null, null),
        };
        using var browser = new Browser(transport: catalog);
        string token = await browser.PairAsync();

        Assert.Equal("Added", await Upload("Uncatalogued.A26", ntsc));
        Assert.Equal("Catalog lookup is required to identify an Atari .bin", await Upload("Unknown.bin", pal));
        Assert.Equal("Not a supported game file", await Upload("Other.a26", Atari7800Tests.Cartridge()));
        Assert.Equal(0, catalog.Requests);

        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        Assert.Equal("Added", await Upload("PAL.bin", pal));
        Assert.Equal("Added", await Upload("Other.bin", atari7800));
        Assert.Equal("Already in your library", await Upload("Same.a26", pal));
        Assert.Equal("Already in your library", await Upload("Mistyped.a26", atari7800));
        Assert.Equal("atari2600", (await browser.Core.LookupAsync(palSha1, Cancellation))?.File.System);

        await browser.Core.SetCatalogConsentAsync(false, Cancellation);
        int requests = catalog.Requests;
        Assert.Equal("Already in your library", await Upload("Still.bin", pal));
        Assert.Equal("Already in your library", await Upload("Still7800.bin", atari7800));
        Assert.Equal(requests, catalog.Requests);

        using var reopened = new NesCore(browser.Data, transport: new Catalog());
        var files = reopened.ListGames();
        Assert.Equal(3, files.Count);
        Assert.Equal(".a26", Assert.Single(files, file => file.FileSha1 == palSha1).Extension);
        Assert.Equal(".bin", Assert.Single(files, file => file.FileSha1 == atari7800Sha1).Extension);
        Assert.Equal(pal, File.ReadAllBytes(Path.Combine(browser.Data, "library", palSha1 + ".a26")));

        async Task<string?> Upload(string name, byte[] bytes)
        {
            using var response = await browser.SendAsync("POST", "/upload?name=" + Uri.EscapeDataString(name), token, bytes: bytes);
            return (await JsonAsync(response)).GetProperty("result").GetString();
        }
    }

    [Fact]
    public async Task AddsSnesOfflineAndMatchesTheHeaderlessCatalogEntryAfterOptIn()
    {
        byte[] rom = SnesTests.Cartridge();
        byte[] headered = new byte[512 + rom.Length];
        rom.CopyTo(headered, 512);
        string checksum = GameChecksum.Sha1(rom);
        var catalog = new Catalog
        {
            Game = new NesGamePage("example", "SNES catalog title", null, null, null, null, null, null, null, null,
                [CatalogRelease("USA", checksum) with { System = "snes" }], null, null),
        };
        using var browser = new Browser(transport: catalog);
        string token = await browser.PairAsync();

        using var upload = await browser.SendAsync("POST", "/upload?name=Game.SMC", token, bytes: headered);
        var result = await JsonAsync(upload);
        Assert.Equal("Added", result.GetProperty("result").GetString());
        string fileSha1 = result.GetProperty("fileSha1").GetString()!;
        Assert.Equal(0, catalog.Requests);

        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        var match = await browser.Core.LookupAsync(fileSha1, Cancellation);
        Assert.Equal(checksum, match?.File.Sha1);
        Assert.Equal("snes", match?.File.System);

        using var list = await browser.SendAsync("GET", "/api/library", token);
        var game = Assert.Single((await JsonAsync(list)).GetProperty("games").EnumerateArray());
        Assert.Equal("SNES catalog title", game.GetProperty("title").GetString());
        Assert.Equal("SNES", Assert.Single(game.GetProperty("systems").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task AddsSingleAmigaAdfOfflineAndMatchesTheWholeDiskAfterOptIn()
    {
        byte[] image = new byte[880 * 1024];
        image[0] = 0x41;
        string sha1 = GameChecksum.Sha1(image);
        var catalog = new Catalog
        {
            Game = new NesGamePage("example", "Amiga catalog title", null, null, null, null, null, null, null, null,
                [CatalogRelease("Europe", sha1) with { System = "amiga" }], null, null),
        };
        using var browser = new Browser(transport: catalog);
        string token = await browser.PairAsync();

        using var upload = await browser.SendAsync("POST", "/upload?name=Game.ADF", token, bytes: image);
        var result = await JsonAsync(upload);
        Assert.Equal("Added", result.GetProperty("result").GetString());
        Assert.Equal(sha1, result.GetProperty("fileSha1").GetString());
        Assert.Equal(GameSystem.Amiga, Assert.Single(browser.Core.ListGames()).System);
        Assert.Equal(image, File.ReadAllBytes(Path.Combine(browser.Data, "library", sha1 + ".adf")));

        using var truncated = await browser.SendAsync("POST", "/upload?name=Truncated.adf", token, bytes: image[..^512]);
        Assert.Contains("880 KiB", (await JsonAsync(truncated)).GetProperty("result").GetString());
        Assert.Equal(0, catalog.Requests);

        var missingFirmware = Assert.Throws<AmigaFirmwareException>(
            () => browser.Core.Open("puae_libretro", sha1));
        Assert.Contains("ROM is missing", missingFirmware.Message);
        Assert.Contains("Add games", missingFirmware.Message);

        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        var match = await browser.Core.LookupAsync(sha1, Cancellation);
        Assert.Equal(sha1, match?.File.Sha1);
        Assert.Equal("amiga", match?.File.System);
    }

    [Fact]
    public async Task AddsNintendo64CartridgesAboveTheLegacyUploadLimit()
    {
        using var browser = new Browser();
        string token = await browser.PairAsync();
        var image = new byte[16 * 1024 * 1024 + 4];
        N64Tests.Cartridge().CopyTo(image, 0);

        using var upload = await browser.SendAsync("POST", "/upload?name=Game.Z64", token, bytes: image);
        Assert.Equal("Added", (await JsonAsync(upload)).GetProperty("result").GetString());
        var game = Assert.Single(browser.Core.ListGames());
        Assert.Equal(GameSystem.N64, game.System);
        Assert.Equal(GameChecksum.Sha1(image), game.FileSha1);
    }

    [Fact]
    public async Task KeepsAnUploadedCartridgeZipAndRecognizesTheSameRawRom()
    {
        using var browser = new Browser();
        string token = await browser.PairAsync();
        byte[] canonical = N64Tests.Cartridge();
        byte[] image = new byte[canonical.Length];
        for (int i = 0; i < image.Length; i++)
            image[i] = canonical[i ^ 1];
        byte[] archive = CartridgeZip(("Family/Example.V64", image));
        using var added = await browser.SendAsync("POST", "/upload?name=Game.ZIP", token, bytes: archive);
        Assert.Equal("Added", (await JsonAsync(added)).GetProperty("result").GetString());
        var game = Assert.Single(browser.Core.ListGames());
        Assert.Equal(GameSystem.N64, game.System);
        Assert.Equal("Example", game.Title);
        Assert.Equal(GameChecksum.Sha1(image), game.FileSha1);
        Assert.Equal(archive, File.ReadAllBytes(Path.Combine(browser.Data, "library", game.FileSha1 + ".v64.zip")));
        Assert.Equal(GameChecksum.Sha1(canonical),
            File.ReadAllText(Path.Combine(browser.Data, "library", game.FileSha1 + ".catalog-sha1")));
        var diskUsage = Assert.Single(browser.Core.GetDiskUsage().GameFiles);
        Assert.Equal(GameSystem.N64, diskUsage.System);
        Assert.Equal(archive.Length, diskUsage.Bytes);
        Assert.Equal(archive.Length, browser.Core.LibraryFileSize(game));

        using var duplicate = await browser.SendAsync("POST", "/upload?name=Example.v64", token, bytes: image);
        Assert.Equal("Already in your library", (await JsonAsync(duplicate)).GetProperty("result").GetString());
        Assert.Single(browser.Core.ListGames());
        Assert.True(browser.Core.RemoveLibraryFile(game.FileSha1));
        Assert.Empty(browser.Core.ListGames());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OptimizesLooseAndZippedCartridgesWhenEnabled(bool zipped)
    {
        using var browser = new Browser();
        Assert.SkipUnless(browser.Core.CanCompressGameFiles, "libzstd is required for Zstandard tests.");
        Assert.False(browser.Core.CompressGameFiles);
        browser.Core.CompressGameFiles = true;
        string token = await browser.PairAsync();
        byte[] image = Cartridge(1);
        using var packed = new MemoryStream();
        using (var zip = new ZipArchive(packed, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("Example.nes", CompressionLevel.NoCompression).Open())
            entry.Write(image);

        using var added = await browser.SendAsync("POST", zipped ? "/upload?name=Example.zip" : "/upload?name=Example.nes",
            token, bytes: zipped ? packed.ToArray() : image);
        Assert.Equal("Added", (await JsonAsync(added)).GetProperty("result").GetString());
        var game = Assert.Single(browser.Core.ListGames());
        Assert.Equal("Example", game.Title);
        Assert.Equal(GameChecksum.Sha1(image), game.FileSha1);
        Assert.Equal(".nes.zst", game.Extension);
        string file = Path.Combine(browser.Data, "library", game.FileSha1 + game.Extension);
        Assert.Equal(image, CartridgeCompression.Decompress(File.ReadAllBytes(file), image.Length));
        Assert.Equal(new FileInfo(file).Length, Assert.Single(browser.Core.GetDiskUsage().GameFiles).Bytes);

        browser.Core.CompressGameFiles = false;
        using var duplicate = await browser.SendAsync("POST", "/upload?name=Example.nes", token, bytes: image);
        Assert.Equal("Already in your library", (await JsonAsync(duplicate)).GetProperty("result").GetString());
        Assert.Equal(game.FileSha1, Assert.Single(browser.Core.ListGames()).FileSha1);
    }

    [Fact]
    public async Task RejectsZipCollectionsAndDiscsWithoutInstallingAnything()
    {
        using var browser = new Browser();
        string token = await browser.PairAsync();
        byte[] collection = CartridgeZip(("First.nes", Cartridge(1)), ("Second.nes", Cartridge(2)));
        byte[] disc = CartridgeZip(("Disc.chd", PlayStationTests.DiscImage()));
        foreach (byte[] bytes in new[] { collection, disc })
        {
            using var rejected = await browser.SendAsync("POST", "/upload?name=Game.zip", token, bytes: bytes);
            Assert.Equal("Use a ZIP with one supported game or a known arcade set.",
                (await JsonAsync(rejected)).GetProperty("result").GetString());
        }
        Assert.Empty(browser.Core.ListGames());
    }

    private static void KnowSet(string? driver, params byte[][] chips) =>
        ArcadeChipIndex.Sets.Value[ArcadeChipIndex.Signature(chips.Select(chip => GameChecksum.Sha1(chip)))] = driver;

    [Fact]
    public void OfflineIndexMatchesACompleteSetRegardlessOfOrder()
    {
        const string first = "5e1189227f26563fd3e5372121ea5c915620f892";
        const string second = "d8577985fc8ed4e74f74c68b7c00c4855b7c3270";
        Assert.True(ArcadeChipIndex.TryMatch([second, first], out string? driver));
        Assert.Equal("atetris", driver);
        Assert.False(ArcadeChipIndex.TryMatch([first], out _));
    }

    [Theory]
    [InlineData("game.6e", "game.6f")]
    [InlineData("sound.u12", "video.ic12")]
    [InlineData("a.12", "no-suffix")]
    [InlineData("main.rom", "sub.bin")]
    public async Task AKnownArcadeSetIsAddedWhateverItsChipsAreCalled(string first, string second)
    {
        KnowSet("example", [10, 1], [10, 2]);
        using var browser = new Browser();
        string token = await browser.PairAsync();
        byte[] zip = CartridgeZip((first, [10, 1]), (second, [10, 2]), ("__MACOSX/._x", [9]), ("readme.txt", [8]));
        using var added = await browser.SendAsync("POST", "/upload?name=Some%20Game%20(set%201).zip", token, bytes: zip);
        Assert.Equal(GameChecksum.Sha1(zip), (await JsonAsync(added)).GetProperty("fileSha1").GetString());
        var file = Assert.Single(browser.Core.ListGames());
        Assert.Equal((GameSystem.Arcade, "example"), (file.System, file.Title));
    }

    [Fact]
    public async Task ASetSharedByDriversNeedsItsMameName()
    {
        KnowSet(null, [11, 1], [11, 2]);
        using var browser = new Browser();
        string token = await browser.PairAsync();
        byte[] zip = CartridgeZip(("a.1", [11, 1]), ("b.2", [11, 2]));
        using var unnamed = await browser.SendAsync("POST", "/upload?name=Some%20Game.zip", token, bytes: zip);
        Assert.Contains("Name the ZIP after its MAME set", (await JsonAsync(unnamed)).GetProperty("result").GetString());
        Assert.Empty(browser.Core.ListGames());
        using var named = await browser.SendAsync("POST", "/upload?name=example2.zip", token, bytes: zip);
        Assert.Equal("Added", (await JsonAsync(named)).GetProperty("result").GetString());
        Assert.Equal("example2", Assert.Single(browser.Core.ListGames()).Title);
    }

    [Theory]
    [InlineData("a.bin", "b.bin", "a known arcade set")]
    [InlineData("epr-12169.b1", "epr-12200.b2", "a known arcade set")]
    [InlineData("a.mp3", "b.mp3", "a known arcade set")]
    [InlineData("Kick.rom", "rom.key", "Kickstart ROM")]
    public async Task AZipNothingRecognizesIsRefused(string first, string second, string reason)
    {
        using var browser = new Browser();
        string token = await browser.PairAsync();
        byte[] zip = CartridgeZip((first, [12, 1]), (second, [12, 2]));
        using var refused = await browser.SendAsync("POST", "/upload?name=example.zip", token, bytes: zip);
        var reply = await JsonAsync(refused);
        Assert.Contains(reason, (reply.TryGetProperty("error", out var error) ? error : reply.GetProperty("result")).GetString());
        Assert.Empty(browser.Core.ListGames());
    }

    [Fact]
    public async Task AGameForAnotherSystemIsNeverAddedAsArcade()
    {
        byte[] cartridge = Cartridge(7);
        KnowSet("example", cartridge);
        using var browser = new Browser();
        string token = await browser.PairAsync();
        byte[] zip = CartridgeZip(("Game.nes", cartridge), ("__MACOSX/._Game.nes", [1, 2]));
        using var added = await browser.SendAsync("POST", "/upload?name=Game.zip", token, bytes: zip);
        Assert.Equal("Added", (await JsonAsync(added)).GetProperty("result").GetString());
        Assert.Equal(GameSystem.Nes, Assert.Single(browser.Core.ListGames()).System);
    }

    [Fact]
    public async Task ArcadeImportsKeepTheFullZipAndUseTheExactCatalogShortnameOffline()
    {
        byte[] zip = CartridgeZip(("a.bin", [1, 2]), ("clone/b.bin", [3, 4]));
        string sha1 = GameChecksum.Sha1(zip);
        byte[] repack = CartridgeZip(("clone/b.bin", [3, 4]), ("a.bin", [1, 2]));
        var catalog = new Catalog
        {
            Game = new NesGamePage("example", "Example Arcade Game", null, null, null, null, null, null, null, null,
                [CatalogRelease("World", sha1, GameChecksum.Sha1(repack)) with { System = "arcade", MameShortname = "example" }], null, null),
        };
        using var browser = new Browser(transport: catalog);
        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        string token = await browser.PairAsync();
        using var added = await browser.SendAsync("POST", "/upload?name=Example%20Game.zip", token, bytes: zip);
        Assert.Equal(sha1, (await JsonAsync(added)).GetProperty("fileSha1").GetString());
        var file = Assert.Single(browser.Core.ListGames());
        Assert.Equal(GameSystem.Arcade, file.System);
        Assert.Equal(zip, File.ReadAllBytes(Path.Combine(browser.Data, "library", sha1 + ".arcade.zip")));
        Assert.Equal("example", browser.Core.GetCachedGame(sha1)?.MatchedRelease?.MameShortname);

        using var equivalent = await browser.SendAsync("POST", "/upload?name=Repack.zip", token, bytes: repack);
        Assert.Equal("Already in your library", (await JsonAsync(equivalent)).GetProperty("result").GetString());
        Assert.Single(browser.Core.ListGames());

        await browser.Core.SetCatalogConsentAsync(false, Cancellation);
        Assert.Equal("example", Assert.Single(browser.Core.ListGames()).Title);
        using var duplicate = await browser.SendAsync("POST", "/upload?name=example.zip", token, bytes: zip);
        Assert.Equal("Already in your library", (await JsonAsync(duplicate)).GetProperty("result").GetString());
        Assert.True(browser.Core.RemoveLibraryFile(sha1));
        Assert.Empty(Directory.GetFiles(Path.Combine(browser.Data, "library")));
    }

    [Fact]
    public async Task AWrongArcadeShortnameIsCorrectedByTheFilenameOrTheCatalog()
    {
        KnowSet(null, [13, 1], [13, 2]);
        byte[] zip = CartridgeZip(("a.bin", [13, 1]), ("b.bin", [13, 2]));
        string sha1 = GameChecksum.Sha1(zip);
        var catalog = new Catalog
        {
            Game = new NesGamePage("example", "Example Arcade Game", null, null, null, null, null, null, null, null,
                [CatalogRelease("World", sha1) with { System = "arcade", MameShortname = "example" }], null, null),
        };
        using var browser = new Browser(transport: catalog);
        var core = browser.Core;
        string SavedName() => Assert.Single(core.ListGames()).Title;
        async Task<GameImportStatus> AddAsync(string name)
        {
            using var content = new MemoryStream();
            content.Write(zip);
            return (await core.TryImportArcadeForBrowserAsync(content, name, Cancellation))!.Status;
        }

        Assert.Equal(GameImportStatus.Added, await AddAsync("wrong.zip"));
        Assert.Equal(GameImportStatus.AlreadyInLibrary, await AddAsync("renamed.zip"));
        Assert.Equal("renamed", SavedName());
        Assert.Equal(GameImportStatus.AlreadyInLibrary, await AddAsync("Not a set name.zip"));
        Assert.Equal("renamed", SavedName());

        await core.SetCatalogConsentAsync(true, Cancellation);
        var identity = new NesIdentity(sha1, sha1) { System = GameSystem.Arcade };
        Assert.NotNull(await core.LookupAsync(identity, Cancellation));
        string staged = core.StageArcadeZip(Path.Combine(browser.Data, "library", sha1 + ".arcade.zip"), identity,
            Path.Combine(browser.Data, "cache", "staged"));
        Assert.Equal("example.zip", Path.GetFileName(staged));
        await core.SetCatalogConsentAsync(false, Cancellation);
        Assert.Equal("example", SavedName());
        Assert.Equal(GameImportStatus.AlreadyInLibrary, await AddAsync("wrong.zip"));
        Assert.Equal("example", SavedName());
    }

    // Registered before any upload, because the importer reads the list of shared chips once.
    private static readonly byte[] SoundChip = [15, 1, 1], InputChip = [15, 2, 2, 2];
    static LanGameImportSessionTests() => ArcadeParts.Needs.Value["sharing"] =
    [
        new("sound51", "51.bin", SoundChip.Length, GameChecksum.Sha1(SoundChip)),
        new("input54", "54.bin", InputChip.Length, GameChecksum.Sha1(InputChip)),
    ];

    [Fact]
    public void SharedChipsComeFromMameDevicesAndTheDefaultBios()
    {
        string[] Names(string driver) => [.. ArcadeParts.Needs.Value[driver].Select(chip => $"{chip.Zip}/{chip.Name}")];
        Assert.Equal(["namco51/51xx.bin", "namco54/54xx.bin"], Names("galagamw"));
        Assert.Equal(["neogeo/000-lo.lo", "neogeo/sfix.sfix", "neogeo/sm1.sm1", "neogeo/sp-s2.sp1"], Names("mslug"));
        Assert.False(ArcadeParts.Needs.Value.ContainsKey("pacman"));
    }

    [Fact]
    public async Task SharedArcadeChipsAreStoredOnceAndGivenToTheGamesThatNeedThem()
    {
        KnowSet("sharing", [15, 8], [15, 9]);
        using var browser = new Browser();
        string token = await browser.PairAsync();
        async Task<string?> UploadAsync(string name, byte[] zip)
        {
            using var reply = await browser.SendAsync("POST", "/upload?name=" + name, token, bytes: zip);
            return (await JsonAsync(reply)).GetProperty("result").GetString();
        }
        byte[] game = CartridgeZip(("a.bin", [15, 8]), ("b.bin", [15, 9]));
        string sha1 = GameChecksum.Sha1(game), library = Path.Combine(browser.Data, "library", sha1 + ".arcade.zip");
        string Stage(string folder) => browser.Core.StageArcadeZip(library, new NesIdentity(sha1, sha1) { System = GameSystem.Arcade },
            Path.Combine(browser.Data, "cache", folder));

        Assert.Equal("Added. This game also needs sound51.zip and input54.zip. Add them in Add games.", await UploadAsync("sharing.zip", game));
        Assert.Equal("This game also needs sound51.zip and input54.zip. Add them in Add games.",
            Assert.Throws<ArcadePartsException>(() => Stage("none")).Message);

        // A single small .bin must not be taken for a cartridge.
        Assert.Equal("Installed shared arcade chips: sound51.zip", await UploadAsync("sound51.zip", CartridgeZip(("51.bin", SoundChip))));
        // Other versions in the same ZIP are ignored, and so is the name of the chip.
        Assert.Equal("Installed shared arcade chips: input54.zip",
            await UploadAsync("input.zip", CartridgeZip(("renamed.ic1", InputChip), ("other.ic1", [15, 3, 3, 3]))));
        Assert.Equal("Already in your library", await UploadAsync("sharing.zip", game));
        Assert.Single(browser.Core.ListGames());

        string staged = Stage("both"), folder = Path.GetDirectoryName(staged)!;
        Assert.Equal(game, File.ReadAllBytes(staged));
        Assert.Equal(SoundChip, File.ReadAllBytes(Path.Combine(folder, "sound51", "51.bin")));
        Assert.Equal(InputChip, File.ReadAllBytes(Path.Combine(folder, "input54", "54.bin")));

        string stored = Directory.GetFiles(Path.Combine(browser.Data, "saves", "mame", "system")).Single(path => path.Contains(GameChecksum.Sha1(SoundChip)));
        File.WriteAllBytes(stored, [0]);
        Assert.Contains("Add sound51.zip again", Assert.Throws<ArcadePartsException>(() => Stage("damaged")).Message);
        await UploadAsync("sound51.zip", CartridgeZip(("51.bin", SoundChip)));
        Stage("repaired");
    }

    [Fact]
    public async Task AGameZipWithItsOwnSharedChipsNeedsNoOtherFile()
    {
        KnowSet("sharing", [15, 8], [15, 9], SoundChip, InputChip);
        using var browser = new Browser();
        string token = await browser.PairAsync();
        byte[] zip = CartridgeZip(("a.bin", [15, 8]), ("b.bin", [15, 9]), ("51.bin", SoundChip), ("54.bin", InputChip));
        using var added = await browser.SendAsync("POST", "/upload?name=sharing.zip", token, bytes: zip);
        Assert.Equal("Added", (await JsonAsync(added)).GetProperty("result").GetString());
        string sha1 = GameChecksum.Sha1(zip);
        browser.Core.StageArcadeZip(Path.Combine(browser.Data, "library", sha1 + ".arcade.zip"),
            new NesIdentity(sha1, sha1) { System = GameSystem.Arcade }, Path.Combine(browser.Data, "cache", "own"));
    }

    [Fact]
    public async Task ArcadeImportsRejectUnsafeArchiveEntriesWithoutInstallingFiles()
    {
        using var browser = new Browser();
        string token = await browser.PairAsync();
        KnowSet("example", [14, 1], [14, 2]);
        byte[] zip = CartridgeZip(("ok/../wrong.bin", [14, 9]), ("a.bin", [14, 1]), ("b.bin", [14, 2]));
        using var rejected = await browser.SendAsync("POST", "/upload?name=example.zip", token, bytes: zip);
        Assert.Equal("The Arcade ZIP contains an invalid entry.",
            (await JsonAsync(rejected)).GetProperty("result").GetString());
        Assert.Empty(browser.Core.ListGames());
    }

    internal static byte[] CartridgeZip(params (string Name, byte[] Bytes)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in files)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                entry.Write(bytes);
            }
        }
        return buffer.ToArray();
    }

    [Fact]
    public async Task UploadedGameBoyAndColorCartridgesShareTheLibrarySystemViewAndFilter()
    {
        byte[] gameBoy = GameBoyTests.Cartridge();
        byte[] gameBoyColor = GameBoyTests.Cartridge(0xc0);
        string gbSha1 = GameChecksum.Sha1(gameBoy), gbcSha1 = GameChecksum.Sha1(gameBoyColor);
        var catalog = new Catalog
        {
            Game = new NesGamePage("sample", "Sample", null, null, null, null, null, null, null, null,
                [CatalogRelease("USA", gbSha1) with { System = "gb" },
                    CatalogRelease("USA", gbcSha1) with { System = "gbc" }], null, null),
        };
        using var browser = new Browser(transport: catalog);
        using var page = await browser.SendAsync("GET", "/");
        var html = await page.Content.ReadAsStringAsync(Cancellation);
        Assert.Contains("data-view=\"gb\">Game Boy <span id=\"gb-count\">", html);
        Assert.Contains("<option value=\"Game Boy\">System: Game Boy</option>", html);
        Assert.Contains("gb: 'Game Boy'", html);

        string token = await browser.PairAsync();
        using var upload = await browser.SendAsync("POST", "/upload?name=Sample.GB", token, bytes: gameBoy);
        Assert.Equal("Added", (await JsonAsync(upload)).GetProperty("result").GetString());
        using var color = await browser.SendAsync("POST", "/upload?name=Color.GBC", token, bytes: gameBoyColor);
        Assert.Equal("Added", (await JsonAsync(color)).GetProperty("result").GetString());

        using var library = await browser.SendAsync("GET", "/api/library", token);
        var games = (await JsonAsync(library)).GetProperty("games");
        Assert.Equal(2, games.GetArrayLength());
        Assert.All(games.EnumerateArray(), game =>
            Assert.Equal("Game Boy", Assert.Single(game.GetProperty("systems").EnumerateArray()).GetString()));
        var usage = Assert.Single(browser.Core.GetDiskUsage().GameFiles);
        Assert.Equal(GameSystem.GameBoy, usage.System);
        Assert.Equal(2, usage.GameFileCount);

        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        Assert.Equal("gb", (await browser.Core.LookupAsync(gbSha1, Cancellation))?.File.System);
        Assert.Equal("gbc", (await browser.Core.LookupAsync(gbcSha1, Cancellation))?.File.System);
        var grouped = Assert.Single(browser.Core.ListLibraryGames(LauncherDevice.SteamDeck));
        Assert.Equal("sample", grouped.GameId);
        Assert.Equal(new[] { "Game Boy", "Game Boy Color" }, grouped.Releases.Select(release => release.SystemLabel).Order());
    }

    [Theory]
    [InlineData("Firmware.rom", 262144, "Kickstart ROM")]
    [InlineData("kick34005.A500", 9, "Kickstart ROM")]
    [InlineData("kick40068.A1200", 524288, "Kickstart ROM")]
    [InlineData("Firmware.rom.gz", 100, "GZip")]
    public async Task RejectsWrongAmigaFirmwareWithoutAddingAGame(string name, int size, string message)
    {
        using var browser = new Browser();
        string token = await browser.PairAsync();

        using var upload = await browser.SendAsync("POST", "/upload?name=" + name, token, bytes: new byte[size]);

        Assert.Equal(HttpStatusCode.BadRequest, upload.StatusCode);
        Assert.Contains(message, (await JsonAsync(upload)).GetProperty("error").GetString());
        Assert.Empty(browser.Core.ListGames());
        Assert.False(File.Exists(Path.Combine(browser.Data, "saves", "puae", "system", "kick34005.A500")));
    }

    [Theory]
    [InlineData("MyKickstart.rom")]
    [InlineData("MyKickstart.bin")]
    [InlineData("MyKickstart.rom.gz")]
    [InlineData("MyKickstarts.zip")]
    public async Task InstallsAmigaFirmwareOutsideTheGameLibrary(string name)
    {
        string? path = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART13");
        Assert.SkipUnless(File.Exists(path), "Set ARCADARY_TEST_KICKSTART13 to a local A500 ROM.");
        using var browser = new Browser();
        string token = await browser.PairAsync();
        byte[] image = File.ReadAllBytes(path!);

        byte[] body = name switch
        {
            "MyKickstart.rom.gz" => Gzip(image),
            "MyKickstarts.zip" => CartridgeZip(("model/custom.rom", image), ("duplicate.a500", image),
                ("README.txt", "Kickstart collection"u8.ToArray())),
            _ => image,
        };
        using var upload = await browser.SendAsync("POST", "/upload?name=" + name, token, bytes: body);

        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        Assert.True((await JsonAsync(upload)).GetProperty("firmwareInstalled").GetBoolean());
        Assert.Empty(browser.Core.ListGames());
        Assert.Equal(image, File.ReadAllBytes(Path.Combine(browser.Data, "saves", "puae", "system", "kick34005.A500")));
    }

    [Fact]
    public async Task SortsDifferentKickstartsInOneZipIntoSeparateFirmwareSlots()
    {
        string? a500Path = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART13");
        string? a1200Path = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART31_A1200");
        Assert.SkipUnless(File.Exists(a500Path) && File.Exists(a1200Path), "Set the local A500 and A1200 Kickstart ROM paths.");
        using var browser = new Browser();
        string token = await browser.PairAsync();
        byte[] a500 = File.ReadAllBytes(a500Path!);
        byte[] a1200 = File.ReadAllBytes(a1200Path!);
        byte[] archive = CartridgeZip(("A500.rom", a500), ("renamed.bin", a1200));
        using var upload = await browser.SendAsync("POST", "/upload?name=TwoROMs.zip", token, bytes: archive);

        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        Assert.True((await JsonAsync(upload)).GetProperty("firmwareInstalled").GetBoolean());
        string firmware = Path.Combine(browser.Data, "saves", "puae", "system");
        Assert.Equal(a500, File.ReadAllBytes(Path.Combine(firmware, "kick34005.A500")));
        Assert.Equal(a1200, File.ReadAllBytes(Path.Combine(firmware, "kick40068.A1200")));
        Assert.Empty(browser.Core.ListGames());
    }

    [Fact]
    public async Task RejectsMixedAmigaFirmwareAndGameZipWithoutInstallingEither()
    {
        string? path = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART13");
        Assert.SkipUnless(File.Exists(path), "Set ARCADARY_TEST_KICKSTART13 to a local A500 ROM.");
        using var browser = new Browser();
        string token = await browser.PairAsync();
        byte[] archive = CartridgeZip(("Kickstart.rom", File.ReadAllBytes(path!)), ("Game.adf", new byte[880 * 1024]));
        using var upload = await browser.SendAsync("POST", "/upload?name=Mixed.zip", token, bytes: archive);

        Assert.Equal(HttpStatusCode.BadRequest, upload.StatusCode);
        Assert.Contains("separate ZIPs", (await JsonAsync(upload)).GetProperty("error").GetString());
        Assert.Empty(browser.Core.ListGames());
        Assert.False(File.Exists(Path.Combine(browser.Data, "saves", "puae", "system", "kick34005.A500")));
    }

    private static byte[] Gzip(byte[] bytes)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionMode.Compress, leaveOpen: true))
            gzip.Write(bytes);
        return buffer.ToArray();
    }

    [Theory]
    [InlineData(GameSystem.PlayStation, "ps1", "PlayStation")]
    [InlineData(GameSystem.Dreamcast, "dreamcast", "Dreamcast")]
    public async Task AddsOneSelfContainedDiscAndMatchesItsExactFile(GameSystem system, string systemKey, string label)
    {
        byte[] image = PlayStationTests.DiscImage();
        if (system == GameSystem.Dreamcast)
            "CHGD"u8.CopyTo(image.AsSpan((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(image.AsSpan(48))));
        string checksum = GameChecksum.Sha1(image);
        var catalog = new Catalog
        {
            Game = new NesGamePage("disc-game", "Disc catalog title", null, null, null, null, null, null, null, null,
                [CatalogRelease("USA", checksum) with { System = systemKey }], null, null),
        };
        using var browser = new Browser(transport: catalog);
        string token = await browser.PairAsync();

        using var upload = await browser.SendAsync("POST", "/upload?name=Sample.CHD", token, bytes: image);
        Assert.Equal("Added", (await JsonAsync(upload)).GetProperty("result").GetString());
        var game = Assert.Single(browser.Core.ListGames());
        Assert.Equal(system, game.System);
        Assert.Equal(checksum, game.FileSha1);
        var usage = Assert.Single(browser.Core.GetDiskUsage().GameFiles);
        Assert.Equal(image.Length, usage.Bytes);
        Assert.Equal(0, catalog.Requests);

        using var duplicate = await browser.SendAsync("POST", "/upload?name=Another.chd", token, bytes: image);
        Assert.Equal("Already in your library", (await JsonAsync(duplicate)).GetProperty("result").GetString());
        Assert.Single(browser.Core.ListGames());

        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        var match = await browser.Core.LookupAsync(checksum, Cancellation);
        Assert.Equal(checksum, match?.File.Sha1);
        Assert.Equal(systemKey, match?.File.System);
        using var library = await browser.SendAsync("GET", "/api/library", token);
        var listed = Assert.Single((await JsonAsync(library)).GetProperty("games").EnumerateArray());
        Assert.Equal(label, Assert.Single(listed.GetProperty("systems").EnumerateArray()).GetString());
        Assert.True(browser.Core.RemoveLibraryFile(checksum));
        Assert.Empty(browser.Core.ListGames());
    }

    [Fact]
    public async Task AddsNewCartridgeWhenCatalogLookupFails()
    {
        var catalog = new Catalog();
        using var browser = new Browser(transport: catalog);
        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        browser.Import(1);
        string token = await browser.PairAsync();
        int requestsBeforeUpload = catalog.Requests;
        catalog.Failure = new HttpRequestException("Offline");

        byte[] cartridge = Cartridge(2);
        string expectedFile = NesCore.Identify(cartridge).FileSha1;
        using var added = await browser.SendAsync("POST", "/upload?name=Offline.nes", token, bytes: cartridge);

        Assert.True(catalog.Requests > requestsBeforeUpload);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var result = await JsonAsync(added);
        Assert.Equal("Added", result.GetProperty("result").GetString());
        Assert.Equal(expectedFile, result.GetProperty("fileSha1").GetString());
        Assert.Contains(browser.Core.ListGames(), file => file.FileSha1 == expectedFile);
    }

    [Fact]
    public async Task GroupsCatalogReleasesAndProjectsOnlyTheHostResult()
    {
        var catalog = new Catalog();
        using var browser = new Browser(transport: catalog);
        string first = browser.Import(1);
        string second = browser.Import(2);
        string third = browser.Import(3);
        const string cover = "https://media.arcadary.org/test.png";
        var picture = new NesCatalogPicture("nes", "title", 1, 256, 224, null, cover);
        catalog.Game = new NesGamePage("example", "Catalog title", "Developer", null, 2,
            "About the game.", null, null, 1985, picture,
            [CatalogRelease("USA", first, second), CatalogRelease("Japan", third)], [picture], null);
        // Star one copy while the player still sees it as a local game.
        browser.Core.SetFavorite(NesGameDetails.Local(browser.Core.ListGames().First(file => file.FileSha1 == first)), true);
        // Only one file match needs to have been cached to resolve the other owned copies.
        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        await browser.Core.LookupAsync(first, Cancellation);
        var coverPath = Assert.IsType<string>(await browser.Core.GetMediaPathAsync(cover, Cancellation));
        var chapterPath = Assert.IsType<string>(await browser.Core.GetMediaPathAsync("https://media.arcadary.org/chapter.webm", Cancellation));
        Assert.EndsWith(".webm", chapterPath);
        string token = await browser.PairAsync();

        using var list = await browser.SendAsync("GET", "/api/library", token);
        var summary = Assert.Single((await JsonAsync(list)).GetProperty("games").EnumerateArray());
        Assert.Equal("Catalog title", summary.GetProperty("title").GetString());
        Assert.Equal(2, summary.GetProperty("releases").GetInt32());
        Assert.Equal(3, summary.GetProperty("files").GetArrayLength());
        Assert.True(summary.GetProperty("verified").GetBoolean());
        Assert.True(summary.GetProperty("favorite").GetBoolean());
        Assert.Equal(Cartridge(1).LongLength + Cartridge(2).LongLength + Cartridge(3).LongLength,
            summary.GetProperty("sizeBytes").GetInt64());

        using var page = await browser.SendAsync("GET", "/api/game?id=" + first, token);
        var details = await JsonAsync(page);
        var releases = Assert.Single(browser.Core.ListLibraryGames(LauncherDevice.SteamDeck)).Releases;
        var usa = Assert.Single(releases, release => release.Catalog?.Region == "USA");
        Assert.Equal(2, usa.OwnedFiles.Count);
        Assert.Contains("Deck result", details.GetRawText());
        Assert.DoesNotContain("Machine result", details.GetRawText());
        Assert.DoesNotContain("Emulator result", details.GetRawText());
        var result = details.GetProperty("verification");
        Assert.Equal("Mesen test", result.GetProperty("coreVersion").GetString());
        Assert.Equal("2026-11-30", result.GetProperty("testedAt").GetDateTimeOffset().ToString("yyyy-MM-dd"));
        Assert.Equal(2, details.GetProperty("releases").EnumerateArray().First().GetProperty("files").GetArrayLength());
        string thumbnail = summary.GetProperty("thumbnail").GetString()!;
        Assert.StartsWith("/api/picture?key=", thumbnail);
        Assert.DoesNotContain('&', thumbnail);
        using var image = await browser.SendAsync("GET", thumbnail, token);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.NotEmpty(await image.Content.ReadAsByteArrayAsync(Cancellation));
        using var invalidPicture = await browser.SendAsync("GET", "/api/picture?key=" + Path.GetFileName(chapterPath), token);
        Assert.Equal(HttpStatusCode.NotFound, invalidPicture.StatusCode);

        using var fileRemoval = await browser.SendAsync("POST", "/api/remove", token,
            JsonSerializer.Serialize(new { files = new[] { first } }));
        Assert.Equal(HttpStatusCode.OK, fileRemoval.StatusCode);
        var group = Assert.Single(browser.Core.ListLibraryGames(LauncherDevice.SteamDeck));
        Assert.True(browser.Core.IsFavorite(group));
        Assert.Equal(2, NesCore.OwnedFiles(group).Count());
        using var reopened = new NesCore(browser.Data);
        Assert.Equal(2, NesCore.OwnedFiles(Assert.Single(reopened.ListLibraryGames(LauncherDevice.SteamDeck))).Count());

        await browser.Core.SetCatalogConsentAsync(false, Cancellation);
        int requests = catalog.Requests;
        using var privatePage = await browser.SendAsync("GET", "/api/game?id=" + second, token);
        Assert.DoesNotContain("Catalog title", await privatePage.Content.ReadAsStringAsync(Cancellation));
        using var privatePicture = await browser.SendAsync("GET", thumbnail, token);
        Assert.Equal(HttpStatusCode.NotFound, privatePicture.StatusCode);
        Assert.Equal(requests, catalog.Requests);

        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        using var removed = await browser.SendAsync("POST", "/api/remove", token,
            JsonSerializer.Serialize(new { files = new[] { second, third } }));
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Empty(browser.Core.ListGames());
        using var cachedPicture = await browser.SendAsync("GET", thumbnail, token);
        Assert.Equal(HttpStatusCode.OK, cachedPicture.StatusCode);

        File.Delete(coverPath);
        using var missingPicture = await browser.SendAsync("GET", thumbnail, token);
        Assert.Equal(HttpStatusCode.NotFound, missingPicture.StatusCode);
        Assert.Empty(await missingPicture.Content.ReadAsByteArrayAsync(Cancellation));
        Assert.Equal(requests, catalog.Requests);
    }

    [Theory]
    [InlineData(LauncherDevice.SteamMachine, "Steam Machine", "Machine result", false)]
    [InlineData(LauncherDevice.SteamDeck, "Steam Deck", "Deck result", true)]
    [InlineData(LauncherDevice.Other, "computer", null, null)]
    public async Task BrowserReceivesOnlyTheResultOfTheDeviceRunningTheLauncher(LauncherDevice device, string name,
        string? reason, bool? verified)
    {
        var catalog = new Catalog();
        using var browser = new Browser(transport: catalog, device: device);
        string file = browser.Import(1);
        catalog.Game = new NesGamePage("example", "Catalog title", null, null, null, null, null, null, null, null,
            [CatalogRelease("USA", file)], null, null);
        await browser.Core.SetCatalogConsentAsync(true, Cancellation);
        string token = await browser.PairAsync();

        using var page = await browser.SendAsync("GET", "/");
        string html = await page.Content.ReadAsStringAsync(Cancellation);
        Assert.Contains($"Connect to your {name}", html);
        Assert.Contains($"data-verifies=\"{(reason is null ? "false" : "true")}\"", html);
        Assert.DoesNotContain("DEVICE_", html);

        using var game = await browser.SendAsync("GET", "/api/game?id=" + file, token);
        var details = await JsonAsync(game);
        var release = Assert.Single(details.GetProperty("releases").EnumerateArray());
        foreach (var result in new[] { details.GetProperty("verification"), release.GetProperty("verification") })
            Assert.Equal(reason, result.ValueKind == JsonValueKind.Null ? null : result.GetProperty("reason").GetString());

        using var list = await browser.SendAsync("GET", "/api/library", token);
        var summary = Assert.Single((await JsonAsync(list)).GetProperty("games").EnumerateArray());
        Assert.Equal(verified, summary.GetProperty("verified").Deserialize<bool?>());
    }

    private static NesCatalogRelease CatalogRelease(string region, params string[] files) =>
        new("nes", region, null, null, 1985, "Publisher", files.Select(file => new NesCatalogFile(file, "verified")).ToArray(),
            new(new("works", "Emulator result", null, null), new("attention", "Machine result", null, null),
                new("works", "Deck result", "Mesen test", new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero))));

    private sealed class Catalog : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions DocumentJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        public NesGamePage? Game { get; set; }
        public Exception? Failure { get; set; }
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (Failure is { } error)
                throw error;
            var uri = request.RequestUri!;
            HttpContent content;
            if (uri.Host == "media.arcadary.org")
                content = new ByteArrayContent([137, 80, 78, 71, 13, 10, 26, 10]);
            else if (uri.AbsolutePath.StartsWith("/v1/files/", StringComparison.Ordinal))
            {
                string sha1 = Path.GetFileNameWithoutExtension(uri.AbsolutePath);
                var release = Game?.Releases?.FirstOrDefault(release => release.Files?.Any(file => file.Sha1 == sha1) is true);
                if (release is null)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                var file = release.Files!.First(file => file.Sha1 == sha1);
                content = JsonContent.Create(new NesCatalogMatch(sha1, file.Status, release.System, release.Region,
                    release.Revision, Game!.Id), options: DocumentJson);
            }
            else
                content = JsonContent.Create(Game, options: DocumentJson);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    internal static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(Cancellation));
        return json.RootElement.Clone();
    }

    private static byte[] Cartridge(byte payload)
    {
        byte[] bytes = new byte[16 + 16 * 1024];
        "NES\u001a"u8.CopyTo(bytes);
        bytes[4] = 1;
        bytes[^1] = payload;
        return bytes;
    }

    internal sealed class Browser : IDisposable
    {
        private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("arcadary-lan-");
        private readonly HttpClient _client = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(8) };
        public string Data => _data.FullName;
        public NesCore Core { get; }
        public LanGameImportSession Session { get; }

        public Browser(bool pairingOpen = true, HttpMessageHandler? transport = null,
            LauncherDevice device = LauncherDevice.SteamDeck)
        {
            Core = new NesCore(Data, transport: transport);
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            int port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            Session = LanGameImportSession.StartLoopback(Core, device, port, pairingOpen);
            _client.BaseAddress = Session.Address.GetAwaiter().GetResult();
        }

        public string Import(byte payload) => Core.Import(new MemoryStream(Cartridge(payload)), "Game.nes").FileSha1;

        public async Task<string> PairAsync()
        {
            using var response = await SendAsync("POST", "/pair", code: Session.Code);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await JsonAsync(response)).GetProperty("token").GetString()!;
        }

        public async Task<HttpResponseMessage> SendAsync(string method, string path, string? token = null,
            string? json = null, string? code = null, string? origin = null, byte[]? bytes = null)
        {
            using var request = CreateRequest(method, path, token, json, code, origin, bytes);
            return await _client.SendAsync(request, Cancellation);
        }

        public HttpResponseMessage Send(string method, string path, string token, string json)
        {
            using var request = CreateRequest(method, path, token, json, null, null, null);
            return _client.Send(request, Cancellation);
        }

        private HttpRequestMessage CreateRequest(string method, string path, string? token, string? json,
            string? code, string? origin, byte[]? bytes)
        {
            var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (method == "POST") request.Headers.Add("Origin", origin ?? _client.BaseAddress!.GetLeftPart(UriPartial.Authority));
            if (token is not null) request.Headers.Add("X-Upload-Token", token);
            if (code is not null) request.Headers.Add("X-Pairing-Code", code);
            if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            if (bytes is not null) request.Content = new ByteArrayContent(bytes);
            return request;
        }

        public void Dispose()
        {
            _client.Dispose();
            Session.Dispose();
            Core.Dispose();
            _data.Delete(recursive: true);
        }
    }
}

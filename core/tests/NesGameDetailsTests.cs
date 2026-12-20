#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class NesGameDetailsTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("arcadary-game-details-").FullName;
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LibraryGroupsRecognizedCopiesWithoutChangingPerFileHistory()
    {
        var transport = new CatalogTransport();
        using var core = new NesCore(_data, transport: transport);
        var japanUsa = Import(core, "Dr. Mario (Japan, USA) (Rev 1)", 1);
        var alternate = Import(core, "Dr. Mario (alternate dump)", 1, header: 1);
        var europe = Import(core, "Dr. Mario (Europe)", 2);
        var local1 = Import(core, "Dr. Mario", 3);
        var local2 = Import(core, "Dr. Mario", 4);
        transport.ExactSha1 = japanUsa.FileSha1;
        transport.Game = new NesGamePage("dr-mario", "Dr. Mario", null, null, null, null, null, null, 1990, null,
        [
            Release("Japan / USA", [new(japanUsa.CatalogSha1, "verified")], null, null) with { Revision = "Rev 1" },
            Release("Europe", [new(europe.CatalogSha1, "unverified")], null, null),
        ], null, null);

        var date = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var history = new[] { local1, europe, alternate, local2, japanUsa }.Select((file, index) =>
            (file.FileSha1, Played: date.AddHours(-index))).ToArray();
        foreach (var (sha1, played) in history)
        {
            core.RecordPlay(sha1);
            File.SetLastWriteTimeUtc(Path.Combine(_data, "played", sha1), played);
        }

        var library = core.ListGames();
        Assert.Equal(history.Select(entry => entry.FileSha1),
            core.ListLibraryGames(LauncherDevice.SteamMachine).OrderByDescending(game => game.LastPlayed)
                .Select(game => game.Default.LocalGame!.FileSha1));
        await core.SetCatalogConsentAsync(true, Cancellation);
        await core.GetGameDetailsAsync(library.Single(file => file.FileSha1 == japanUsa.FileSha1), LauncherDevice.SteamMachine, Cancellation);

        var offlineTransport = new CatalogTransport();
        using var offline = new NesCore(_data, transport: offlineTransport);
        library = offline.ListGames();
        var games = offline.ListLibraryGames(LauncherDevice.SteamMachine);
        Assert.Equal(3, games.Count);
        var recent = games.OrderByDescending(game => game.LastPlayed).ToArray();
        Assert.Equal(new[] { local1.FileSha1, alternate.FileSha1, local2.FileSha1 },
            recent.Select(game => game.Default.LocalGame!.FileSha1));
        Assert.Equal("Dr. Mario", recent[1].Title);
        var details = Assert.IsType<NesGameDetails>(offline.GetCachedGameDetails(recent[1].Default.LocalGame!, LauncherDevice.SteamMachine));
        Assert.Equal(alternate.FileSha1, details.Default.LocalGame?.FileSha1);
        Assert.Equal(new[] { "Japan / USA", "Europe" }, details.Releases.Select(row => row.Catalog?.Region));
        Assert.Equal(new[] { japanUsa.FileSha1, alternate.FileSha1, europe.FileSha1 }.Order(StringComparer.Ordinal),
            NesCore.OwnedFiles(details).Select(file => file.FileSha1).Order(StringComparer.Ordinal));
        Assert.Equal(0, offlineTransport.Requests);

        // Setting a preferred release changes Play's default, without moving the game in Recently Played.
        offline.SetDefaultRelease("dr-mario", japanUsa.FileSha1);
        var preferred = Assert.Single(offline.ListLibraryGames(LauncherDevice.SteamMachine), game => game.GameId == "dr-mario");
        Assert.Equal(japanUsa.FileSha1, preferred.Default.LocalGame?.FileSha1);
        Assert.True(preferred.HasExplicitDefault);
        Assert.Equal(recent[1].LastPlayed, preferred.LastPlayed);

        Assert.Equal(history.OrderBy(entry => entry.FileSha1),
            library.Select(file => (file.FileSha1, Played: file.LastPlayed!.Value.UtcDateTime)).OrderBy(entry => entry.FileSha1));
        foreach (var (sha1, played) in history)
            Assert.Equal(played, File.GetLastWriteTimeUtc(Path.Combine(_data, "played", sha1)));
    }

    [Fact]
    public async Task PlayingAnotherSystemKeepsTheFallbackAndExplicitDefaultAcrossRestarts()
    {
        var transport = new CatalogTransport();
        using var core = new NesCore(_data, transport: transport);
        var nes = Import(core, "A NES release", 1);
        var atari = core.Import(new MemoryStream(Atari7800Tests.Cartridge()), "B Atari release.a78");
        transport.Game = new NesGamePage("game-1", "Platform Game", null, null, null, null, null, null, null, null,
        [
            Release("USA", [new(nes.CatalogSha1, "verified")], null, null),
            Release("USA", [new(atari.CatalogSha1, "verified")], null, null) with { System = "atari7800" },
        ], null, null);
        await core.SetCatalogConsentAsync(true, Cancellation);
        await core.LookupAsync(nes, Cancellation);

        var initial = Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine));
        Assert.Equal(nes.FileSha1, initial.Default.LocalGame?.FileSha1);
        Assert.False(initial.HasExplicitDefault);

        core.RecordPlay(atari.FileSha1);
        using var reopened = new NesCore(_data, transport: new CatalogTransport());
        var recent = Assert.Single(reopened.ListLibraryGames(LauncherDevice.SteamMachine));
        var playedRelease = Assert.Single(recent.Releases, row => row.LocalGame?.FileSha1 == atari.FileSha1);
        Assert.NotNull(playedRelease.LastPlayed);
        Assert.Equal(playedRelease.LastPlayed, recent.LastPlayed);
        Assert.Equal(nes.FileSha1, recent.Default.LocalGame?.FileSha1);
        Assert.False(recent.HasExplicitDefault);
        var details = Assert.IsType<NesGameDetails>(reopened.GetCachedGameDetails(playedRelease.LocalGame!, LauncherDevice.SteamMachine));
        Assert.Equal(nes.FileSha1, details.Default.LocalGame?.FileSha1);
        Assert.False(Directory.Exists(Path.Combine(_data, "config", "default-releases")));

        reopened.SetDefaultRelease("game-1", atari.FileSha1);
        reopened.RecordPlay(nes.FileSha1);
        using var withChoice = new NesCore(_data, transport: new CatalogTransport());
        var preferred = Assert.Single(withChoice.ListLibraryGames(LauncherDevice.SteamMachine));
        Assert.Equal(atari.FileSha1, preferred.Default.LocalGame?.FileSha1);
        Assert.True(preferred.HasExplicitDefault);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task EquivalentCopiesKeepThePlayedFileWithinTheDefaultReleaseAfterReload(bool mixed, bool playEurope)
    {
        var transport = new CatalogTransport();
        using var core = new NesCore(_data, transport: transport);
        var first = Import(core, "A USA release", 1);
        var played = Import(core, "B USA alternate", mixed ? (byte)3 : (byte)1, header: 1);
        var europe = Import(core, "C Europe release", 2);
        Assert.Equal(!mixed, first.CatalogSha1 == played.CatalogSha1);
        transport.Game = new NesGamePage("game-1", "Platform Game", null, null, null, null, null, null, null, null,
        [
            Release("USA", mixed
                ? [new(first.CatalogSha1, "verified"), new(played.CatalogSha1, "unverified")]
                : [new(first.CatalogSha1, "verified")], null, null),
            Release("Europe", [new(europe.CatalogSha1, "verified")], null, null),
        ], null, null);
        await core.SetCatalogConsentAsync(true, Cancellation);
        await core.LookupAsync(first, Cancellation);
        Assert.Equal(first.FileSha1, Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine)).Default.LocalGame?.FileSha1);

        core.RecordPlay(played.FileSha1);
        if (playEurope)
            core.RecordPlay(europe.FileSha1);
        File.SetLastWriteTimeUtc(Path.Combine(_data, "played", played.FileSha1), DateTime.UtcNow.AddDays(-1));

        using var reopened = new NesCore(_data, transport: new CatalogTransport());
        var listed = Assert.Single(reopened.ListLibraryGames(LauncherDevice.SteamMachine));
        var opened = reopened.ListGames().First();
        Assert.Equal(first.FileSha1, opened.FileSha1);
        var details = Assert.IsType<NesGameDetails>(reopened.GetCachedGameDetails(opened, LauncherDevice.SteamMachine));
        foreach (var game in new[] { listed, details })
        {
            var usa = Assert.Single(game.Releases, row => row.Catalog?.Region == "USA");
            Assert.Same(usa, game.Default);
            Assert.Equal(played.FileSha1, usa.LocalGame?.FileSha1);
            Assert.False(game.HasExplicitDefault);
            Assert.Equal(2, usa.OwnedFiles.Count);
            Assert.Equal(!mixed, usa.VerifiedCopy);
            var latest = playEurope ? game.Releases.Single(row => row.Catalog?.Region == "Europe") : usa;
            Assert.Equal(latest.LastPlayed, game.LastPlayed);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LibraryKeepsKnownCopiesTogetherWhenTheGamePageIsIncompleteOrUnavailable(bool unavailable)
    {
        var transport = new CatalogTransport
        {
            Failure = unavailable ? HttpStatusCode.ServiceUnavailable : null,
            FailGameLookup = unavailable,
        };
        using var core = new NesCore(_data, transport: transport);
        var japanUsa = Import(core, "Dr. Mario (Japan, USA) (Rev 1)", 1);
        var europe = Import(core, "Dr. Mario (Europe)", 2);
        transport.Game = new NesGamePage("dr-mario", "Dr. Mario", null, null, null, null, null, null, 1990, null,
            [Release("Japan / USA", [new(japanUsa.CatalogSha1, "verified")], null, null)], null, null);
        await core.SetCatalogConsentAsync(true, Cancellation);
        await core.LookupAsync(japanUsa, Cancellation);
        await core.LookupAsync(europe, Cancellation);
        core.SetDefaultRelease("dr-mario", europe.FileSha1);

        var game = Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine));
        Assert.Equal("dr-mario", game.GameId);
        Assert.Equal(europe.FileSha1, game.Default.LocalGame?.FileSha1);
        var owned = new[] { japanUsa.FileSha1, europe.FileSha1 }.Order(StringComparer.Ordinal);
        Assert.Equal(owned, NesCore.OwnedFiles(game).Select(file => file.FileSha1).Order(StringComparer.Ordinal));

        var details = await core.GetGameDetailsAsync(game.Default.LocalGame!, LauncherDevice.SteamMachine, Cancellation);
        Assert.Equal(owned, NesCore.OwnedFiles(details).Select(file => file.FileSha1).Order(StringComparer.Ordinal));
        Assert.Equal(europe.FileSha1, details.Default.LocalGame?.FileSha1);
    }

    [Fact]
    public async Task ResolvesOwnedReleasesByCatalogChecksumAndKeepsDefaultOfflineAcrossRestarts()
    {
        var transport = new CatalogTransport();
        using var core = new NesCore(_data, transport: transport);
        var usa = Import(core, "USA", 1);
        var alternate = Import(core, "Alternate", 2);
        var japan = Import(core, "Japan", 3);
        string Sidecar(NesIdentity identity) => Path.Combine(_data, "library", identity.FileSha1 + ".catalog-sha1");
        Assert.Equal(alternate.CatalogSha1, File.ReadAllText(Sidecar(alternate)));
        File.Delete(Sidecar(alternate));
        File.WriteAllText(Sidecar(japan), "invalid");
        var opened = core.ListGames().Single(game => game.FileSha1 == alternate.FileSha1);
        var played = DateTimeOffset.UtcNow.AddDays(-2);
        core.RecordPlay(usa.FileSha1);
        File.SetLastWriteTimeUtc(Path.Combine(_data, "played", usa.FileSha1), played.UtcDateTime);

        var cover = new NesCatalogPicture("nes", "title", 0, 256, 240, null, "https://media.arcadary.org/title.png");
        transport.Game = new NesGamePage("game-1", "Platform Game", null, null, 2, null, null, null, 1985, cover,
        [
            Release("Europe", [], null, null),
            Release("USA", [new(usa.CatalogSha1, "verified"), new(alternate.CatalogSha1, "unverified")],
                new("works", null, null, null), new("attention", "Audio drops out.", null, null)),
            Release("Japan", [new(japan.CatalogSha1, "verified")],
                new("does_not_work", null, null, null), new("works", null, null, null)),
        ], [cover], null);

        Assert.Null(core.GetCachedGameDetails(opened, LauncherDevice.SteamMachine));
        var local = await core.GetGameDetailsAsync(opened, LauncherDevice.SteamMachine, Cancellation);
        Assert.Equal(NesCatalogState.NotLookedUp, local.CatalogState);
        Assert.Null(local.Catalog);
        Assert.Same(opened, Assert.Single(local.Releases).LocalGame);
        Assert.Equal(0, transport.Requests);
        Assert.False(File.Exists(Sidecar(alternate)));

        await core.SetCatalogConsentAsync(true, Cancellation);
        Assert.Null(core.GetCachedGameDetails(opened, LauncherDevice.SteamMachine));
        Assert.Equal(0, transport.Requests);
        var machine = await core.GetGameDetailsAsync(opened, LauncherDevice.SteamMachine, Cancellation);
        Assert.Equal(NesCatalogState.Found, machine.CatalogState);
        Assert.Equal(alternate.CatalogSha1, File.ReadAllText(Sidecar(alternate)));
        Assert.Equal(japan.CatalogSha1, File.ReadAllText(Sidecar(japan)));
        Assert.Equal(new[] { "USA", "Japan", "Europe" }, machine.Releases.Select(row => row.Catalog?.Region));
        Assert.Same(machine.Releases[0], machine.Default);
        Assert.Equal(usa.FileSha1, machine.Default.LocalGame?.FileSha1);
        Assert.True(machine.Default.VerifiedCopy);
        Assert.True(machine.ShowVerifiedChip);
        Assert.NotNull(machine.Default.LastPlayed);
        Assert.Null(machine.Releases[2].LocalGame);

        var deck = await core.GetGameDetailsAsync(opened, LauncherDevice.SteamDeck, Cancellation);
        Assert.False(deck.ShowVerifiedChip);
        Assert.Equal("Audio drops out.", deck.Default.DeviceResult?.Reason);

        var other = await core.GetGameDetailsAsync(opened, LauncherDevice.Other, Cancellation);
        Assert.True(other.Default.VerifiedCopy);
        Assert.False(other.ShowVerifiedChip);
        Assert.All(other.Releases, row => Assert.Null(row.DeviceResult));
        Assert.All(Assert.Single(core.ListLibraryGames(LauncherDevice.Other)).Releases, row => Assert.Null(row.DeviceResult));

        core.SetDefaultRelease(machine.GameId!, japan.FileSha1);
        var offlineTransport = new CatalogTransport();
        using var offline = new NesCore(_data, transport: offlineTransport);
        var stored = Assert.IsType<NesGameDetails>(offline.GetCachedGameDetails(opened, LauncherDevice.SteamDeck));
        Assert.Equal(NesCatalogState.Found, stored.CatalogState);
        Assert.Equal("Platform Game", stored.Catalog?.Title);
        Assert.Equal(cover, stored.Catalog?.CoverPicture);
        Assert.Equal(cover, Assert.Single(stored.Catalog!.Pictures!));
        Assert.Equal(japan.FileSha1, stored.Default.LocalGame?.FileSha1);
        Assert.True(stored.ShowVerifiedChip);
        Assert.Equal(0, offlineTransport.Requests);

        var reopened = await offline.GetGameDetailsAsync(opened, LauncherDevice.SteamDeck, Cancellation);
        Assert.Equal(NesCatalogState.Found, reopened.CatalogState);
        Assert.Equal("Japan", reopened.Default.Catalog?.Region);
        Assert.Equal(japan.FileSha1, reopened.Default.LocalGame?.FileSha1);
        Assert.True(reopened.Default.VerifiedCopy);
        Assert.True(reopened.ShowVerifiedChip);

        File.Delete(Path.Combine(_data, "library", japan.FileSha1 + ".nes"));
        var removed = await offline.GetGameDetailsAsync(opened, LauncherDevice.SteamDeck, Cancellation);
        Assert.Equal(usa.FileSha1, removed.Default.LocalGame?.FileSha1);
        Assert.False(removed.HasExplicitDefault);
        Assert.Null(removed.Releases.Single(row => row.Catalog?.Region == "Japan").LocalGame);

        await offline.SetCatalogConsentAsync(false, Cancellation);
        Assert.Null(offline.GetCachedGameDetails(opened, LauncherDevice.SteamDeck));
        Assert.Equal(NesCatalogState.NotLookedUp, (await offline.GetGameDetailsAsync(opened, LauncherDevice.SteamDeck, Cancellation)).CatalogState);
        Assert.True(File.Exists(Directory.GetFiles(Path.Combine(_data, "config", "default-releases")).Single()));
    }

    [Fact]
    public async Task CachedGameDetailsAndBrowserLibraryCanReadTogether()
    {
        var transport = new CatalogTransport();
        using var core = new NesCore(_data, transport: transport);
        var identity = Import(core, "Local title", 1);
        transport.ExactSha1 = identity.FileSha1;
        transport.Game = new NesGamePage("game-1", "Catalog title", null, null, null, null, null, null, null, null,
            [Release("USA", [new(identity.FileSha1, "verified")], null, null)], null, null);
        var opened = Assert.Single(core.ListGames());
        await core.SetCatalogConsentAsync(true, Cancellation);
        await core.GetGameDetailsAsync(opened, LauncherDevice.SteamMachine, Cancellation);
        int requests = transport.Requests;

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tv = Task.Run(async () =>
        {
            await start.Task;
            for (int i = 0; i < 25; i++)
                Assert.Equal("Catalog title", core.GetCachedGameDetails(opened, LauncherDevice.SteamMachine)?.Title);
        }, Cancellation);
        var browser = Task.Run(async () =>
        {
            await start.Task;
            for (int i = 0; i < 25; i++)
                Assert.Equal("Catalog title", Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine)).Title);
        }, Cancellation);
        start.SetResult();
        await Task.WhenAll(tv, browser).WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
        Assert.Equal(requests, transport.Requests);
    }

    [Theory]
    [InlineData(null, false, HttpStatusCode.NotFound, NesCatalogState.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, false, HttpStatusCode.NotFound, NesCatalogState.NotFound)]
    [InlineData(HttpStatusCode.NotFound, false, HttpStatusCode.ServiceUnavailable, NesCatalogState.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, true, HttpStatusCode.NotFound, NesCatalogState.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false, HttpStatusCode.NotFound, NesCatalogState.Unavailable)]
    [InlineData(HttpStatusCode.Forbidden, false, HttpStatusCode.NotFound, NesCatalogState.Unavailable)]
    public async Task OnlyA404ForBothFileChecksumsMarksTheGameAsNotFound(HttpStatusCode? failure, bool failGameLookup,
        HttpStatusCode exactFailure, NesCatalogState expected)
    {
        var transport = new CatalogTransport { Failure = failure, FailGameLookup = failGameLookup, ExactFailure = exactFailure };
        using var core = new NesCore(_data, transport: transport);
        transport.ExactSha1 = Import(core, "Local", 1).FileSha1;
        var opened = Assert.Single(core.ListGames());
        await core.SetCatalogConsentAsync(true, Cancellation);

        var page = await core.GetGameDetailsAsync(opened, LauncherDevice.SteamMachine, Cancellation);

        Assert.Equal(expected, page.CatalogState);
        Assert.Null(page.Catalog);
        Assert.Equal(failGameLookup ? "game-1" : null, page.GameId);
        Assert.Null(page.AllTimeRank);
        Assert.Null(Assert.Single(core.ListGames()).AllTimeRank);
        Assert.Same(opened, Assert.Single(page.Releases).LocalGame);
        Assert.Null(core.GetCachedGameDetails(opened, LauncherDevice.SteamMachine));
        Assert.Equal(failGameLookup ? 3 : 2, transport.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task UsesASuccessfulFileLookupForRankEvenWithoutAGamePage(HttpStatusCode? gameFailure)
    {
        var transport = new CatalogTransport { Failure = gameFailure, FailGameLookup = true };
        using var core = new NesCore(_data, transport: transport);
        var identity = Import(core, "Local title", 1);
        transport.ExactSha1 = identity.FileSha1;
        transport.Game = new NesGamePage("mega-man-2", "Mega Man 2", null, null, null, null, null, null, null, null,
            [Release("USA", [new(identity.CatalogSha1, "unverified")], null, null)], null, null);
        var opened = Assert.Single(core.ListGames());

        Assert.Null((await core.GetGameDetailsAsync(opened, LauncherDevice.SteamMachine, Cancellation)).AllTimeRank);
        Assert.Equal(0, transport.Requests);
        await core.SetCatalogConsentAsync(true, Cancellation);
        Assert.Null(Assert.Single(core.ListGames()).AllTimeRank);
        Assert.Equal(0, transport.Requests);

        var page = await core.GetGameDetailsAsync(opened, LauncherDevice.SteamMachine, Cancellation);
        Assert.Equal(gameFailure is null ? NesCatalogState.Found : NesCatalogState.Unavailable, page.CatalogState);
        Assert.Equal(58, page.AllTimeRank?.Rank);
        Assert.Equal(page.AllTimeRank, Assert.Single(core.ListGames()).AllTimeRank);
        Assert.Equal(page.AllTimeRank, Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine)).AllTimeRank);
        Assert.Equal(3, transport.Requests);

        using var offline = new NesCore(_data, transport: new CatalogTransport());
        var cached = Assert.Single(offline.ListGames());
        Assert.Equal(page.AllTimeRank, cached.AllTimeRank);
        Assert.Equal(page.AllTimeRank, (await offline.GetGameDetailsAsync(cached, LauncherDevice.SteamMachine, Cancellation)).AllTimeRank);

        await offline.SetCatalogConsentAsync(false, Cancellation);
        Assert.Null(Assert.Single(offline.ListGames()).AllTimeRank);
        Assert.Null((await offline.GetGameDetailsAsync(cached, LauncherDevice.SteamMachine, Cancellation)).AllTimeRank);
    }

    [Fact]
    public async Task LibraryResolvesDownloadedCoverAfterGameDetailsAndRestart()
    {
        const string coverUrl = "https://media.arcadary.org/title.png";
        byte[] coverBytes = [1, 2, 3];
        var transport = new CatalogTransport { CoverBytes = coverBytes };
        using var core = new NesCore(_data, transport: transport);
        var identity = Import(core, "Castlevania", 1);
        transport.ExactSha1 = identity.FileSha1;
        var cover = new NesCatalogPicture("nes", "title", 0, 256, 240, null, coverUrl);
        transport.Game = new NesGamePage("castlevania", "Castlevania", null, null, null, null, null, null, 1987, cover,
            [Release("USA", [new(identity.CatalogSha1, "verified")], null, null)], [cover], null);
        await core.SetCatalogConsentAsync(true, Cancellation);

        var opened = Assert.Single(core.ListGames());
        Assert.Null(opened.CachedCoverPath);
        var details = await core.GetGameDetailsAsync(opened, LauncherDevice.SteamMachine, Cancellation);
        Assert.Equal(cover, details.Catalog?.CoverPicture);
        Assert.Null(Assert.Single(core.ListGames()).CachedCoverPath);

        string path = Assert.IsType<string>(await core.GetScreenshotPathAsync(coverUrl, Cancellation));
        Assert.Equal(coverBytes, File.ReadAllBytes(path));
        core.RecordPlay(identity.FileSha1);
        Assert.Equal(path, Assert.Single(core.ListGames()).CachedCoverPath);

        var offlineTransport = new CatalogTransport();
        using var reopened = new NesCore(_data, transport: offlineTransport);
        var playedGame = Assert.Single(reopened.ListGames());
        Assert.NotNull(playedGame.LastPlayed);
        Assert.Equal(path, playedGame.CachedCoverPath);
        await reopened.SetCatalogConsentAsync(false, Cancellation);
        Assert.Null(Assert.Single(reopened.ListGames()).CachedCoverPath);
        Assert.Equal(0, offlineTransport.Requests);
    }

    [Fact]
    public async Task SavedExactFileWinsWhenTwoLocalFilesShareTheSameCatalogChecksum()
    {
        var transport = new CatalogTransport();
        using var core = new NesCore(_data, transport: transport);
        var first = Import(core, "First", 1);
        var second = Import(core, "Second", 1, header: 1);
        Assert.Equal(first.CatalogSha1, second.CatalogSha1);
        transport.Game = new NesGamePage("game-1", "Platform Game", null, null, null, null, null, null, null, null,
            [Release("USA", [new(first.CatalogSha1, "verified")], null, null)], null, null);
        await core.SetCatalogConsentAsync(true, Cancellation);
        core.SetDefaultRelease("game-1", second.FileSha1);

        var opened = core.ListGames().Single(game => game.FileSha1 == first.FileSha1);
        var page = await core.GetGameDetailsAsync(opened, LauncherDevice.SteamMachine, Cancellation);
        Assert.Same(Assert.Single(page.Releases), page.Default);
        Assert.Equal(second.FileSha1, page.Default.LocalGame?.FileSha1);
        Assert.True(page.Default.VerifiedCopy);
        Assert.False(page.ShowVerifiedChip);
    }

    [Fact]
    public async Task RegisteredExactCopyBelongsToItsExactReleaseBeforeItsHeaderlessMatch()
    {
        var transport = new CatalogTransport();
        using var core = new NesCore(_data, transport: transport);
        var exact = Import(core, "Exact", 1);
        var alternate = Import(core, "Alternate", 1, header: 1);
        transport.ExactSha1 = exact.FileSha1;
        transport.ExactFailure = null;
        transport.Game = new NesGamePage("game-1", "Platform Game", null, null, null, null, null, null, null, null,
        [
            Release("USA", [new(exact.CatalogSha1, "unverified")], null, null),
            Release("Japan", [new(exact.FileSha1, "verified")], new("works", null, null, null), null),
            Release("Europe", [new(exact.FileSha1, "verified")], null, null) with { System = "snes" },
        ], null, null);
        await core.SetCatalogConsentAsync(true, Cancellation);

        var opened = core.ListGames().Single(game => game.FileSha1 == exact.FileSha1);
        var page = await core.GetGameDetailsAsync(opened, LauncherDevice.SteamMachine, Cancellation);

        Assert.Equal(2, transport.Requests);
        Assert.Equal("Japan", page.Default.Catalog?.Region);
        Assert.Equal(exact.FileSha1, page.Default.LocalGame?.FileSha1);
        Assert.True(page.Default.VerifiedCopy);
        Assert.True(page.ShowVerifiedChip);
        Assert.Equal(3, page.Releases.Count);
        Assert.Equal(alternate.FileSha1, page.Releases[0].LocalGame?.FileSha1);
        Assert.Equal("Europe", page.Releases[2].Catalog?.Region);
        Assert.Null(page.Releases[2].LocalGame);
    }

    [Fact]
    public async Task ASteamDeckNeverShowsTheSteamMachineResult()
    {
        var transport = new CatalogTransport();
        using var core = new NesCore(_data, transport: transport);
        var file = Import(core, "Game", 1);
        transport.Game = new NesGamePage("game-1", "Platform Game", null, null, null, null, null, null, null, null,
            [Release("USA", [new(file.CatalogSha1, "verified")], new("works", "Machine only.", null, null), null)], null, null);
        await core.SetCatalogConsentAsync(true, Cancellation);

        var opened = Assert.Single(core.ListGames());
        var page = await core.GetGameDetailsAsync(opened, LauncherDevice.SteamDeck, Cancellation);
        Assert.Null(page.Default.DeviceResult);
        Assert.False(page.ShowVerifiedChip);
        Assert.Null(Assert.Single(core.ListLibraryGames(LauncherDevice.SteamDeck)).Default.DeviceResult);
        Assert.Equal("Machine only.",
            Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine)).Default.DeviceResult?.Reason);
    }

    private static NesCatalogRelease Release(string region, NesCatalogFile[] files,
        NesCatalogVerificationResult? machine, NesCatalogVerificationResult? deck) =>
        new("nes", region, null, null, 1985, "Publisher", files, new(new("works", null, null, null), machine, deck));

    private static NesIdentity Import(NesCore core, string title, byte payload, byte header = 0)
    {
        byte[] image = new byte[16 + 16 * 1024];
        "NES\u001a"u8.CopyTo(image);
        image[4] = 1;
        image[12] = header;
        image[^1] = payload;
        return core.Import(new MemoryStream(image), title + ".nes");
    }

    private sealed class CatalogTransport : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        public NesGamePage? Game { get; set; }
        public byte[]? CoverBytes { get; init; }
        public HttpStatusCode? Failure { get; init; }
        public bool FailGameLookup { get; init; }
        public string? ExactSha1 { get; set; }
        public HttpStatusCode? ExactFailure { get; set; } = HttpStatusCode.NotFound;
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            string route = request.RequestUri!.AbsolutePath;
            if (route == "/title.png" && CoverBytes is not null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(CoverBytes) });
            bool fileLookup = route.StartsWith("/v1/files/", StringComparison.Ordinal);
            string sha1 = Path.GetFileNameWithoutExtension(route);
            if (fileLookup && sha1 == ExactSha1 && ExactFailure is { } exactFailure)
                return Task.FromResult(new HttpResponseMessage(exactFailure));
            if (Failure is { } status && fileLookup != FailGameLookup)
                return Task.FromResult(new HttpResponseMessage(status));
            if (Game is null && Failure is null)
                throw new HttpRequestException("Offline");
            object payload = fileLookup
                ? new NesCatalogMatch(sha1, "unverified", "nes", null, null, Game?.Id ?? "game-1")
                : Game!;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(payload, options: Json) });
        }
    }

    public void Dispose() => Directory.Delete(_data, recursive: true);
}

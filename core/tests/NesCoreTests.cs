using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class NesCoreTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("arcadary-nes-tests-").FullName;

    [Fact]
    public void ImportDeduplicatesExactBytesAndKeepsCatalogIdentitySeparate()
    {
        using var core = new NesCore(_data);
        byte[] image = Cartridge();
        var first = core.Import(new MemoryStream(image), "Platform Game.nes");
        Assert.Equal(first, core.Import(new MemoryStream(image), "Duplicate.nes"));
        Assert.Equal(new NesLibraryGame(first.FileSha1, "Platform Game"), Assert.Single(core.ListGames()));
        var stored = Path.Combine(_data, "library", first.FileSha1 + ".nes");
        Assert.Equal(image, File.ReadAllBytes(stored));

        image[12] = 1; // Only a header byte changes.
        var differentHeader = NesCore.Identify(image);
        Assert.NotEqual(first.FileSha1, differentHeader.FileSha1);
        Assert.Equal(first.CatalogSha1, differentHeader.CatalogSha1);
        Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(image[..^1])));
        Assert.Single(core.ListGames());
    }

    [Fact]
    public void OnlyRecordedGamesHavePlayHistoryAfterReopening()
    {
        using var core = new NesCore(_data);
        byte[] image = Cartridge();
        var played = core.Import(new MemoryStream(image), "Zelda.nes");
        image[12] = 1;
        var other = core.Import(new MemoryStream(image), "Alpha.nes");
        Assert.All(core.ListGames(), game => Assert.Null(game.LastPlayed));

        core.RecordPlay(played.FileSha1);

        using var reopened = new NesCore(_data);
        Assert.Collection(reopened.ListGames(), first =>
        {
            Assert.Equal(other.FileSha1, first.FileSha1);
            Assert.Null(first.LastPlayed);
        }, second =>
        {
            Assert.Equal(played.FileSha1, second.FileSha1);
            Assert.NotNull(second.LastPlayed);
        });
    }

    [Fact]
    public async Task LookupRequiresConsentAndRevalidatesTheCachedGame()
    {
        var identity = NesCore.Identify(Cartridge());
        var transport = new CatalogTransport(identity);
        using var core = new NesCore(_data, transport: transport);
        string fileSha1 = core.Import(new MemoryStream(Cartridge())).FileSha1;
        var cancellation = TestContext.Current.CancellationToken;
        Assert.Null(core.CatalogConsent);
        Assert.Null(core.GetCachedGame(fileSha1));
        Assert.Null(await core.LookupAsync(fileSha1, cancellation));
        Assert.Equal(0, transport.Requests);

        await core.SetCatalogConsentAsync(true, cancellation);
        var first = Assert.IsType<NesCatalogGame>(await core.LookupAsync(fileSha1, cancellation));
        Assert.Equal("game-1", first.GameId);
        Assert.Equal("Platform Game", first.Title);
        Assert.Equal("verified", first.FileStatus);
        Assert.False(first.IsExactFile);
        Assert.Equal("Japan", first.MatchedRelease?.Region);
        Assert.Same(first, core.GetCachedGame(fileSha1));

        var unchanged = Assert.IsType<NesCatalogGame>(await core.LookupAsync(fileSha1, cancellation));
        Assert.Same(first.Details, unchanged.Details);
        Assert.Same(first.MatchedRelease, unchanged.MatchedRelease);
        var updated = Assert.IsType<NesCatalogGame>(await core.LookupAsync(fileSha1, cancellation));
        Assert.Equal("Updated Platform Game", updated.Title);
        Assert.True(updated.IsExactFile);
        Assert.Equal("unverified", updated.FileStatus);
        Assert.Equal("USA", updated.MatchedRelease?.Region);
        Assert.Equal("works", updated.MatchedRelease?.Verification.SteamMachine.Status);
        Assert.Same(updated, core.GetCachedGame(fileSha1));

        await Assert.ThrowsAsync<HttpRequestException>(() => core.LookupAsync(fileSha1, cancellation));
        Assert.Same(updated, core.GetCachedGame(fileSha1));
        await Assert.ThrowsAsync<InvalidDataException>(() => core.LookupAsync(fileSha1, cancellation));
        Assert.Same(updated, core.GetCachedGame(fileSha1));
        await Assert.ThrowsAsync<InvalidDataException>(() => core.LookupAsync(fileSha1, cancellation));
        Assert.Same(updated, core.GetCachedGame(fileSha1));
        Assert.Equal(13, transport.Requests);

        await core.SetCatalogConsentAsync(false, cancellation);
        Assert.Null(core.GetCachedGame(fileSha1));
        using var reopened = new NesCore(_data);
        Assert.False(reopened.CatalogConsent);
        Assert.Null(await reopened.LookupAsync(fileSha1, cancellation));
    }

    [Fact]
    public async Task AddGamesAutoStartIsOptInAndPersistsAlongsideCatalogConsent()
    {
        using var core = new NesCore(_data);
        Assert.False(core.StartAddGamesAutomatically);

        var cancellation = TestContext.Current.CancellationToken;
        await core.SetCatalogConsentAsync(true, cancellation);
        core.StartAddGamesAutomatically = true;

        using var reopened = new NesCore(_data);
        Assert.True(reopened.StartAddGamesAutomatically);
        Assert.True(reopened.CatalogConsent);
        await reopened.SetCatalogConsentAsync(false, cancellation);
        Assert.True(reopened.StartAddGamesAutomatically);
    }

    public static bool HasMesen => File.Exists(Environment.GetEnvironmentVariable("ARCADARY_TEST_MESEN"));

    [Fact]
    public async Task OptOutCancelsActiveAndQueuedRequests()
    {
        var transport = new WaitingTransport();
        using var core = new NesCore(_data, transport: transport);
        string fileSha1 = core.Import(new MemoryStream(Cartridge())).FileSha1;
        var cancellation = TestContext.Current.CancellationToken;
        await core.SetCatalogConsentAsync(true, cancellation);
        var active = core.LookupAsync(fileSha1, cancellation);
        await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        var queued = core.LookupAsync(fileSha1, cancellation);

        await core.SetCatalogConsentAsync(false, cancellation).WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        Assert.False(core.CatalogConsent);
        Assert.Null(await active.WaitAsync(TimeSpan.FromSeconds(5), cancellation));
        Assert.Null(await queued.WaitAsync(TimeSpan.FromSeconds(5), cancellation));
        Assert.Equal(1, transport.Requests);
    }

    [Fact(Skip = "Set ARCADARY_TEST_MESEN to a local Mesen libretro build.", SkipUnless = nameof(HasMesen))]
    public void MesenRunsSyntheticCartridgeAndResumesWithBatterySave()
    {
        string mesen = Environment.GetEnvironmentVariable("ARCADARY_TEST_MESEN")!;
        using var core = new NesCore(_data);
        var game = core.Import(new MemoryStream(Cartridge()));
        string saves = Path.Combine(_data, "saves", game.FileSha1);

        using (var session = core.Start(mesen, game.FileSha1))
        {
            Assert.False(session.HasResume());
            NesFrame frame = default;
            for (int i = 0; i < Math.Ceiling(session.FramesPerSecond * 5); i++)
                frame = session.Step(NesButtons.A);
            Assert.True(session.FramesPerSecond > 0);
            Assert.True(session.SampleRate > 0);
            Assert.NotEmpty(frame.Rgba.ToArray());
            Assert.NotEmpty(frame.StereoPcm.ToArray());
            Assert.NotEmpty(File.ReadAllBytes(saves + ".srm"));
            session.SaveResume();
        }

        byte[] battery = File.ReadAllBytes(saves + ".srm");
        Assert.NotEmpty(battery);
        using (var session = core.Start(mesen, game.FileSha1))
        {
            Assert.True(session.HasResume());
            Assert.True(session.TryResume());
            session.Step();
        }
        Assert.Equal(battery, File.ReadAllBytes(saves + ".srm"));

        string state = saves + ".state";
        var damaged = File.ReadAllBytes(state);
        damaged[^1] ^= 1;
        File.WriteAllBytes(state, damaged);
        int expectedBatteryAfterReset;
        using (var restarted = core.Start(mesen, game.FileSha1))
        {
            Assert.False(restarted.HasResume(out bool batteryChanged));
            Assert.False(batteryChanged);
            for (var frame = 0; frame < 4; frame++)
                restarted.Step();
            restarted.SaveResume();
            byte beforeReset = File.ReadAllBytes(saves + ".srm")[0];

            var checkpoint = File.ReadAllBytes(state);
            restarted.Reset();
            for (var frame = 0; frame < 4; frame++)
                restarted.Step();
            Assert.False(restarted.HasResume(out batteryChanged));
            Assert.True(batteryChanged);
            Assert.False(restarted.TryResume());
            Assert.Equal(checkpoint, File.ReadAllBytes(state));
            expectedBatteryAfterReset = beforeReset + 1;
        }

        Assert.Equal(expectedBatteryAfterReset, File.ReadAllBytes(saves + ".srm")[0]);
        using (var reopened = core.Start(mesen, game.FileSha1))
        {
            Assert.False(reopened.HasResume(out bool batteryChanged));
            Assert.True(batteryChanged);
            reopened.SaveResume();
            Assert.True(reopened.HasResume(out batteryChanged));
            Assert.False(batteryChanged);
        }
    }

    private static byte[] Cartridge()
    {
        byte[] image = new byte[16 + 16 * 1024];
        "NES\u001a"u8.CopyTo(image);
        image[4] = 1; // One PRG bank, CHR RAM, mapper 0.
        image[6] = 2; // Battery RAM.
        // Increment $6000 once after reset, then loop forever.
        ReadOnlySpan<byte> program = [0xad, 0x00, 0x60, 0x18, 0x69, 0x01, 0x8d, 0x00, 0x60, 0x4c, 0x09, 0x80];
        program.CopyTo(image.AsSpan(16));
        image[^5] = image[^3] = image[^1] = 0x80; // Interrupt and reset vectors.
        return image;
    }

    public void Dispose() => Directory.Delete(_data, recursive: true);

    private sealed class WaitingTransport : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class CatalogTransport(NesIdentity identity) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            string path = request.RequestUri!.AbsolutePath;
            if (path == $"/v1/files/{identity.FileSha1}.json")
            {
                return Task.FromResult(Requests switch
                {
                    7 or 10 or 12 => FoundFile(identity.FileSha1, "unverified"),
                    9 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                });
            }
            if (path == $"/v1/files/{identity.CatalogSha1}.json")
                return Task.FromResult(FoundFile(identity.CatalogSha1, "verified"));

            Assert.Equal("/v1/games/game-1.json", path);
            if (Requests == 3)
                Assert.Empty(request.Headers.IfNoneMatch);
            else
                Assert.Equal(new EntityTagHeaderValue(Requests >= 11 ? "\"two\"" : "\"one\""),
                    Assert.Single(request.Headers.IfNoneMatch));
            if (Requests == 6)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));

            bool updated = Requests >= 8;
            string title = updated ? "Updated Platform Game" : "Platform Game";
            const string unknown = """{"status":"unknown","reason":null,"core_version":null,"tested_at":null}""";
            const string works = """{"status":"works","reason":null,"core_version":null,"tested_at":null}""";
            string machine = Requests switch
            {
                11 => string.Empty,
                13 => ""","steam_machine":null""",
                _ => $$""","steam_machine":{{works}}""",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Headers = { ETag = new EntityTagHeaderValue(updated ? "\"two\"" : "\"one\"") },
                Content = new StringContent($$$"""
                    {
                      "id":"game-1", "title":"{{{title}}}",
                      "year":null, "developer":null, "genre":null, "players":null,
                      "about":null, "impact":null, "significance":null, "cover_picture":null,
                      "releases":[
                        {
                          "system":"nes", "region":"USA", "revision":null, "label":null, "year":null, "publisher":null,
                          "files":[{"sha1":"{{{identity.FileSha1}}}","status":"unverified"}],
                          "verification":{"emulator":{{{unknown}}},"steam_deck":{{{unknown}}}{{{machine}}}}
                        },
                        {
                          "system":"nes", "region":"Japan", "revision":null, "label":null, "year":null, "publisher":null,
                          "files":[{"sha1":"{{{identity.CatalogSha1}}}","status":"verified"}],
                          "verification":{"emulator":{{{unknown}}},"steam_deck":{{{unknown}}},"steam_machine":{{{unknown}}}}
                        }
                      ],
                      "pictures":[], "videos":[]
                    }
                    """),
            });
        }

        private static HttpResponseMessage FoundFile(string sha1, string status) => new(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""
                {"sha1":"{{sha1}}","system":"nes","status":"{{status}}","game_id":"game-1"}
                """),
        };
    }
}

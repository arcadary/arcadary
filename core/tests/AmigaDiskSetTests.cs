#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class AmigaDiskSetTests : IDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("arcadary-amiga-disks-");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CachedDiskSetGroupsSlotsAndKeepsExplicitVariantsAcrossRestarts()
    {
        byte[] diskOne = Disk(1), diskOneAlternate = Disk(2), diskTwo = Disk(3), diskTwoAlternate = Disk(4);
        string one = GameChecksum.Sha1(diskOne), oneAlternate = GameChecksum.Sha1(diskOneAlternate);
        string two = GameChecksum.Sha1(diskTwo), twoAlternate = GameChecksum.Sha1(diskTwoAlternate);
        var catalog = new Catalog(two, $$"""
            {"id":"disk-game","title":"Disk Game","releases":[
                {"system":"amiga","region":"Europe","disk_count":2,"amiga_drive_count":2,"files":[
                    {"sha1":"{{twoAlternate}}","disk_number":2},
                    {"sha1":"{{one}}","disk_number":1,"status":"verified"},
                    {"sha1":"{{oneAlternate}}","disk_number":1},
                    {"sha1":"{{two}}","disk_number":2,"status":"verified"}
                ]},
                {"system":"amiga","region":"USA","files":[{"sha1":"{{GameChecksum.Sha1(Disk(8))}}"}]}
            ]}
            """);
        NesIdentity opened;
        using (var core = new NesCore(_data.FullName, transport: catalog))
        {
            opened = core.Import(new MemoryStream(diskTwo), "Disk 2.adf");
            await core.SetCatalogConsentAsync(true, Cancellation);
            Assert.NotNull(await core.LookupAsync(opened, Cancellation));
            var incomplete = Assert.Single(core.ListLibraryGames(false)).Default;
            var partial = Assert.IsType<AmigaDiskSet>(incomplete.AmigaDisks);
            Assert.Equal(2, partial.DriveCount);
            Assert.Equal(new[] { 1 }, partial.MissingDiskNumbers);
            Assert.Null(partial.BootDisk);
            Assert.Equal("Missing Amiga disk 1. Add it before playing.", partial.MissingDiskMessage);
            Assert.Equal(two, incomplete.LocalGame?.FileSha1);

            core.Import(new MemoryStream(diskOne), "Disk 1.adf");
            core.Import(new MemoryStream(diskOneAlternate), "Some disk 1 variant.adf");
            core.Import(new MemoryStream(diskTwoAlternate), "Some disk 2 variant.adf");
            core.Import(new MemoryStream(Disk(8)), "USA.adf");
            var grouped = Assert.Single(core.ListLibraryGames(false));
            var european = Assert.Single(grouped.Releases, row => row.Catalog?.Region == "Europe");
            var disks = Assert.IsType<AmigaDiskSet>(european.AmigaDisks);
            Assert.Equal(new[] { 1, 2 }, disks.Slots.Select(slot => slot.Number));
            Assert.Equal(new[] { one, two }, disks.Slots.Select(slot => slot.Preferred?.FileSha1));
            Assert.Empty(disks.MissingDiskNumbers);
            Assert.Null(disks.MissingDiskMessage);
            Assert.Equal(4, european.OwnedFiles.Count);
            Assert.Null(Assert.Single(grouped.Releases, row => row.Catalog?.Region == "USA").AmigaDisks);
            Assert.Equal(2, grouped.OwnedReleaseCount);

            core.SetDefaultRelease("disk-game", one);
            Assert.True(european.VerifiedCopy);
            core.SetPreferredAmigaDisk(twoAlternate);
            Assert.False(Assert.Single(core.ListLibraryGames(false)).Default.VerifiedCopy);
            core.SetPreferredAmigaDisk(oneAlternate);
            Assert.Equal(2, catalog.Requests);
        }

        using var offline = new NesCore(_data.FullName, transport: new Catalog(two, ""));
        var saved = Assert.Single(offline.ListLibraryGames(false));
        Assert.True(saved.HasExplicitDefault);
        Assert.Equal(oneAlternate, saved.Default.LocalGame?.FileSha1);
        var cached = offline.GetCachedGame(opened);
        var launch = Assert.IsType<AmigaDiskSet>(offline.GetCachedAmigaDiskSet(opened, cached));
        Assert.Equal(new[] { oneAlternate, twoAlternate }, launch.Slots.Select(slot => slot.Preferred?.FileSha1));
        Assert.Equal(oneAlternate, launch.BootDisk?.FileSha1);
        Assert.Equal(new[] { oneAlternate, one }, launch.Slots[0].OwnedFiles.Select(file => file.FileSha1));
        Assert.Equal(new[] { twoAlternate, two }, launch.Slots[1].OwnedFiles.Select(file => file.FileSha1));

        Assert.True(offline.RemoveLibraryFile(oneAlternate));
        Assert.Equal(one, Assert.Single(offline.ListLibraryGames(false)).Default.AmigaDisks?.BootDisk?.FileSha1);
        await offline.SetCatalogConsentAsync(false, Cancellation);
        Assert.Equal(4, offline.ListLibraryGames(false).Count);
        Assert.Null(offline.GetCachedAmigaDiskSet(opened, cached));
        Assert.Throws<InvalidOperationException>(() => offline.SetPreferredAmigaDisk(two));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("0")]
    [InlineData("21")]
    public void MissingOrUnsupportedLayoutKeepsTheSingleDiskBehavior(string diskCount)
    {
        var release = ReadRelease($$"""{"system":"amiga","disk_count":{{diskCount}}}""");
        Assert.Null(AmigaDiskSet.Resolve(release, [], new HashSet<string>()));
    }

    [Fact]
    public void UnlistedAndUnownedDisksStayMissingInAnAuthoredLayout()
    {
        const string installed = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var release = ReadRelease($$"""
            {"system":"amiga","disk_count":3,"files":[
                {"sha1":"{{installed}}","disk_number":2},
                {"sha1":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","disk_number":3},
                {"sha1":"cccccccccccccccccccccccccccccccccccccccc"},
                {"sha1":"dddddddddddddddddddddddddddddddddddddddd","disk_number":4}
            ]}
            """);
        var disk = new NesLibraryGame(installed, "Disk 2") { Extension = ".adf" };
        var result = Assert.IsType<AmigaDiskSet>(AmigaDiskSet.Resolve(release, [disk], new HashSet<string>()));
        Assert.Equal(1, result.DriveCount);
        Assert.Equal(new[] { 1, 3 }, result.MissingDiskNumbers);
        Assert.Same(disk, result.Slots[1].Preferred);
    }

    private static NesCatalogRelease ReadRelease(string json) => JsonSerializer.Deserialize<NesCatalogRelease>(json,
        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;

    private static byte[] Disk(byte marker)
    {
        var disk = new byte[880 * 1024];
        disk[0] = marker;
        return disk;
    }

    public void Dispose() => _data.Delete(recursive: true);

    private sealed class Catalog(string sha1, string game) : HttpMessageHandler
    {
        internal int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            string body = request.RequestUri!.AbsolutePath switch
            {
                var path when path == $"/v1/files/{sha1}.json" => $$"""{"sha1":"{{sha1}}","system":"amiga","game_id":"disk-game"}""",
                "/v1/games/disk-game.json" when game.Length > 0 => game,
                _ => throw new InvalidOperationException($"Unexpected request: {request.RequestUri}"),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}

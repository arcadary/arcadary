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
            var incomplete = Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine)).Default;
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
            var grouped = Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine));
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
            Assert.False(Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine)).Default.VerifiedCopy);
            core.SetPreferredAmigaDisk(oneAlternate);
            Assert.Equal(2, catalog.Requests);
        }

        using var offline = new NesCore(_data.FullName, transport: new Catalog(two, ""));
        var saved = Assert.Single(offline.ListLibraryGames(LauncherDevice.SteamMachine));
        Assert.True(saved.HasExplicitDefault);
        Assert.Equal(oneAlternate, saved.Default.LocalGame?.FileSha1);
        var cached = offline.GetCachedGame(opened);
        var launch = Assert.IsType<AmigaDiskSet>(offline.GetCachedAmigaDiskSet(opened, cached));
        Assert.Equal(new[] { oneAlternate, twoAlternate }, launch.Slots.Select(slot => slot.Preferred?.FileSha1));
        Assert.Equal(oneAlternate, launch.BootDisk?.FileSha1);
        Assert.Equal(new[] { oneAlternate, one }, launch.Slots[0].OwnedFiles.Select(file => file.FileSha1));
        Assert.Equal(new[] { twoAlternate, two }, launch.Slots[1].OwnedFiles.Select(file => file.FileSha1));

        Assert.True(offline.RemoveLibraryFile(oneAlternate));
        Assert.Equal(one, Assert.Single(offline.ListLibraryGames(LauncherDevice.SteamMachine)).Default.AmigaDisks?.BootDisk?.FileSha1);
        await offline.SetCatalogConsentAsync(false, Cancellation);
        Assert.Equal(4, offline.ListLibraryGames(LauncherDevice.SteamMachine).Count);
        Assert.Null(offline.GetCachedAmigaDiskSet(opened, cached));
        Assert.Throws<InvalidOperationException>(() => offline.SetPreferredAmigaDisk(two));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovingAnAmigaReleaseKeepsItsProgressAndTheDiskBorrowedByAnotherRelease(bool verified)
    {
        byte[] sourceBoot = Disk(10), borrowerBoot = Disk(11), common = Disk(12), borrowerSecondary = Disk(13);
        string source = GameChecksum.Sha1(sourceBoot), borrower = GameChecksum.Sha1(borrowerBoot);
        string shared = GameChecksum.Sha1(common), own = GameChecksum.Sha1(borrowerSecondary);
        string status = verified ? "verified" : "known";
        var catalog = new Catalog(shared, $$"""
            {"id":"disk-game","title":"Disk Game","releases":[
                {"system":"amiga","region":"Europe","disk_count":2,"files":[
                    {"sha1":"{{source}}","disk_number":1,"status":"verified"},
                    {"sha1":"{{shared}}","disk_number":2,"status":"{{status}}"}
                ]},
                {"system":"amiga","region":"USA","disk_count":2,"files":[
                    {"sha1":"{{borrower}}","disk_number":1,"status":"verified"},
                    {"sha1":"{{own}}","disk_number":2,"status":"verified"}
                ],"shared_disks":[{"sha1":"{{shared}}","disk_number":2}]}
            ]}
            """);
        string progress = _data.CreateSubdirectory("saves").FullName;
        string library = Path.Combine(_data.FullName, "library");
        using (var core = new NesCore(_data.FullName, transport: catalog))
        {
            var sharedIdentity = core.Import(new MemoryStream(common), "Shared.adf");
            core.Import(new MemoryStream(borrowerBoot), "USA.adf");
            await core.SetCatalogConsentAsync(true, Cancellation);
            Assert.NotNull(await core.LookupAsync(sharedIdentity, Cancellation));
            var game = Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine));
            var owner = Release(game, "Europe");
            var usa = Release(game, "USA");
            Assert.Equal(new[] { 1 }, owner.AmigaDisks?.MissingDiskNumbers);
            Assert.Equal(shared, Assert.Single(owner.OwnedFiles).FileSha1);
            Assert.Equal(borrower, Assert.Single(usa.OwnedFiles).FileSha1);
            Assert.Equal(verified, usa.VerifiedCopy);
            Assert.True(usa.AmigaDisks?.Slots[1].UsesSharedDisk);
            Assert.Equal(shared, usa.AmigaDisks?.Slots[1].Preferred?.FileSha1);

            core.Import(new MemoryStream(sourceBoot), "Europe.adf");
            core.Import(new MemoryStream(borrowerSecondary), "USA disk 2.adf");
            game = Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine));
            Assert.Equal(own, Release(game, "USA").AmigaDisks?.Slots[1].Preferred?.FileSha1);
            Assert.True(Release(game, "USA").VerifiedCopy);
            Assert.True(core.RemoveLibraryFile(own));

            core.SetDefaultRelease("disk-game", source);
            core.RecordPlay(source);
            core.SetFavorite(game, true);
            await File.WriteAllBytesAsync(Path.Combine(progress, source + ".state"), [31], Cancellation);
            await File.WriteAllBytesAsync(Path.Combine(progress, shared + ".adf"), Disk(41), Cancellation);
            game = Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine));
            owner = Release(game, "Europe");
            usa = Release(game, "USA");
            string ownerScratch = _data.CreateSubdirectory("owner-scratch").FullName;
            string borrowerScratch = _data.CreateSubdirectory("borrower-scratch").FullName;
            var ownedWorking = Assert.Single(core.PrepareAmigaSecondaryDisks(owner.AmigaDisks!, source, ownerScratch));
            var borrowedWorking = Assert.Single(core.PrepareAmigaSecondaryDisks(usa.AmigaDisks!, borrower, borrowerScratch));
            Assert.Equal(Disk(41), await File.ReadAllBytesAsync(Path.Combine(ownerScratch, shared + ".adf"), Cancellation));
            Assert.Equal(common, await File.ReadAllBytesAsync(Path.Combine(borrowerScratch, shared + ".adf"), Cancellation));
            await File.WriteAllBytesAsync(Path.Combine(borrowerScratch, shared + ".adf"), Disk(51), Cancellation);
            borrowedWorking.Flush();
            ownedWorking.Flush();

            Assert.True(core.RemoveInstalledRelease(game, owner));
            Assert.False(core.RemoveInstalledRelease(game, owner));
            Assert.False(File.Exists(Path.Combine(library, source + ".adf")));
            Assert.Equal(common, await File.ReadAllBytesAsync(Path.Combine(library, shared + ".adf"), Cancellation));
            Assert.True(File.Exists(Path.Combine(_data.FullName, "played", source)));
            Assert.Equal(new byte[] { 31 }, await File.ReadAllBytesAsync(Path.Combine(progress, source + ".state"), Cancellation));
        }

        using var offline = new NesCore(_data.FullName, transport: new Catalog(shared, ""));
        var remaining = Assert.Single(offline.ListLibraryGames(LauncherDevice.SteamMachine));
        Assert.Equal(1, remaining.OwnedReleaseCount);
        Assert.Empty(Release(remaining, "Europe").OwnedFiles);
        Assert.Null(Release(remaining, "Europe").LocalGame);
        Assert.Equal(borrower, remaining.Default.LocalGame?.FileSha1);
        Assert.True(offline.IsFavorite(remaining));
        var boot = new NesIdentity(borrower, borrower) { System = GameSystem.Amiga };
        var launch = Assert.IsType<AmigaDiskSet>(offline.GetCachedAmigaDiskSet(boot, offline.GetCachedGame(boot)));
        Assert.Empty(launch.MissingDiskNumbers);
        Assert.True(launch.Slots[1].UsesSharedDisk);
        string reopenedScratch = _data.CreateSubdirectory("reopened-scratch").FullName;
        offline.PrepareAmigaSecondaryDisks(launch, borrower, reopenedScratch);
        Assert.Equal(Disk(51), await File.ReadAllBytesAsync(Path.Combine(reopenedScratch, shared + ".adf"), Cancellation));

        Assert.Equal(new[] { borrower, shared }, NesCore.InstalledMedia(remaining).Select(file => file.FileSha1));
        var restored = await offline.ImportForBrowserAsync(common, "Shared.adf", Cancellation);
        Assert.Equal(GameImportStatus.Added, restored.Status);
        Assert.Equal(shared, restored.FileSha1);
        Assert.Equal(GameImportStatus.AlreadyInLibrary,
            (await offline.ImportForBrowserAsync(common, "Shared.adf", Cancellation)).Status);
        var reinstalled = Assert.Single(offline.ListLibraryGames(LauncherDevice.SteamMachine));
        Assert.True(offline.RemoveInstalledRelease(reinstalled, Release(reinstalled, "Europe")));
        remaining = Assert.Single(offline.ListLibraryGames(LauncherDevice.SteamMachine));
        Assert.True(offline.RemoveInstalledRelease(remaining, remaining.Default));
        Assert.Empty(offline.ListLibraryGames(LauncherDevice.SteamMachine));
        Assert.False(File.Exists(Path.Combine(library, shared + ".adf")));
        Assert.Equal(Disk(41), await File.ReadAllBytesAsync(Path.Combine(progress, shared + ".adf"), Cancellation));
        Assert.Equal(Disk(51), await File.ReadAllBytesAsync(Path.Combine(progress, borrower + "." + shared + ".adf"), Cancellation));
        Assert.Equal(2, catalog.Requests);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ReaddingAKeptSharedDiskInAnotherFormatRestoresIt(bool browser, bool storedAsZip)
    {
        byte[] sourceBoot = Disk(20), borrowerBoot = Disk(21), common = Disk(22);
        byte[] zipped = LanGameImportSessionTests.CartridgeZip(("Shared.adf", common));
        string source = GameChecksum.Sha1(sourceBoot), borrower = GameChecksum.Sha1(borrowerBoot);
        string shared = GameChecksum.Sha1(common);
        var catalog = new Catalog(shared, $$"""
            {"id":"disk-game","title":"Disk Game","releases":[
                {"system":"amiga","region":"Europe","disk_count":2,"files":[
                    {"sha1":"{{source}}","disk_number":1},
                    {"sha1":"{{shared}}","disk_number":2}
                ]},
                {"system":"amiga","region":"USA","disk_count":2,"files":[
                    {"sha1":"{{borrower}}","disk_number":1}
                ],"shared_disks":[{"sha1":"{{shared}}","disk_number":2}]}
            ]}
            """);
        using var core = new NesCore(_data.FullName, transport: catalog);
        var (first, firstName) = storedAsZip ? (zipped, "Shared.zip") : (common, "Shared.adf");
        var (second, secondName) = storedAsZip ? (common, "Shared.adf") : (zipped, "Shared.zip");
        var identity = core.Import(new MemoryStream(first), firstName);
        core.Import(new MemoryStream(sourceBoot), "Europe.adf");
        core.Import(new MemoryStream(borrowerBoot), "USA.adf");
        await core.SetCatalogConsentAsync(true, Cancellation);
        Assert.NotNull(await core.LookupAsync(identity, Cancellation));
        var game = Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine));
        Assert.True(core.RemoveInstalledRelease(game, Release(game, "Europe")));
        Assert.Empty(Release(Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine)), "Europe").OwnedFiles);

        if (browser)
        {
            var restored = await core.ImportForBrowserAsync(second, secondName, Cancellation);
            Assert.Equal(GameImportStatus.Added, restored.Status);
            Assert.Equal(shared, restored.FileSha1);
            Assert.Equal(GameImportStatus.AlreadyInLibrary,
                (await core.ImportForBrowserAsync(second, secondName, Cancellation)).Status);
        }
        else
            core.Import(new MemoryStream(second), secondName);

        game = Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine));
        Assert.Equal(shared, Assert.Single(Release(game, "Europe").OwnedFiles).FileSha1);
        Assert.True(core.RemoveInstalledRelease(game, Release(game, "USA")));
        Assert.Equal(shared, Assert.Single(Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine)).Default.OwnedFiles).FileSha1);
    }

    [Theory]
    [InlineData(1, 1, "amiga")]
    [InlineData(2, 1, "amiga")]
    [InlineData(2, 3, "amiga")]
    [InlineData(2, 2, "c64")]
    public void SharingRequiresTheSameCatalogedSecondarySlotOnAnotherAmigaRelease(int destination, int source, string system)
    {
        const string hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var release = ReadRelease($$"""
            {"system":"amiga","disk_count":3,"shared_disks":[{"sha1":"{{hash}}","disk_number":{{destination}}}]}
            """);
        var owner = ReadRelease($$"""
            {"system":"{{system}}","disk_count":3,"files":[{"sha1":"{{hash}}","disk_number":{{source}}}]}
            """);
        var sameName = new NesLibraryGame(hash, $"Disk {destination}") { Extension = ".adf" };
        var result = Assert.IsType<AmigaDiskSet>(AmigaDiskSet.Resolve(release, [], new HashSet<string>(), [sameName], [release, owner]));
        Assert.Equal(new[] { 1, 2, 3 }, result.MissingDiskNumbers);
    }

    [Fact]
    public void RestartRollsBackNewSharedMarkersForAnInterruptedRemoval()
    {
        var data = _data.CreateSubdirectory("interrupted");
        byte[] bootDisk = Disk(60), dataDisk = Disk(61);
        string boot = GameChecksum.Sha1(bootDisk), shared = GameChecksum.Sha1(dataDisk);
        string marker = shared + ".shared-amiga";
        var library = data.CreateSubdirectory("library");
        var transaction = data.CreateSubdirectory(".arcadary-removing");
        var stagedLibrary = transaction.CreateSubdirectory("library");
        File.WriteAllBytes(Path.Combine(library.FullName, shared + ".adf"), dataDisk);
        File.WriteAllBytes(Path.Combine(library.FullName, marker), []);
        File.WriteAllBytes(Path.Combine(transaction.FullName, marker), []);
        File.WriteAllBytes(Path.Combine(stagedLibrary.FullName, boot + ".adf"), bootDisk);

        using var core = new NesCore(data.FullName);
        Assert.False(Directory.Exists(transaction.FullName));
        Assert.False(File.Exists(Path.Combine(library.FullName, marker)));
        Assert.Equal(2, core.ListLibraryGames(LauncherDevice.SteamMachine).Count);
        Assert.Equal(bootDisk, File.ReadAllBytes(Path.Combine(library.FullName, boot + ".adf")));
    }

    private static NesReleaseDetails Release(NesGameDetails game, string region) =>
        Assert.Single(game.Releases, row => row.Catalog?.Region == region);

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

#nullable enable

using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Arcadary.Core.Tests;

// Only one NES session can be open in the process at a time.
[Collection("NES sessions")]
public sealed class NesLibraryManagementTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("arcadary-library-");

    [Fact]
    public void RemovalLeavesTheOriginalAndOtherGamesAlone()
    {
        string data = Path.Combine(_root.FullName, "app");
        using var core = new NesCore(data);
        string original = Path.Combine(_root.FullName, "original.nes");
        byte[] image = Cartridge(1);
        File.WriteAllBytes(original, image);
        string first;
        using (var source = File.OpenRead(original))
            first = core.Import(source, original).FileSha1;
        string second = core.Import(new MemoryStream(Cartridge(2)), "Other.nes").FileSha1;

        string save = Write(data, "saves", first + ".srm");
        string resume = Write(data, "saves", first + ".state");
        string otherSave = Write(data, "saves", second + ".srm");
        string mesen = Path.Combine("saves", "mesen");
        string mapperSave = Write(data, mesen, first + ".eeprom128");
        string otherMapperSave = Write(data, mesen, second + ".eeprom128");
        string sharedFile = Write(data, mesen, "NesCarts.xml");
        core.SetDefaultRelease("first", first);
        core.SetDefaultRelease("second", second);
        core.RecordPlay(first);
        foreach (var game in core.ListLibraryGames(LauncherDevice.SteamMachine))
            core.SetFavorite(game, true);

        Assert.True(core.RemoveLibraryFile(first));
        Assert.False(core.RemoveLibraryFile(first));
        Assert.Equal(image, File.ReadAllBytes(original));
        Assert.False(File.Exists(Path.Combine(data, "library", first + ".nes")));
        Assert.False(File.Exists(Path.Combine(data, "library", first + ".nes.title")));
        Assert.False(File.Exists(Path.Combine(data, "library", first + ".catalog-sha1")));
        Assert.False(File.Exists(Path.Combine(data, "played", first)));
        Assert.False(File.Exists(save));
        Assert.False(File.Exists(resume));
        Assert.True(File.Exists(otherSave));
        Assert.False(File.Exists(mapperSave));
        Assert.True(File.Exists(otherMapperSave));
        Assert.True(File.Exists(sharedFile));
        string remainingDefault = Assert.Single(Directory.GetFiles(Path.Combine(data, "config", "default-releases")));
        Assert.Equal(second, File.ReadAllText(remainingDefault));
        var missing = Assert.Throws<LibraryFileMissingException>(() => core.Start("mesen", first));
        Assert.DoesNotContain(first, missing.Message);
        Assert.True(core.IsFavorite(Assert.Single(core.ListLibraryGames(LauncherDevice.SteamMachine))));
        core.Import(new MemoryStream(image), original);
        Assert.False(core.IsFavorite(core.ListLibraryGames(LauncherDevice.SteamMachine).Single(game => game.Default.LocalGame?.FileSha1 == first)));
    }

    [Fact]
    public void FailedBatchRestoresBothGamesAndProgressBeforeReturning()
    {
        string data = Path.Combine(_root.FullName, "app");
        using var core = new NesCore(data);
        string first = core.Import(new MemoryStream(Cartridge(1)), "First.nes").FileSha1;
        string second = core.Import(new MemoryStream(Cartridge(2)), "Second.nes").FileSha1;
        string save = Write(data, "saves", first + ".srm");
        string resume = Write(data, "saves", second + ".state");
        core.SetDefaultRelease("first", first);

        // Reading favorites fails after all copies and saves have been moved.
        string blocked = Path.Combine(data, "settings.json");
        Directory.CreateDirectory(blocked);
        Assert.Throws<UnauthorizedAccessException>(() => core.RemoveLibraryFiles([first, second]));
        Directory.Delete(blocked);

        Assert.Equal(2, core.ListGames().Count);
        Assert.Equal("progress", File.ReadAllText(save));
        Assert.Equal("progress", File.ReadAllText(resume));
        Assert.Equal(first, File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(data, "config", "default-releases")))));
        Assert.True(core.RemoveLibraryFiles([first, second]));
        Assert.Empty(core.ListGames());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestartResolvesAnInterruptedRemovalAtTheDirectoryRename(bool committed)
    {
        string data = Path.Combine(_root.FullName, "app");
        string file;
        using (var core = new NesCore(data))
            file = core.Import(new MemoryStream(Cartridge(1)), "Game.nes").FileSha1;

        string batch = Path.Combine(data, committed ? ".arcadary-removed" : ".arcadary-removing");
        string save = Write(data, "saves", file + ".srm");
        string mapper = Write(data, "saves/mesen", file + ".eeprom128");
        string game = Path.Combine(data, "library", file + ".nes");
        foreach (string path in new[] { game, save, mapper })
        {
            string staged = Path.Combine(batch, Path.GetRelativePath(data, path));
            Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
            File.Move(path, staged);
        }
        File.WriteAllText(Path.Combine(batch, "favorites"), file);

        using var reopened = new NesCore(data);
        Assert.False(Directory.Exists(batch));
        if (committed)
        {
            Assert.Empty(reopened.ListGames());
            Assert.False(File.Exists(save));
            Assert.False(File.Exists(mapper));
        }
        else
        {
            Assert.True(reopened.IsFavorite(Assert.Single(reopened.ListLibraryGames(LauncherDevice.SteamMachine))));
            Assert.Equal("progress", File.ReadAllText(save));
            Assert.Equal("progress", File.ReadAllText(mapper));
        }
    }

    [Fact]
    public void RestartPreservesBothCopiesIfAProgressFileAlreadyExists()
    {
        string data = Path.Combine(_root.FullName, "app");
        string file = new string('a', 40) + ".srm";
        string current = Write(data, "saves", file);
        string staged = Write(data, ".arcadary-removing/saves", file);
        File.WriteAllText(current, "newer");

        Assert.Throws<IOException>(() => new NesCore(data));
        Assert.Equal("progress", File.ReadAllText(staged));
        Assert.Equal("newer", File.ReadAllText(current));

        File.Move(current, current + ".backup");
        using var reopened = new NesCore(data);
        Assert.Equal("progress", File.ReadAllText(current));
        Assert.False(File.Exists(staged));
    }

    [Theory]
    [InlineData(".sfc.zip")]
    [InlineData(".sfc.zst")]
    public void RemovesCoreSpecificSavesForWrappedCartridge(string extension)
    {
        string data = Path.Combine(_root.FullName, "app");
        using var core = new NesCore(data);
        byte[] image = SnesTests.Cartridge();
        bool useZip = extension.EndsWith(".zip", StringComparison.Ordinal);
        if (!useZip)
        {
            Assert.SkipUnless(core.CanCompressGameFiles, "libzstd is required for Zstandard tests.");
            core.CompressGameFiles = true;
        }

        string file = useZip
            ? core.Import(new MemoryStream(LanGameImportSessionTests.CartridgeZip(("Game.sfc", image))), "Game.zip").FileSha1
            : core.Import(new MemoryStream(image), "Game.sfc").FileSha1;
        Assert.Equal(extension, Assert.Single(core.ListGames()).Extension);
        string save = Write(data, Path.Combine("saves", "bsnes"), file + ".srm");
        string other = Write(data, Path.Combine("saves", "mesen"), file + ".srm");

        Assert.True(core.RemoveLibraryFile(file));
        Assert.False(File.Exists(save));
        Assert.True(File.Exists(other));
        Assert.Empty(core.ListGames());
    }

    [Theory]
    [InlineData(".arcadary-removing")]
    [InlineData(".arcadary-removed")]
    [InlineData("library")]
    [InlineData("saves")]
    [InlineData("saves/mesen")]
    [InlineData("played")]
    [InlineData("config/default-releases")]
    public void RefusesRedirectedDirectoriesBeforeDeletingAnything(string directory)
    {
        string data = Path.Combine(_root.FullName, "app");
        using var core = new NesCore(data);
        string file = core.Import(new MemoryStream(Cartridge(1)), "Test.nes").FileSha1;
        string sidecar = Path.Combine(data, "library", file + ".nes.title");
        string originalDirectory = Path.Combine(data, directory);
        Directory.CreateDirectory(originalDirectory);
        string outside = Path.Combine(_root.FullName, "outside");
        Directory.Move(originalDirectory, outside);
        Directory.CreateSymbolicLink(originalDirectory, outside);

        Assert.Throws<LibraryPathRedirectedException>(() => core.RemoveLibraryFile(file));
        Assert.Equal("Test", File.ReadAllText(sidecar));
        Assert.True(File.Exists(Path.Combine(data, "library", file + ".nes")));
    }

    [Fact]
    public void RefusesInvalidChecksumsAndRedirectedFiles()
    {
        string data = Path.Combine(_root.FullName, "app");
        using var core = new NesCore(data);
        string file = core.Import(new MemoryStream(Cartridge(1)), "Test.nes").FileSha1;
        string original = Write(_root.FullName, "outside", "save");
        string saves = Path.Combine(data, "saves");
        Directory.CreateDirectory(saves);
        File.CreateSymbolicLink(Path.Combine(saves, file + ".srm"), original);

        Assert.Throws<ArgumentException>(() => core.RemoveLibraryFile("../outside/save"));
        Assert.Throws<LibraryPathRedirectedException>(() => core.RemoveLibraryFile(file));
        Assert.Equal("progress", File.ReadAllText(original));
        Assert.Single(core.ListGames());
    }

    [Fact]
    public void RefusesSymlinkedAppDataEvenWithATrailingSeparator()
    {
        string actual = _root.CreateSubdirectory("actual").FullName;
        string link = Path.Combine(_root.FullName, "link");
        Directory.CreateSymbolicLink(link, actual);
        using var core = new NesCore(link + Path.DirectorySeparatorChar);

        var refusal = Assert.Throws<LibraryPathRedirectedException>(() => core.ListGames());
        Assert.Contains("symbolic links", refusal.Message);
        Assert.Throws<LibraryPathRedirectedException>(() => core.Import(new MemoryStream(Cartridge(1))));
        Assert.Empty(Directory.EnumerateFileSystemEntries(actual));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MesenStartupReportsAPathFreeError(bool coreExists)
    {
        using var core = new NesCore(_root.CreateSubdirectory("app").FullName);
        var game = core.Import(new MemoryStream(Cartridge(1)), "Test.nes");
        string corePath = Path.Combine(_root.FullName, "test-core.so");
        if (coreExists)
            File.WriteAllText(corePath, "Invalid native library");

        var error = Assert.Throws<MesenLoadException>(() => core.Start(corePath, game.FileSha1));
        Assert.Contains("Mesen", error.Message);
        Assert.DoesNotContain("test-core.so", error.Message);
        Assert.DoesNotContain(game.FileSha1, error.Message);
    }

    private static string Write(string root, string directory, string file)
    {
        string folder = Path.Combine(root, directory);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, file);
        File.WriteAllText(path, "progress");
        return path;
    }

    private static byte[] Cartridge(byte payload)
    {
        byte[] bytes = new byte[16 + 16 * 1024];
        "NES\u001a"u8.CopyTo(bytes);
        bytes[4] = 1;
        bytes[^1] = payload;
        return bytes;
    }

    public void Dispose() => _root.Delete(recursive: true);
}

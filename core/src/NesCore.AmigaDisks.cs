using System.Security.Cryptography;
using System.Text;

namespace Arcadary.Core;

public sealed partial class NesCore
{
    // Launch already holds the library lock and uses the same catalog document for firmware selection.
    internal AmigaDiskSet? GetCachedAmigaDiskSet(NesIdentity identity, NesCatalogLookup? cached)
    {
        lock (_settingsLock)
        {
            if (CatalogConsent is not true || identity.System != GameSystem.Amiga ||
                cached is not { IsExactFile: true, Game: { Id: { } gameId } page } || cached.File.Sha1 != identity.FileSha1 ||
                cached.MatchedRelease is not { } release || !AmigaDiskSet.HasDiskLayout(release))
                return null;
            var media = ReadLibrary().Where(file => file.System == GameSystem.Amiga).ToArray();
            var canonical = (release.Files ?? []).Select(file => file?.Sha1).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var owned = media.Where(file => canonical.Contains(file.FileSha1)).ToArray();
            return AmigaDiskSet.Resolve(release, owned.All(file => file.IsRetainedAmigaDisk) ? [] : owned,
                ReadPreferredAmigaDisks(gameId), media, page.Releases);
        }
    }

    internal List<AmigaWorkingDisk> PrepareAmigaSecondaryDisks(AmigaDiskSet disks, string bootHash, string scratch)
    {
        var extras = new List<AmigaWorkingDisk>();
        foreach (var slot in disks.Slots.Skip(1))
        {
            string hash = slot.Preferred!.FileSha1;
            string source = GamePath(hash);
            LibraryPath.RejectLink(source);
            var installed = ReadInstalledGame(source, hash);
            if (installed.Identity.System != GameSystem.Amiga)
                throw new EmulatorLoadException("Expected an Amiga disk.");
            // Preserve existing saves for the disk's catalog owner. Borrowers load and write their own copy.
            string prefix = slot.UsesSharedDisk ? SavePrefix(bootHash) + "." + hash : SavePrefix(hash);
            extras.Add(new AmigaWorkingDisk(scratch, hash, prefix, installed.Image!));
        }
        return extras;
    }

    /// <summary>Remember the selected owned copy for its cataloged Amiga disk slot.</summary>
    public void SetPreferredAmigaDisk(string fileSha1)
    {
        lock (_libraryLock)
        lock (_settingsLock)
        {
            var identity = ReadIdentity(GameChecksum.ValidateSha1(fileSha1)) ?? throw new LibraryFileMissingException();
            var cached = GetCachedGame(identity);
            var slot = GetCachedAmigaDiskSet(identity, cached)?.Slots.FirstOrDefault(slot =>
                slot.OwnedFiles.Any(file => file.FileSha1 == identity.FileSha1));
            if (slot is null || cached?.Game?.Id is not { } gameId)
                throw new InvalidOperationException("This file has no disk slot in the cached catalog release.");

            var preferences = ReadPreferredAmigaDisks(gameId);
            var variants = cached.MatchedRelease!.Files!.Where(file => file?.DiskNumber == slot.Number).Select(file => file!.Sha1);
            preferences.ExceptWith(variants.OfType<string>());
            preferences.Add(identity.FileSha1);
            string path = CheckedAmigaDiskPreferencesPath(gameId);
            AtomicFile.Write(path, Encoding.UTF8.GetBytes(string.Join('\n', preferences.Order(StringComparer.Ordinal))));
        }
    }

    private HashSet<string> ReadPreferredAmigaDisks(string gameId)
    {
        try
        {
            return File.ReadAllLines(CheckedAmigaDiskPreferencesPath(gameId)).Where(GameChecksum.IsSha1)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>List a kept shared disk as an installed file again.</summary>
    private bool RestoreRetainedAmigaDisk(NesIdentity identity)
    {
        if (identity.System != GameSystem.Amiga)
            return false;
        string marker = RetainedAmigaDiskPath(identity.FileSha1);
        LibraryPath.RejectLink(marker);
        if (!File.Exists(marker))
            return false;
        File.Delete(marker);
        return true;
    }

    private string RetainedAmigaDiskPath(string sha1) => Path.Combine(LibraryDirectory, GameChecksum.ValidateSha1(sha1) + RetainedAmigaDiskSuffix);
    private const string RetainedAmigaDiskSuffix = ".shared-amiga";

    private string CheckedAmigaDiskPreferencesPath(string gameId)
    {
        string config = Path.Combine(_data, "config");
        string directory = Path.Combine(config, "amiga-disk-preferences");
        string path = Path.Combine(directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(gameId))));
        LibraryPath.RejectLink(config);
        LibraryPath.RejectLink(directory);
        LibraryPath.RejectLink(path);
        return path;
    }
}

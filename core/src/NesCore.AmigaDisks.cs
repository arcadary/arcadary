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
                cached is not { IsExactFile: true, Game.Id: { } gameId } || cached.File.Sha1 != identity.FileSha1 ||
                cached.MatchedRelease is not { } release || !AmigaDiskSet.HasDiskLayout(release))
                return null;
            return AmigaDiskSet.Resolve(release, ReadLibrary(), ReadPreferredAmigaDisks(gameId));
        }
    }

    /// <summary>Remember the selected owned copy for its cataloged Amiga disk slot.</summary>
    public void SetPreferredAmigaDisk(string fileSha1)
    {
        lock (_libraryLock)
        lock (_settingsLock)
        {
            var identity = ReadIdentity(ValidateSha1(fileSha1)) ?? throw new LibraryFileMissingException();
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
            return File.ReadAllLines(CheckedAmigaDiskPreferencesPath(gameId)).Where(IsSha1)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    private string CheckedAmigaDiskPreferencesPath(string gameId)
    {
        string config = Path.Combine(_data, "config");
        string directory = Path.Combine(config, "amiga-disk-preferences");
        string path = Path.Combine(directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(gameId))));
        RejectLink(config);
        RejectLink(directory);
        RejectLink(path);
        return path;
    }
}

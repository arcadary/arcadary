namespace Arcadary.Core;

public sealed record AmigaDiskSlot(int Number, NesLibraryGame? Preferred, IReadOnlyList<NesLibraryGame> OwnedFiles)
{
    public bool UsesSharedDisk => Preferred is not null && OwnedFiles.Count == 0;
    internal bool PreferredIsVerified { get; init; }
    internal IReadOnlyList<NesLibraryGame> SharedFiles { get; init; } = [];
}

public sealed class AmigaDiskSet
{
    private AmigaDiskSet(IReadOnlyList<AmigaDiskSlot> slots, int driveCount)
    {
        Slots = slots;
        DriveCount = driveCount;
        MissingDiskNumbers = slots.Where(slot => slot.Preferred is null).Select(slot => slot.Number).ToArray();
    }

    public IReadOnlyList<AmigaDiskSlot> Slots { get; }
    public int DriveCount { get; }
    public IReadOnlyList<int> MissingDiskNumbers { get; }
    public string? MissingDiskMessage => MissingDiskNumbers.Count switch
    {
        0 => null,
        1 => $"Missing Amiga disk {MissingDiskNumbers[0]}. Add it before playing.",
        _ => $"Missing Amiga disks {string.Join(", ", MissingDiskNumbers)}. Add them before playing.",
    };
    public NesLibraryGame? BootDisk => Slots[0].Preferred;

    internal static bool HasDiskLayout(NesCatalogRelease? release) =>
        release?.System == GameSystem.Amiga.Key() && release.DiskCount is >= 2 and <= 20;

    internal static AmigaDiskSet? Resolve(NesCatalogRelease release, IEnumerable<NesLibraryGame> ownedFiles,
        IReadOnlySet<string> preferredFiles, IEnumerable<NesLibraryGame>? availableMedia = null,
        IEnumerable<NesCatalogRelease>? gameReleases = null)
    {
        if (!HasDiskLayout(release))
            return null;
        int count = release.DiskCount!.Value;
        var disks = (release.Files ?? []).Where(file => file?.Sha1 is not null &&
            file.DiskNumber is { } number && number >= 1 && number <= count).ToLookup(file => file.DiskNumber!.Value);
        var installed = ownedFiles.Where(file => file.System == GameSystem.Amiga)
            .ToLookup(file => file.FileSha1, StringComparer.OrdinalIgnoreCase);
        var shared = SharedSecondaryDisks(release, gameReleases).ToLookup(file => file.Number);
        var media = (availableMedia ?? []).Where(file => file.System == GameSystem.Amiga)
            .ToLookup(file => file.FileSha1, StringComparer.OrdinalIgnoreCase);
        var slots = new AmigaDiskSlot[count];
        for (int i = 0; i < slots.Length; i++)
        {
            int number = i + 1;
            var variants = disks[number]
                .SelectMany(file => installed[file.Sha1!].Select(game => (Game: game, Verified: file.Status == "verified")))
                .OrderByDescending(copy => preferredFiles.Contains(copy.Game.FileSha1))
                .ThenByDescending(copy => copy.Verified)
                .ThenBy(copy => copy.Game.FileSha1, StringComparer.Ordinal)
                .DistinctBy(copy => copy.Game.FileSha1).ToArray();
            var compatible = shared[number].SelectMany(file => media[file.Sha1].Select(game => (Game: game, file.Verified)))
                .DistinctBy(copy => copy.Game.FileSha1)
                .OrderByDescending(copy => copy.Verified)
                .ThenBy(copy => copy.Game.FileSha1, StringComparer.Ordinal).ToArray();
            var preferred = variants.Length > 0 ? variants[0] : compatible.FirstOrDefault();
            slots[i] = new AmigaDiskSlot(number, preferred.Game, variants.Select(copy => copy.Game).ToArray())
            {
                PreferredIsVerified = preferred.Verified,
                SharedFiles = compatible.Select(copy => copy.Game).ToArray(),
            };
        }
        int drives = release.AmigaDriveCount == Math.Min(count, 4) ? release.AmigaDriveCount.Value : 1;
        return new AmigaDiskSet(slots, drives);
    }

    private static IEnumerable<(string Sha1, int Number, bool Verified)> SharedSecondaryDisks(NesCatalogRelease release,
        IEnumerable<NesCatalogRelease>? gameReleases)
    {
        if (release.SharedDisks is not { Count: > 0 } shared)
            yield break;

        var ownChecksums = (release.Files ?? []).Select(file => file?.Sha1).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var otherDisks = (gameReleases ?? []).Where(owner => !ReferenceEquals(owner, release) && HasDiskLayout(owner))
            .SelectMany(owner => (owner.Files ?? []).Where(file => file?.DiskNumber is >= 2 &&
                file.DiskNumber <= owner.DiskCount && GameChecksum.IsSha1(file.Sha1)))
            .ToLookup(file => (file.Sha1!.ToLowerInvariant(), file.DiskNumber));
        foreach (var file in shared)
        {
            if (file?.DiskNumber is not (>= 2) || file.DiskNumber > release.DiskCount ||
                !GameChecksum.IsSha1(file.Sha1) || ownChecksums.Contains(file.Sha1))
                continue;
            string sha1 = file.Sha1!.ToLowerInvariant();
            var matches = otherDisks[(sha1, file.DiskNumber)];
            if (matches.Any())
                yield return (sha1, file.DiskNumber.Value, matches.All(match => match.Status == "verified"));
        }
    }
}

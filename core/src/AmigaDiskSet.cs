namespace Arcadary.Core;

public sealed record AmigaDiskSlot(int Number, NesLibraryGame? Preferred, IReadOnlyList<NesLibraryGame> OwnedFiles);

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
        IReadOnlySet<string> preferredFiles)
    {
        if (!HasDiskLayout(release))
            return null;
        int count = release.DiskCount!.Value;
        var disks = (release.Files ?? []).Where(file => file?.Sha1 is not null &&
            file.DiskNumber is { } number && number >= 1 && number <= count).ToLookup(file => file.DiskNumber!.Value);
        var installed = ownedFiles.Where(file => file.System == GameSystem.Amiga)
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
                .Select(copy => copy.Game).DistinctBy(game => game.FileSha1).ToArray();
            slots[i] = new AmigaDiskSlot(number, variants.FirstOrDefault(), variants);
        }
        int drives = release.AmigaDriveCount == Math.Min(count, 4) ? release.AmigaDriveCount.Value : 1;
        return new AmigaDiskSet(slots, drives);
    }
}

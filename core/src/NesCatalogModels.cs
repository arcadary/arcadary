namespace Arcadary.Core;

public sealed record NesCatalogLookup(NesCatalogMatch File, NesGamePage? Game, bool IsCached, bool IsExactFile = false)
{
    public NesCatalogRelease? MatchedRelease => Game?.Releases?.FirstOrDefault(release =>
        release?.System == File.System && release?.Files?.Any(file => file?.Sha1 == File.Sha1) is true);
}

public sealed record NesCatalogMatch(string? Sha1, string? Status, string? System, string? Region, string? Revision, string? GameId);

public sealed record NesGamePage(
    string? Id, string? Title, string? Developer, string? Genre, int? Players,
    string? About, string? Impact, string? Significance, int? Year, NesCatalogPicture? CoverPicture,
    IReadOnlyList<NesCatalogRelease>? Releases, IReadOnlyList<NesCatalogPicture>? Pictures,
    IReadOnlyList<NesCatalogVideo>? Videos, IReadOnlyList<NesCatalogControl>? Controls = null)
{
    public IReadOnlyList<NesCatalogControl>? ControlsFor(GameSystem system, NesCatalogRelease? release = null)
    {
        if (release?.System == system.Key() && release.Controls is { } controls)
            return controls;
        // For multi-system titles the legacy game-wide mapping belongs to NES.
        return system == GameSystem.Nes || Releases is { Count: > 0 } && Releases.All(r => r?.System == system.Key())
            ? Controls : null;
    }

    public IEnumerable<NesCatalogPicture> GalleryPicturesFor(GameSystem system) =>
        GalleryPictures.Where(picture => PictureMatchesSystem(picture, system));

    /// <summary>The game's poster, then the catalog cover for the system, then its first screenshot.</summary>
    public NesCatalogPicture? LibraryPictureFor(GameSystem system) => Artwork(PosterKind) ?? (
        CoverPicture is { } cover && !string.IsNullOrWhiteSpace(cover.Url) && PictureMatchesSystem(cover, system)
            ? cover : GalleryPicturesFor(system).FirstOrDefault());

    public NesCatalogPicture? DetailsPictureFor(GameSystem system) =>
        GalleryPicturesFor(system).FirstOrDefault(picture => picture.Kind == "title") ?? LibraryPictureFor(system);

    /// <summary>The Library picture when it is a portrait.</summary>
    public NesCatalogPicture? PosterPictureFor(GameSystem system) =>
        LibraryPictureFor(system) is { } picture && (picture.Kind == PosterKind || picture.Height > picture.Width) ? picture : null;

    public NesCatalogPicture? LandscapePicture => Artwork(LandscapeKind);

    private const string PosterKind = "poster", LandscapeKind = "landscape";

    // Artwork belongs to the game and is the same on every system.
    private NesCatalogPicture? Artwork(string kind) => UsablePictures
        .Where(picture => picture.Kind == kind)
        .MinBy(picture => picture.Position ?? int.MaxValue);

    private static bool PictureMatchesSystem(NesCatalogPicture picture, GameSystem system) =>
        picture.System == system.Key() || (picture.System is null && system == GameSystem.Nes);

    private IEnumerable<NesCatalogPicture> UsablePictures => (Pictures ?? [])
        .Where(picture => picture is not null && !string.IsNullOrWhiteSpace(picture.Url));

    private IEnumerable<NesCatalogPicture> GalleryPictures => UsablePictures
        .Where(picture => picture.Kind is not (PosterKind or LandscapeKind))
        .OrderBy(picture => picture.Kind != "title")
        .ThenBy(picture => picture.Position ?? int.MaxValue);
}

public sealed record NesCatalogPicture(
    string? System, string? Kind, int? Position, int? Width, int? Height, string? Licence, string? Url);

public sealed record NesCatalogControl(string? Button, string? Action, string? Detail)
{
    public bool IsActive => !string.IsNullOrWhiteSpace(Action) &&
        !IsUnusedLabel(Action);

    private static bool IsUnusedLabel(string action)
    {
        var normalized = System.Text.RegularExpressions.Regex
            .Replace(action.Trim().ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
        return normalized.StartsWith("unused", StringComparison.Ordinal) ||
            normalized.StartsWith("unassigned", StringComparison.Ordinal) ||
            normalized.StartsWith("not used", StringComparison.Ordinal) ||
            normalized.StartsWith("not assigned", StringComparison.Ordinal) ||
            normalized is "none" or "n a" or "na";
    }

    public static IReadOnlyDictionary<string, NesCatalogControl> ActiveMappings(IEnumerable<NesCatalogControl?>? entries)
    {
        var mappings = new Dictionary<string, NesCatalogControl>(StringComparer.Ordinal);
        foreach (var entry in entries ?? [])
        {
            if (entry is { IsActive: true } && !string.IsNullOrWhiteSpace(entry.Button))
                mappings.TryAdd(entry.Button, entry);
        }
        return mappings;
    }

    /// <summary>Groups the mapped buttons by the action they send, in first-seen order, so buttons with the same action share one row.</summary>
    public static IEnumerable<IGrouping<string, T>> GroupByAction<T>(IEnumerable<T> buttons, Func<T, string> logicalButton,
        IReadOnlyDictionary<string, NesCatalogControl> mappings) =>
        buttons.Where(button => mappings.ContainsKey(logicalButton(button)))
            .GroupBy(button => mappings[logicalButton(button)].Action!.Trim(), StringComparer.OrdinalIgnoreCase);
}

public sealed record NesCatalogRelease(
    string? System, string? Region, string? Revision, string? Label, int? Year, string? Publisher,
    IReadOnlyList<NesCatalogFile>? Files, NesCatalogVerification? Verification,
    IReadOnlyList<NesCatalogRecording>? Recordings = null, IReadOnlyList<string>? RecordedVideoIds = null)
{
    public IReadOnlyList<NesCatalogControl>? Controls { get; init; }
    public IReadOnlyDictionary<string, string>? InputOverrides { get; init; }
    public string? Kickstart { get; init; }
    public string? MameShortname { get; init; }
    public int? DiskCount { get; init; }
    public IReadOnlyList<NesCatalogSharedDisk>? SharedDisks { get; init; }
    public int? AmigaDriveCount { get; init; }
}

public sealed record NesCatalogSharedDisk(string? Sha1, int? DiskNumber);

public sealed record NesCatalogFile(string? Sha1, string? Status)
{
    public int? DiskNumber { get; init; }
}

/// <summary>Published inputs that recreate a playthrough video on this release.</summary>
public sealed record NesCatalogRecording(string? Id, string? VideoId, NesAmigaRecordingSetup? AmigaSetup = null);

/// <summary>
/// The release's Amiga disk set in slot order, the drives mounted from power-on and the firmware that boots them.
/// A recording without a drive count mounts every disk in its own drive.
/// </summary>
public sealed record NesAmigaRecordingSetup(string? Kickstart, IReadOnlyList<string>? DiskSha1s, int? DriveCount = null)
{
    internal int Drives => DriveCount ?? DiskSha1s?.Count ?? 0;

    internal bool IsValid() =>
        Kickstart is AmigaDisk.A500Kickstart13Id or AmigaDisk.A500PlusKickstart204Id or AmigaDisk.A1200Kickstart31Id &&
        DiskSha1s is { Count: >= 1 and <= 20 } disks && disks.All(GameChecksum.IsSha1) && disks.Distinct().Count() == disks.Count &&
        (Drives == 1 || Drives == Math.Min(disks.Count, 4));
}

public sealed record NesCatalogVerification(
    NesCatalogVerificationResult? Emulator, NesCatalogVerificationResult? SteamMachine, NesCatalogVerificationResult? SteamDeck);

public sealed record NesCatalogVerificationResult(string? Status, string? Reason, string? CoreVersion, DateTimeOffset? TestedAt);

public sealed record NesCatalogVideo(
    string? Id, string? System, string? Kind, string? Title, int? Position, int? Duration,
    IReadOnlyList<NesCatalogChapter>? Chapters, bool IsSample = false);

public sealed record NesCatalogChapter(double? Start, string? Title, string? Url);

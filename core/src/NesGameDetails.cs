namespace Arcadary.Core;

public sealed record NesReleaseDetails(NesCatalogRelease? Catalog, NesLibraryGame? LocalGame,
    bool VerifiedCopy, NesCatalogVerificationResult? DeviceResult, DateTimeOffset? LastPlayed)
{
    public IReadOnlyList<NesLibraryGame> OwnedFiles { get; init; } = LocalGame is null ? [] : [LocalGame];
    public AmigaDiskSet? AmigaDisks { get; init; }
    internal string? CopyLabel { get; init; }
    internal IReadOnlySet<string>? InstalledAmigaRecordingDisks { get; init; }

    public string Label => string.Join(" · ", new[] { Catalog?.Region, Catalog?.Revision, Catalog?.Label, CopyLabel }
        .Where(part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } label ? label : "Local copy";

    public string DisplayName => new[] { Catalog?.Region, Catalog?.System == "amiga" ? Catalog.Revision : null, Catalog?.Label, Catalog?.Revision }
        .FirstOrDefault(part => !string.IsNullOrWhiteSpace(part)) ?? "Local copy";

    public string Subtitle
    {
        get
        {
            string? revision = Catalog?.Revision;
            if (revision == DisplayName)
                revision = null;
            else if (int.TryParse(revision, out _))
                revision = $"Revision {revision}";
            return string.Join(" · ", new[] { Catalog?.Label, revision, CopyLabel }
                .Where(part => !string.IsNullOrWhiteSpace(part) && part != DisplayName).Distinct());
        }
    }

    public (bool RecordedHere, bool PlayFromHere) VideoIndicators(IReadOnlyList<NesCatalogVideo>? videos)
    {
        bool source = false, replay = false;
        foreach (var video in videos ?? [])
        {
            if (video?.System is null || video.System != Catalog?.System)
                continue;
            source |= video.Id is { Length: > 0 } id && Catalog.RecordedVideoIds?.Contains(id) == true;
            if (!replay && RecordingFor(video.Id, video.IsSample).Id is not null)
                replay = NesPlaythrough.FromVideo(video) is not null;
        }
        return (source, replay);
    }

    internal (NesLibraryGame? Game, string? Id) RecordingFor(string? videoId, bool isSample)
    {
        if (isSample || string.IsNullOrEmpty(videoId))
            return default;
        // A 7800 header sets the mapper and timing. A payload-only match cannot establish replay compatibility.
        if (LocalGame?.System == GameSystem.Atari7800 && Catalog?.Files?.Any(file =>
            string.Equals(file?.Sha1, LocalGame.FileSha1, StringComparison.OrdinalIgnoreCase)) != true)
            return default;
        var match = Catalog?.Recordings?.FirstOrDefault(recording =>
            recording is { Id.Length: > 0 } && recording.VideoId == videoId);
        if (match is null)
            return default;
        if (Catalog?.System != GameSystem.Amiga.Key())
            return (LocalGame, match.Id);

        if (match.AmigaSetup is not { } setup || !setup.IsValid())
            return default;
        var disks = setup.DiskSha1s!;
        var boot = OwnedFiles.FirstOrDefault(game => game.System == GameSystem.Amiga && game.FileSha1 == disks[0]);
        if (boot is null || disks.Skip(1).Any(hash => InstalledAmigaRecordingDisks?.Contains(hash) != true &&
            !OwnedFiles.Any(game => game.System == GameSystem.Amiga && game.FileSha1 == hash)))
            return default;
        return (boot, match.Id);
    }

    public string SystemLabel => LocalGame?.System.Label() ?? GameSystems.LabelForKey(Catalog?.System);
}

public enum NesCatalogState { NotLookedUp, NotFound, Unavailable, Found }

public sealed record NesGameDetails(NesGamePage? Catalog, string? GameId, IReadOnlyList<NesReleaseDetails> Releases,
    NesReleaseDetails Default, NesCatalogState CatalogState)
{
    public bool HasExplicitDefault { get; init; }
    public string Title => string.IsNullOrWhiteSpace(Catalog?.Title) ? Default.LocalGame!.Title : Catalog.Title;
    public GameSystem System => Default.LocalGame?.System ?? GameSystem.Nes;
    public bool ShowVerifiedChip => Default.DeviceResult?.Status == "works";
    public int OwnedReleaseCount => Releases.Where(row => row.LocalGame is not null)
        .DistinctBy<NesReleaseDetails, (NesCatalogRelease?, string?)>(row =>
            row.Catalog is { Files: not null } catalog ? (catalog, null) : (null, row.LocalGame!.FileSha1)).Count();
    public NesPlaythroughs GetPlaythroughs() => NesPlaythroughs.For(this);
    public AllTimeRank? AllTimeRank => AllTimeRanking.Find(GameId);
    public DateTimeOffset? LastPlayed => Releases.Max(release => release.LastPlayed);

    public static NesGameDetails Local(NesLibraryGame game, NesCatalogState state = NesCatalogState.NotLookedUp,
        NesCatalogMatch? match = null)
    {
        var release = match is null ? null : new NesCatalogRelease(match.System, match.Region, match.Revision,
            string.IsNullOrWhiteSpace(match.Region) && string.IsNullOrWhiteSpace(match.Revision) ? game.Title : null,
            null, null, null, null);
        bool verified = match?.Status == "verified" && (game.System != GameSystem.Atari7800 || game.FileSha1 == match.Sha1);
        var row = new NesReleaseDetails(release, game, verified, null, game.LastPlayed);
        string? gameId = string.IsNullOrWhiteSpace(match?.GameId) ? null : match.GameId;
        return new NesGameDetails(null, gameId, [row], row, state);
    }

    internal static HashSet<string?> ReleaseChecksums(IEnumerable<NesCatalogRelease> releases, GameSystem system) =>
        releases.Where(release => release?.System == system.Key()).SelectMany(release => release.Files ?? [])
            .Select(file => file?.Sha1).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static string ReleaseChecksum(NesIdentity identity, HashSet<string?> knownChecksums) =>
        knownChecksums.Contains(identity.FileSha1) ? identity.FileSha1 : identity.CatalogSha1;

    internal static NesGameDetails? Resolve(NesLibraryGame opened, NesGamePage catalog, string gameId,
        IEnumerable<(NesLibraryGame Game, NesIdentity? Identity)> copies, string? savedDefault, bool steamDeck,
        bool openedVerified, IReadOnlySet<string> preferredAmigaDisks)
    {
        var releases = (catalog.Releases ?? []).Where(release => release is not null).ToArray();
        var checksumsBySystem = Enum.GetValues<GameSystem>().ToDictionary(system => system, system => ReleaseChecksums(releases, system));
        var installed = copies.Where(copy => copy.Identity is not null).ToArray();
        var byChecksum = installed.ToLookup(
            copy => (copy.Game.System.Key(), ReleaseChecksum(copy.Identity!, checksumsBySystem[copy.Game.System]).ToLowerInvariant()),
            copy => copy.Game);
        var installedAmigaDisks = installed.Where(copy => copy.Game.System == GameSystem.Amiga)
            .Select(copy => copy.Game.FileSha1).ToHashSet(StringComparer.Ordinal);
        var rows = new List<NesReleaseDetails>();
        NesReleaseDetails? openedRow = null, savedRow = null;
        foreach (var release in releases)
        {
            var owned = (release.Files ?? [])
                .Where(file => file?.Sha1 is not null)
                .SelectMany(file => byChecksum[(release.System ?? string.Empty, file.Sha1!.ToLowerInvariant())].Select(game =>
                    (Game: game, Exact: string.Equals(game.FileSha1, file.Sha1, StringComparison.OrdinalIgnoreCase),
                        Verified: file.Status == "verified")))
                .OrderByDescending(copy => copy.Game.FileSha1 == savedDefault)
                .ThenByDescending(copy => copy.Game.LastPlayed)
                .ThenByDescending(copy => copy.Verified)
                .ThenBy(copy => copy.Game.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(copy => copy.Game.FileSha1, StringComparer.Ordinal)
                .ToList();
            if (owned.Count > 0 && owned.All(copy => copy.Game.IsRetainedAmigaDisk))
                owned.Clear();
            var selected = owned.FirstOrDefault();
            var device = steamDeck ? release.Verification?.SteamDeck : release.Verification?.SteamMachine;
            if (release.System == GameSystem.Atari7800.Key() && owned.Count > 0)
            {
                var nameCounts = owned.ToLookup(copy => (copy.Game.Title, copy.Game.Extension));
                foreach (var copy in owned.DistinctBy(copy => copy.Game.FileSha1))
                {
                    // A payload match finds the release without establishing that its header configures the same hardware.
                    string? label = owned.Count > 1 ? copy.Game.Title + copy.Game.DisplayExtension : null;
                    if (nameCounts[(copy.Game.Title, copy.Game.Extension)].Count() > 1)
                        label += $" · {copy.Game.FileSha1[..6]}";
                    var exactRow = new NesReleaseDetails(release, copy.Game, copy.Exact && copy.Verified,
                        copy.Exact ? device : null, copy.Game.LastPlayed)
                    {
                        CopyLabel = label,
                    };
                    rows.Add(exactRow);
                    if (copy.Game.FileSha1 == opened.FileSha1)
                        openedRow ??= exactRow;
                    if (copy.Game.FileSha1 == savedDefault)
                        savedRow ??= exactRow;
                }
                continue;
            }
            var amigaDisks = AmigaDiskSet.Resolve(release, owned.Select(copy => copy.Game), preferredAmigaDisks,
                installed.Select(copy => copy.Game), releases);
            var preferredDisk = amigaDisks?.BootDisk ?? amigaDisks?.Slots
                .Select(slot => slot.OwnedFiles.FirstOrDefault()).FirstOrDefault(file => file is not null);
            if (preferredDisk is not null)
                selected = owned.First(copy => copy.Game.FileSha1 == preferredDisk.FileSha1);
            bool verified = amigaDisks is null ? selected.Verified : amigaDisks.Slots.All(slot => slot.PreferredIsVerified);
            var row = new NesReleaseDetails(release, selected.Game, verified, device,
                owned.Max(copy => copy.Game.LastPlayed))
            {
                AmigaDisks = amigaDisks,
                OwnedFiles = owned.Select(copy => copy.Game).DistinctBy(copy => copy.FileSha1).ToArray(),
                InstalledAmigaRecordingDisks = release.System == GameSystem.Amiga.Key() ? installedAmigaDisks : null,
            };
            rows.Add(row);
            if (owned.Any(copy => copy.Game.FileSha1 == opened.FileSha1))
                openedRow ??= row;
            if (row.OwnedFiles.Any(copy => copy.FileSha1 == savedDefault))
                savedRow ??= row;
        }

        // The file match can outlive its release in the cached game document.
        if (openedRow is null && !opened.IsRetainedAmigaDisk)
        {
            openedRow = new NesReleaseDetails(null, opened, openedVerified, null, opened.LastPlayed);
            rows.Add(openedRow);
        }
        openedRow ??= rows.FirstOrDefault(row => row.LocalGame is not null);
        if (openedRow is null)
            return null;

        return new NesGameDetails(catalog, gameId, rows.OrderByDescending(row => row.LocalGame is not null).ToArray(),
            savedRow ?? openedRow, NesCatalogState.Found);
    }
}

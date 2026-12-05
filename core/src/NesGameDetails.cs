namespace Arcadary.Core;

public sealed record NesReleaseDetails(NesCatalogRelease? Catalog, NesLibraryGame? LocalGame,
    bool VerifiedCopy, NesCatalogVerificationResult? DeviceResult, DateTimeOffset? LastPlayed)
{
    public IReadOnlyList<NesLibraryGame> OwnedFiles { get; init; } = LocalGame is null ? [] : [LocalGame];
    internal string? CopyLabel { get; init; }

    public string Label => string.Join(" · ", new[] { Catalog?.Region, Catalog?.Revision, Catalog?.Label, CopyLabel }
        .Where(part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } label ? label : "Local copy";

    public string SystemLabel => LocalGame?.System.Label() ?? Catalog?.System switch
    {
        "atari7800" => GameSystem.Atari7800.Label(),
        "atari2600" => GameSystem.Atari2600.Label(),
        { Length: > 0 } key => key.ToUpperInvariant(),
        _ => GameSystem.Nes.Label(),
    };
}

public enum NesCatalogState { NotLookedUp, NotFound, Unavailable, Found }

public sealed record NesGameDetails(NesGamePage? Catalog, string? GameId, IReadOnlyList<NesReleaseDetails> Releases,
    NesReleaseDetails Default, NesCatalogState CatalogState)
{
    public string Title => string.IsNullOrWhiteSpace(Catalog?.Title) ? Default.LocalGame!.Title : Catalog.Title;
    public GameSystem System => Default.LocalGame?.System ?? GameSystem.Nes;
    public bool ShowVerifiedChip => Default.DeviceResult?.Status == "works";
    public int OwnedReleaseCount => Releases.Where(row => row.LocalGame is not null)
        .DistinctBy<NesReleaseDetails, (NesCatalogRelease?, string?)>(row =>
            row.Catalog is { Files: not null } catalog ? (catalog, null) : (null, row.LocalGame!.FileSha1)).Count();
    public NesPlaythrough? Playthrough => NesPlaythrough.Select(Catalog?.Videos, Default.Catalog?.System);

    /// <summary>The recording that recreates the playthrough on the default release's local copy, if there is one.</summary>
    public string? PlaythroughRecordingId => Default.LocalGame?.System == GameSystem.Nes &&
        Playthrough is { IsSample: false, VideoId: { Length: > 0 } video }
        ? Default.Catalog?.Recordings?.FirstOrDefault(recording => recording?.VideoId == video && recording.Id is { Length: > 0 })?.Id
        : null;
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

    internal static NesGameDetails Resolve(NesLibraryGame opened, NesGamePage catalog, string gameId,
        IEnumerable<(NesLibraryGame Game, NesIdentity? Identity)> copies, string? savedDefault, bool steamDeck,
        bool openedVerified)
    {
        var releases = (catalog.Releases ?? []).Where(release => release is not null).ToArray();
        var checksumsBySystem = Enum.GetValues<GameSystem>().ToDictionary(system => system, system => ReleaseChecksums(releases, system));
        var byChecksum = copies.Where(copy => copy.Identity is not null).ToLookup(
            copy => (copy.Game.System.Key(), ReleaseChecksum(copy.Identity!, checksumsBySystem[copy.Game.System]).ToLowerInvariant()),
            copy => copy.Game);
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
                .ThenByDescending(copy => copy.Game.FileSha1 == opened.FileSha1)
                .ThenByDescending(copy => copy.Verified)
                .ThenByDescending(copy => copy.Game.LastPlayed)
                .ToList();
            var selected = owned.FirstOrDefault();
            var device = steamDeck ? release.Verification?.SteamDeck : release.Verification?.SteamMachine;
            if (release.System == GameSystem.Atari7800.Key() && owned.Count > 0)
            {
                var nameCounts = owned.ToLookup(copy => (copy.Game.Title, copy.Game.Extension));
                foreach (var copy in owned.DistinctBy(copy => copy.Game.FileSha1))
                {
                    // A payload match finds the release without establishing that its header configures the same hardware.
                    string? label = owned.Count > 1 ? copy.Game.Title + copy.Game.Extension : null;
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
            var row = new NesReleaseDetails(release, selected.Game, selected.Verified, device,
                owned.Max(copy => copy.Game.LastPlayed))
            {
                OwnedFiles = owned.Select(copy => copy.Game).DistinctBy(copy => copy.FileSha1).ToArray(),
            };
            rows.Add(row);
            if (owned.Any(copy => copy.Game.FileSha1 == opened.FileSha1))
                openedRow ??= row;
            if (row.LocalGame?.FileSha1 is { } checksum && checksum == savedDefault)
                savedRow ??= row;
        }

        // The file match can outlive its release in the cached game document.
        if (openedRow is null)
        {
            openedRow = new NesReleaseDetails(null, opened, openedVerified, null, opened.LastPlayed);
            rows.Add(openedRow);
        }

        return new NesGameDetails(catalog, gameId, rows.OrderByDescending(row => row.LocalGame is not null).ToArray(),
            savedRow ?? openedRow, NesCatalogState.Found);
    }
}

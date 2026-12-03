namespace Arcadary.Core;

public sealed record NesReleaseDetails(NesCatalogRelease? Catalog, NesLibraryGame? LocalGame,
    bool VerifiedCopy, NesCatalogVerificationResult? DeviceResult, DateTimeOffset? LastPlayed)
{
    public IReadOnlyList<NesLibraryGame> OwnedFiles { get; init; } = LocalGame is null ? [] : [LocalGame];

    public string Label => string.Join(" · ", new[] { Catalog?.Region, Catalog?.Revision, Catalog?.Label }
        .Where(part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } label ? label : "Local copy";
}

public enum NesCatalogState { NotLookedUp, NotFound, Unavailable, Found }

public sealed record NesGameDetails(NesGamePage? Catalog, string? GameId, IReadOnlyList<NesReleaseDetails> Releases,
    NesReleaseDetails Default, NesCatalogState CatalogState)
{
    public string Title => string.IsNullOrWhiteSpace(Catalog?.Title) ? Default.LocalGame!.Title : Catalog.Title;
    public bool ShowVerifiedChip => Default.DeviceResult?.Status == "works";
    public NesPlaythrough? Playthrough => NesPlaythrough.Select(Catalog?.Videos, Default.Catalog?.System);

    /// <summary>The recording that recreates the playthrough on the default release's local copy, if there is one.</summary>
    public string? PlaythroughRecordingId => Default.LocalGame is not null && Playthrough?.VideoId is { Length: > 0 } video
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
        var row = new NesReleaseDetails(release, game, match?.Status == "verified", null, game.LastPlayed);
        string? gameId = string.IsNullOrWhiteSpace(match?.GameId) ? null : match.GameId;
        return new NesGameDetails(null, gameId, [row], row, state);
    }

    internal static HashSet<string?> ReleaseChecksums(IEnumerable<NesCatalogRelease> releases) =>
        releases.Where(release => release?.System == "nes").SelectMany(release => release.Files ?? [])
            .Select(file => file?.Sha1).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static string ReleaseChecksum(NesIdentity identity, HashSet<string?> knownChecksums) =>
        knownChecksums.Contains(identity.FileSha1) ? identity.FileSha1 : identity.CatalogSha1;

    internal static NesGameDetails Resolve(NesLibraryGame opened, NesGamePage catalog, string gameId,
        IEnumerable<(NesLibraryGame Game, NesIdentity? Identity)> copies, string? savedDefault, bool steamDeck,
        bool openedVerified)
    {
        var releases = (catalog.Releases ?? []).Where(release => release is not null).ToArray();
        var releaseChecksums = ReleaseChecksums(releases);
        var byChecksum = copies.Where(copy => copy.Identity is not null).ToLookup(
            copy => ReleaseChecksum(copy.Identity!, releaseChecksums),
            copy => copy.Game, StringComparer.OrdinalIgnoreCase);
        var rows = new List<NesReleaseDetails>();
        NesReleaseDetails? openedRow = null, savedRow = null;
        foreach (var release in releases)
        {
            var files = release.System == "nes" ? release.Files : null;
            var owned = (files ?? [])
                .Where(file => file?.Sha1 is not null)
                .SelectMany(file => byChecksum[file.Sha1!].Select(game => (Game: game, Verified: file.Status == "verified")))
                .OrderByDescending(copy => copy.Game.FileSha1 == savedDefault)
                .ThenByDescending(copy => copy.Game.FileSha1 == opened.FileSha1)
                .ThenByDescending(copy => copy.Verified)
                .ThenByDescending(copy => copy.Game.LastPlayed)
                .ToList();
            var selected = owned.FirstOrDefault();
            var device = steamDeck ? release.Verification?.SteamDeck : release.Verification?.SteamMachine;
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

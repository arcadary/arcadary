namespace Arcadary.Core;

public sealed record NesCatalogLookup(NesCatalogMatch File, NesGamePage? Game, bool IsCached, bool IsExactFile = false)
{
    public NesCatalogRelease? MatchedRelease => Game?.Releases?.FirstOrDefault(release =>
        release?.System == "nes" && release.Files?.Any(file => file?.Sha1 == File.Sha1) is true);
}

public sealed record NesCatalogMatch(string? Sha1, string? Status, string? System, string? Region, string? Revision, string? GameId);

public sealed record NesGamePage(
    string? Id, string? Title, string? Developer, string? Genre, int? Players,
    string? About, string? Impact, string? Significance, int? Year, NesCatalogPicture? CoverPicture,
    IReadOnlyList<NesCatalogRelease>? Releases, IReadOnlyList<NesCatalogPicture>? Pictures,
    IReadOnlyList<NesCatalogVideo>? Videos);

public sealed record NesCatalogPicture(
    string? System, string? Kind, int? Position, int? Width, int? Height, string? Licence, string? Url);

public sealed record NesCatalogRelease(
    string? System, string? Region, string? Revision, string? Label, int? Year, string? Publisher,
    IReadOnlyList<NesCatalogFile>? Files, NesCatalogVerification? Verification);

public sealed record NesCatalogFile(string? Sha1, string? Status);

public sealed record NesCatalogVerification(
    NesCatalogVerificationResult? Emulator, NesCatalogVerificationResult? SteamMachine, NesCatalogVerificationResult? SteamDeck);

public sealed record NesCatalogVerificationResult(string? Status, string? Reason, string? CoreVersion, DateTimeOffset? TestedAt);

public sealed record NesCatalogVideo(
    string? Id, string? System, string? Kind, string? Title, int? Position, int? Duration,
    IReadOnlyList<NesCatalogChapter>? Chapters, string? Url);

public sealed record NesCatalogChapter(double? Start, string? Title, string? Url);

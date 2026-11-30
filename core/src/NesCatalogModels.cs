namespace Arcadary.Core;

/// <summary>Catalog details for an imported file. A headerless match does not verify the exact file.</summary>
public sealed record NesCatalogGame(NesGameDetails Details, string FileStatus, bool IsExactFile, NesCatalogRelease? MatchedRelease)
{
    public string GameId => Details.Id;
    public string Title => Details.Title;
}

public sealed record NesGameDetails(
    string Id, string Title, int? Year, string? Developer, string? Genre, int? Players,
    string? About, string? Impact, string? Significance, NesCatalogPicture? CoverPicture,
    IReadOnlyList<NesCatalogRelease> Releases, IReadOnlyList<NesCatalogPicture> Pictures,
    IReadOnlyList<NesCatalogVideo> Videos);

public sealed record NesCatalogRelease(
    string System, string? Region, string? Revision, string? Label, int? Year, string? Publisher,
    IReadOnlyList<NesCatalogFile> Files, NesCatalogVerification Verification);

public sealed record NesCatalogFile(string Sha1, string Status);

public sealed record NesCatalogVerification(
    NesCatalogDeviceResult Emulator, NesCatalogDeviceResult SteamMachine, NesCatalogDeviceResult SteamDeck);

public sealed record NesCatalogDeviceResult(string Status, string? Reason, string? CoreVersion, DateTimeOffset? TestedAt);

public sealed record NesCatalogPicture(
    string System, string Kind, int Position, int Width, int Height, string Licence, string Url);

public sealed record NesCatalogVideo(
    string Id, string System, string Kind, string Title, int Position, int Duration,
    string Url, IReadOnlyList<NesCatalogChapter> Chapters);

public sealed record NesCatalogChapter(double Start, string Title);

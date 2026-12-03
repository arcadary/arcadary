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
    public IEnumerable<NesCatalogPicture> GalleryPicturesFor(GameSystem system) =>
        GalleryPictures.Where(picture => PictureMatchesSystem(picture, system));

    public NesCatalogPicture? LibraryPictureFor(GameSystem system) =>
        CoverPicture is { Url.Length: > 0 } cover && PictureMatchesSystem(cover, system)
            ? cover : GalleryPicturesFor(system).FirstOrDefault();

    public NesCatalogPicture? DetailsPictureFor(GameSystem system) =>
        GalleryPicturesFor(system).FirstOrDefault(picture => picture.Kind == "title") ?? LibraryPictureFor(system);

    private static bool PictureMatchesSystem(NesCatalogPicture picture, GameSystem system) =>
        picture.System == system.Key() || (picture.System is null && system == GameSystem.Nes);

    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<NesCatalogPicture> GalleryPictures => (Pictures ?? [])
        .Where(picture => picture is not null && !string.IsNullOrWhiteSpace(picture.Url))
        .OrderBy(picture => picture.Kind != "title")
        .ThenBy(picture => picture.Position ?? int.MaxValue);

    [System.Text.Json.Serialization.JsonIgnore]
    public NesCatalogPicture? LibraryPicture =>
        !string.IsNullOrWhiteSpace(CoverPicture?.Url) ? CoverPicture : GalleryPictures.FirstOrDefault();

    [System.Text.Json.Serialization.JsonIgnore]
    public NesCatalogPicture? DetailsPicture => GalleryPictures.FirstOrDefault(picture => picture.Kind == "title") ?? LibraryPicture;
}

public sealed record NesCatalogPicture(
    string? System, string? Kind, int? Position, int? Width, int? Height, string? Licence, string? Url);

public sealed record NesCatalogControl(string? Button, string? Action, string? Detail);

public sealed record NesCatalogRelease(
    string? System, string? Region, string? Revision, string? Label, int? Year, string? Publisher,
    IReadOnlyList<NesCatalogFile>? Files, NesCatalogVerification? Verification,
    IReadOnlyList<NesCatalogRecording>? Recordings = null)
{
    public IReadOnlyDictionary<string, string>? InputOverrides { get; init; }
}

public sealed record NesCatalogFile(string? Sha1, string? Status);

/// <summary>Published inputs that recreate a playthrough video on this release.</summary>
public sealed record NesCatalogRecording(string? Id, string? VideoId);

public sealed record NesCatalogVerification(
    NesCatalogVerificationResult? Emulator, NesCatalogVerificationResult? SteamMachine, NesCatalogVerificationResult? SteamDeck);

public sealed record NesCatalogVerificationResult(string? Status, string? Reason, string? CoreVersion, DateTimeOffset? TestedAt);

public sealed record NesCatalogVideo(
    string? Id, string? System, string? Kind, string? Title, int? Position, int? Duration,
    IReadOnlyList<NesCatalogChapter>? Chapters);

public sealed record NesCatalogChapter(double? Start, string? Title, string? Url);

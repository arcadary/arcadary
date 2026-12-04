namespace Arcadary.Core;

public sealed record NesPlaythroughChapter(double Start, string Title, string Url);

public sealed class NesPlaythrough
{
    public string? VideoId { get; }
    public bool IsSample { get; }
    public IReadOnlyList<NesPlaythroughChapter> Chapters { get; }

    private NesPlaythrough(NesCatalogVideo video, IReadOnlyList<NesPlaythroughChapter> chapters) =>
        (VideoId, IsSample, Chapters) = (video.Id, video.IsSample, chapters);

    internal static NesPlaythrough? Select(IReadOnlyList<NesCatalogVideo>? videos, string? system)
    {
        if (videos is null || string.IsNullOrWhiteSpace(system))
            return null;

        foreach (var video in videos.Where(video => video?.System == system)
            .OrderBy(video => video.Position ?? int.MaxValue))
        {
            var chapters = new List<NesPlaythroughChapter>();
            foreach (var chapter in video.Chapters ?? [])
            {
                if (chapter is { Start: >= 0 and <= int.MaxValue and var start, Url: { } url } &&
                    NesCatalog.TryGetMediaUri(url, out var uri) &&
                    uri.AbsolutePath.EndsWith(".webm", StringComparison.OrdinalIgnoreCase))
                    chapters.Add(new NesPlaythroughChapter(start, chapter.Title ?? string.Empty, url));
            }
            if (chapters.Count != 0)
                return new NesPlaythrough(video, chapters.OrderBy(chapter => chapter.Start).ToArray());
        }
        return null;
    }
}

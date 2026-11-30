namespace Arcadary.Core;

public sealed class NesPlaythrough
{
    public IReadOnlyList<NesCatalogChapter> Chapters { get; }

    private NesPlaythrough(IReadOnlyList<NesCatalogChapter> chapters) => Chapters = chapters;

    internal static NesPlaythrough? Select(IReadOnlyList<NesCatalogVideo>? videos, string? system)
    {
        if (videos is null || string.IsNullOrWhiteSpace(system))
            return null;

        foreach (var video in videos.Where(video => video?.System == system)
            .OrderBy(video => video.Position ?? int.MaxValue))
        {
            var chapters = new List<NesCatalogChapter>();
            foreach (var chapter in video.Chapters ?? [])
            {
                if (chapter is { Start: >= 0 and <= int.MaxValue, Url: { } url } &&
                    NesCatalog.TryGetMediaUri(url, out var uri) &&
                    uri.AbsolutePath.EndsWith(".webm", StringComparison.OrdinalIgnoreCase))
                    chapters.Add(chapter);
            }
            if (chapters.Count != 0)
                return new NesPlaythrough(chapters.OrderBy(chapter => chapter.Start).ToArray());
        }
        return null;
    }
}

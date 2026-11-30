namespace Arcadary.Core;

public sealed record NesPlaythroughChapter(double Start, string? Title, string Url);

public sealed class NesPlaythrough
{
    public IReadOnlyList<NesPlaythroughChapter> Chapters { get; }

    private NesPlaythrough(IReadOnlyList<NesPlaythroughChapter> chapters) => Chapters = chapters;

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
                if (chapter is { Start: >= 0 and <= int.MaxValue, Url: { } url } &&
                    NesCatalog.TryGetMediaUri(url, out var uri) &&
                    uri.AbsolutePath.EndsWith(".ogv", StringComparison.OrdinalIgnoreCase))
                    chapters.Add(new NesPlaythroughChapter(chapter.Start.Value, chapter.Title, url));
            }
            if (chapters.Count != 0)
                return new NesPlaythrough(chapters.OrderBy(chapter => chapter.Start).ToArray());
        }
        return null;
    }

    public int? NextChapter(int current) =>
        current >= 0 && current < Chapters.Count - 1 ? current + 1 : null;

    public static double SeekPosition(double position, double offset, double length) =>
        // Theora rejects seeks at the exact stream length.
        length > 0 ? Math.Clamp(position + offset, 0, Math.BitDecrement(length)) : 0;
}

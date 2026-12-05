namespace Arcadary.Core;

public sealed record NesPlaythroughChapter(double Start, string Title, string Url);

public sealed record NesPlaythroughSystem(string Key, NesPlaythrough Video, NesLibraryGame? RecordingGame, string? RecordingId)
{
    public string Label { get; init; } = GameSystems.LabelForKey(Key);
}

public sealed record NesPlaythroughs(IReadOnlyList<NesPlaythroughSystem> Systems, int StartIndex, string? MissingDefaultSystemLabel)
{
    internal static NesPlaythroughs For(NesGameDetails details)
    {
        var videos = details.Catalog?.Videos ?? [];
        string defaultSystem = details.Default.LocalGame?.System.Key() ?? details.Default.Catalog?.System ?? details.System.Key();
        var systems = new List<NesPlaythroughSystem>();
        foreach (var group in videos.Where(video => video?.System is not null).GroupBy(video => video.System!))
        {
            string key = group.Key;
            var owned = details.Releases.Where(release => release.LocalGame?.System.Key() == key)
                .OrderByDescending(release => release == details.Default).ToArray();
            if (owned.Length == 0)
                continue;

            var playable = group.OrderBy(video => video.Position ?? int.MaxValue)
                .Select(NesPlaythrough.FromVideo).OfType<NesPlaythrough>().ToArray();
            for (int index = 0; index < playable.Length; index++)
            {
                var video = playable[index];
                var recording = owned.Select(release => FindRecording(release, video))
                    .FirstOrDefault(match => match.Id is not null);
                string label = GameSystems.LabelForKey(key);
                if (playable.Length > 1)
                {
                    string title = string.IsNullOrWhiteSpace(video.Title) ? $"Video {index + 1}" : video.Title;
                    label = $"{label} · {title}";
                }
                systems.Add(new NesPlaythroughSystem(key, video, recording.Game, recording.Id) { Label = label });
            }
        }

        int preferred = systems.FindIndex(system => system.Key == defaultSystem);
        string? missing = preferred < 0 && systems.Count > 0 && systems.All(choice => choice.Key == systems[0].Key)
            ? GameSystems.LabelForKey(defaultSystem) : null;
        return new NesPlaythroughs(systems.AsReadOnly(), systems.Count == 0 ? -1 : Math.Max(0, preferred), missing);
    }

    private static (NesLibraryGame? Game, string? Id) FindRecording(NesReleaseDetails release, NesPlaythrough video)
    {
        if (release.LocalGame is not { } game ||
            video is not { IsSample: false, VideoId.Length: > 0 })
            return default;

        // A 7800 header controls the mapper and timing. A payload-only match can identify the
        // game for browsing, but the file used for replay must be one listed on the release.
        if (game.System == GameSystem.Atari7800 && release.Catalog?.Files?.Any(file =>
            string.Equals(file?.Sha1, game.FileSha1, StringComparison.OrdinalIgnoreCase)) != true)
            return default;

        var recording = release.Catalog?.Recordings?.FirstOrDefault(recording =>
            recording is { Id.Length: > 0 } && recording.VideoId == video.VideoId);
        return recording is null ? default : (game, recording.Id);
    }
}

public sealed class NesPlaythrough
{
    public string? VideoId { get; }
    public string? Title { get; }
    public bool IsSample { get; }
    public IReadOnlyList<NesPlaythroughChapter> Chapters { get; }

    private NesPlaythrough(NesCatalogVideo video, IReadOnlyList<NesPlaythroughChapter> chapters) =>
        (VideoId, Title, IsSample, Chapters) = (video.Id, video.Title, video.IsSample, chapters);

    public static int WindSpeed(float deflection)
    {
        int speed = Math.Abs(deflection) switch
        {
            >= 0.95f => 12,
            >= 0.75f => 8,
            >= 0.50f => 6,
            >= 0.25f => 4,
            _ => 0,
        };
        return deflection < 0 ? -speed : speed;
    }

    internal static NesPlaythrough? FromVideo(NesCatalogVideo video)
    {
        var chapters = new List<NesPlaythroughChapter>();
        foreach (var chapter in video.Chapters ?? [])
        {
            if (chapter is { Start: >= 0 and <= int.MaxValue and var start, Url: { } url } &&
                NesCatalog.TryGetMediaUri(url, out var uri) &&
                uri.AbsolutePath.EndsWith(".webm", StringComparison.OrdinalIgnoreCase))
                chapters.Add(new NesPlaythroughChapter(start, chapter.Title ?? string.Empty, url));
        }
        return chapters.Count == 0 ? null
            : new NesPlaythrough(video, chapters.OrderBy(chapter => chapter.Start).ToArray());
    }
}

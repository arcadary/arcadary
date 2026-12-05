namespace Arcadary.Core;

public sealed record NesPlaythroughChapter(double Start, string Title, string Url);

public sealed record NesPlaythroughSystem(string Key, NesPlaythrough Video, NesLibraryGame? RecordingGame, string? RecordingId)
{
    public string Label => GameSystems.LabelForKey(Key);
}

public sealed record NesPlaythroughs(IReadOnlyList<NesPlaythroughSystem> Systems, int StartIndex, string? MissingDefaultSystemLabel)
{
    internal static NesPlaythroughs For(NesGameDetails details)
    {
        var videos = details.Catalog?.Videos ?? [];
        string defaultSystem = details.Default.LocalGame?.System.Key() ?? details.Default.Catalog?.System ?? details.System.Key();
        var seen = new HashSet<string>();
        var systems = new List<NesPlaythroughSystem>();
        foreach (var entry in videos)
        {
            if (entry?.System is not { } key || !seen.Add(key) || NesPlaythrough.Select(videos, key) is not { } video)
                continue;

            // A system's video is offered only when a release for that system is on this machine.
            var owned = details.Releases.Where(release => release.LocalGame?.System.Key() == key).ToArray();
            if (owned.Length == 0)
                continue;

            // Keep the default release's recording rule. For another system, use an owned release with a matching recording.
            var recording = key == defaultSystem ? FindRecording(details.Default, video)
                : owned.Select(release => FindRecording(release, video)).FirstOrDefault(match => match.Id is not null);
            systems.Add(new NesPlaythroughSystem(key, video, recording.Game, recording.Id));
        }

        int preferred = systems.FindIndex(system => system.Key == defaultSystem);
        string? missing = preferred < 0 && systems.Count == 1 ? GameSystems.LabelForKey(defaultSystem) : null;
        return new NesPlaythroughs(systems.AsReadOnly(), systems.Count == 0 ? -1 : Math.Max(0, preferred), missing);
    }

    private static (NesLibraryGame? Game, string? Id) FindRecording(NesReleaseDetails release, NesPlaythrough video)
    {
        if (release.LocalGame is not { System: GameSystem.Nes } game ||
            video is not { IsSample: false, VideoId.Length: > 0 })
            return default;

        var recording = release.Catalog?.Recordings?.FirstOrDefault(recording =>
            recording is { Id.Length: > 0 } && recording.VideoId == video.VideoId);
        return recording is null ? default : (game, recording.Id);
    }
}

public sealed class NesPlaythrough
{
    public string? VideoId { get; }
    public bool IsSample { get; }
    public IReadOnlyList<NesPlaythroughChapter> Chapters { get; }

    private NesPlaythrough(NesCatalogVideo video, IReadOnlyList<NesPlaythroughChapter> chapters) =>
        (VideoId, IsSample, Chapters) = (video.Id, video.IsSample, chapters);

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

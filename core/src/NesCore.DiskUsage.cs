namespace Arcadary.Core;

public sealed record GameSystemDiskUsage(GameSystem System, int GameFileCount, long Bytes);

public sealed record DiskUsageReport(
    IReadOnlyList<GameSystemDiskUsage> GameFiles,
    long SavesBytes,
    long ResumeStatesBytes,
    long PlaythroughVideosBytes,
    long PicturesBytes,
    long GameInfoBytes,
    long MediaCacheLimitBytes,
    long AvailableFreeSpaceBytes)
{
    /// <summary>The bytes in the listed groups; settings and play history are left out.</summary>
    public long TotalBytes => GameFiles.Sum(system => system.Bytes) + SavesBytes + ResumeStatesBytes +
        PlaythroughVideosBytes + PicturesBytes + GameInfoBytes;
}

public sealed partial class NesCore
{
    /// <summary>Report installed releases, progress and service cache sizes in app data, with free space on its volume.</summary>
    public DiskUsageReport GetDiskUsage()
    {
        LibraryPath.RejectLink(_data);
        var data = new DirectoryInfo(_data);
        var games = new Dictionary<GameSystem, (int Count, long Bytes)>();
        var counted = new HashSet<string>(StringComparer.Ordinal);
        long saves = 0, resumes = 0, videos = 0, pictures = 0, gameInfo = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in data.Exists ? data.EnumerateFiles("*", options) : [])
        {
            long bytes;
            try { bytes = file.Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            string[] path = Path.GetRelativePath(_data, file.FullName).Split(Path.DirectorySeparatorChar, 3);
            switch (path[0])
            {
                case "library" when path.Length == 2 && LibraryFileInfo(file.Name) is { } game:
                    var system = GameSystems.ForExtension(game.Extension).LibraryGroup();
                    var usage = games.GetValueOrDefault(system);
                    games[system] = (usage.Count + (counted.Add(game.Sha1) ? 1 : 0), usage.Bytes + bytes);
                    break;
                case "saves" when path.Length > 1:
                    if (path.Length == 2 && file.Extension == ".state")
                        resumes += bytes;
                    else
                        saves += bytes;
                    break;
                case "cache" when path.Length == 3:
                    switch (path[1])
                    {
                        case NesCatalog.VideoDirectory: videos += bytes; break;
                        case NesCatalog.MediaDirectory: pictures += bytes; break;
                        case NesCatalog.DocumentsDirectory or NesCatalog.RecordingsDirectory or NesCatalog.GameFilesDirectory or
                            N64ReplayAnchors.CacheDirectory:
                            gameInfo += bytes;
                            break;
                    }
                    break;
            }
        }

        var gameFiles = games.OrderBy(game => game.Key)
            .Select(game => new GameSystemDiskUsage(game.Key, game.Value.Count, game.Value.Bytes)).ToArray();
        return new DiskUsageReport(Array.AsReadOnly(gameFiles), saves, resumes, videos, pictures, gameInfo,
            _catalog.MediaCacheLimitBytes, AvailableFreeSpace(data));
    }

    /// <summary>Clear cached playthrough videos that are free to delete, returning the bytes freed.</summary>
    public long ClearCachedVideos() => _catalog.ClearCachedVideos();

    /// <summary>Clear cached pictures that are free to delete, returning the bytes freed.</summary>
    public long ClearCachedPictures() => _catalog.ClearCachedPictures();

    private static long AvailableFreeSpace(DirectoryInfo directory)
    {
        // A fresh data directory may not exist yet. On Unix, query the existing path to include volumes mounted below /.
        while (!directory.Exists && directory.Parent is { } parent)
            directory = parent;
        return new DriveInfo(OperatingSystem.IsWindows() ? directory.Root.FullName : directory.FullName).AvailableFreeSpace;
    }
}

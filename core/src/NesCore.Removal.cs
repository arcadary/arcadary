using System.Diagnostics;
using System.Text;

namespace Arcadary.Core;

public sealed partial class NesCore
{
    // One batch under the library lock. Mirror the original layout so recovery needs no
    // serialized paths, and large discs can be staged without making another copy.
    private string PendingRemoval => Path.Combine(_data, ".arcadary-removing");
    private string CommittedRemoval => Path.Combine(_data, ".arcadary-removed");
    private string RemovedFavorites => Path.Combine(PendingRemoval, "favorites");

    private IEnumerable<string> RemovalDirectories =>
        new[] { SaveDirectory, Path.Combine(_data, "played"), Path.Combine(_data, "config"), DefaultReleaseDirectory }
            .Concat(Enum.GetValues<GameSystem>().Select(CoreSaveDirectory))
            .Append(LibraryDirectory);

    private void CheckRemovalPaths()
    {
        LibraryPath.RejectLink(_data);
        LibraryPath.RejectLink(PendingRemoval);
        LibraryPath.RejectLink(CommittedRemoval);
        LibraryPath.RejectLink(SettingsPath);
        foreach (string directory in RemovalDirectories)
            LibraryPath.RejectLink(directory);
    }

    private string StagedPath(string path) => Path.Combine(PendingRemoval, Path.GetRelativePath(_data, path));

    private void StageRemoval(HashSet<string> files, string[] paths, IReadOnlyList<string>? keptSharedDisks = null)
    {
        if (Directory.Exists(PendingRemoval) || Directory.Exists(CommittedRemoval))
            throw new IOException("Restart Arcadary to finish the previous removal.");

        Directory.CreateDirectory(PendingRemoval);
        try
        {
            foreach (string path in paths)
            {
                try { File.GetAttributes(path); }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { continue; }
                string staged = StagedPath(path);
                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                File.Move(path, staged, overwrite: true);
            }

            foreach (string hash in keptSharedDisks ?? [])
            {
                string marker = RetainedAmigaDiskPath(hash);
                LibraryPath.RejectLink(marker);
                if (File.Exists(marker))
                    continue;
                // Record each new marker before publishing it so an interrupted removal can undo it.
                string staged = Path.Combine(PendingRemoval, Path.GetFileName(marker));
                using (File.Create(staged)) { }
                File.Copy(staged, marker);
            }

            var settings = ReadSettings();
            if (settings.FavoriteGames is { } favorites && files.Overlaps(favorites))
            {
                AtomicFile.Write(RemovedFavorites, Encoding.UTF8.GetBytes(string.Join('\n', files.Intersect(favorites))));
                favorites.ExceptWith(files);
                WriteSettings(settings);
            }

            // This rename commits the entire batch. After it, only cleanup may be retried.
            Directory.Move(PendingRemoval, CommittedRemoval);
        }
        catch
        {
            RestoreRemoval();
            throw;
        }
        ClearCommittedRemoval();
    }

    private void RecoverRemoval()
    {
        if (!Directory.Exists(PendingRemoval) && !Directory.Exists(CommittedRemoval))
            return;

        CheckRemovalPaths();
        if (Directory.Exists(PendingRemoval))
            RestoreRemoval();
        ClearCommittedRemoval();
    }

    private void RestoreRemoval()
    {
        CheckRemovalPaths();
        // Restore progress before publishing cartridges. Never overwrite newer files.
        foreach (string directory in RemovalDirectories)
        {
            string staged = StagedPath(directory);
            LibraryPath.RejectLink(staged);
            if (!Directory.Exists(staged))
                continue;
            foreach (string file in Directory.EnumerateFiles(staged))
            {
                LibraryPath.RejectLink(file);
                File.Move(file, Path.Combine(directory, Path.GetFileName(file)));
            }
        }

        LibraryPath.RejectLink(RemovedFavorites);
        if (File.Exists(RemovedFavorites))
        {
            var settings = ReadSettings();
            var favorites = settings.FavoriteGames ?? [];
            int before = favorites.Count;
            favorites.UnionWith(File.ReadAllLines(RemovedFavorites).Select(GameChecksum.ValidateSha1));
            if (favorites.Count != before)
                WriteSettings(settings with { FavoriteGames = favorites });
            File.Delete(RemovedFavorites);
        }

        foreach (string staged in Directory.EnumerateFiles(PendingRemoval, "*" + RetainedAmigaDiskSuffix))
        {
            LibraryPath.RejectLink(staged);
            string marker = RetainedAmigaDiskPath(Path.GetFileNameWithoutExtension(staged));
            LibraryPath.RejectLink(marker);
            File.Delete(marker);
            File.Delete(staged);
        }

        // A crash during the atomic favorites write can leave a temporary file.
        // Never recursively delete a pending batch with unrecognized or unreadable saves.
        foreach (string temporary in Directory.EnumerateFiles(PendingRemoval, "favorites.*.tmp"))
            File.Delete(temporary);
        foreach (string directory in RemovalDirectories.Reverse())
        {
            string staged = StagedPath(directory);
            if (Directory.Exists(staged))
                Directory.Delete(staged);
        }
        Directory.Delete(PendingRemoval);
    }

    private void ClearCommittedRemoval()
    {
        try
        {
            if (Directory.Exists(CommittedRemoval))
                Directory.Delete(CommittedRemoval, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Arcadary will retry removal cleanup on startup.");
        }
    }
}

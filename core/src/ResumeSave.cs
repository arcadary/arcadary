namespace Arcadary.Core;

/// <summary>The rename of the staged state commits both files. Until then, the old battery
/// can be restored by rename, even when the disk has no space for another copy.</summary>
internal readonly record struct ResumeSave(string Prefix, string BatteryExtension = ".srm")
{
    internal string Battery => Prefix + BatteryExtension;
    internal string State => Prefix + ".state";
    internal string Staged => State + ".pending";
    internal string Backup => Prefix + ".rollback" + BatteryExtension;

    internal void Write(ReadOnlySpan<byte> state, ReadOnlySpan<byte> battery)
    {
        Recover();
        if (battery.IsEmpty)
        {
            AtomicFile.Write(State, state);
            return;
        }

        AtomicFile.Write(Staged, state);
        try
        {
            if (Exists(Battery))
                File.Move(Battery, Backup, overwrite: true);
            else
                AtomicFile.Write(Backup, []); // No battery existed before the first save.
            AtomicFile.Write(Battery, battery);
            File.Move(Staged, State, overwrite: true);
        }
        catch
        {
            Recover();
            throw;
        }

        // Publication succeeded. A leftover backup can also be discarded at next open.
        try { File.Delete(Backup); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // A failed stat must not be mistaken for an absent staging file and discard the backup.
    private static bool Exists(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.Directory) == 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal void Recover()
    {
        LibraryPath.RejectLink(Battery);
        LibraryPath.RejectLink(State);
        LibraryPath.RejectLink(Staged);
        LibraryPath.RejectLink(Backup);
        if (!Exists(Staged))
        {
            if (Exists(Backup))
                File.Delete(Backup);
            return;
        }

        if (Exists(Backup))
        {
            if (new FileInfo(Backup).Length == 0)
            {
                if (Exists(Battery))
                    File.Delete(Battery);
                File.Delete(Backup);
            }
            else
                File.Move(Backup, Battery, overwrite: true);
        }
        File.Delete(Staged);
    }
}

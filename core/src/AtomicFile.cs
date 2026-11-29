namespace Arcadary.Core;

internal static class AtomicFile
{
    internal static void Write(string path, ReadOnlySpan<byte> bytes, bool overwrite = true)
    {
        if (!overwrite && File.Exists(path))
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            try { File.Move(temporary, path, overwrite); }
            catch (IOException) when (!overwrite && File.Exists(path)) { }
        }
        finally { File.Delete(temporary); }
    }
}

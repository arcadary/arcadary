namespace Arcadary.Core;

internal static class AtomicFile
{
    internal static void Write(string path, ReadOnlySpan<byte> bytes, bool overwrite = true)
    {
        if (!overwrite && File.Exists(path))
            return;
        var temporary = TemporaryPath(path);
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            Publish(temporary, path, overwrite);
        }
        finally { File.Delete(temporary); }
    }

    internal static async Task WriteNewAsync(string path, Func<Stream, Task> write,
        object publishGate, Action afterPublish, CancellationToken cancellationToken)
    {
        var temporary = TemporaryPath(path);
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, useAsync: true))
            {
                await write(file).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }
            lock (publishGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Publish(temporary, path, overwrite: false);
                afterPublish();
            }
        }
        finally { File.Delete(temporary); }
    }

    private static string TemporaryPath(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path + "." + Guid.NewGuid().ToString("N") + ".tmp";
    }

    private static void Publish(string temporary, string path, bool overwrite)
    {
        try { File.Move(temporary, path, overwrite); }
        catch (IOException) when (!overwrite && File.Exists(path)) { }
    }
}

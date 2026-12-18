namespace Arcadary.Core;

public sealed class LibraryPathRedirectedException() : IOException(
    "Arcadary cannot use symbolic links for the library or its data. Use a folder without symbolic links.");

internal static class LibraryPath
{
    internal static void RejectLink(string path)
    {
        if (new FileInfo(path).LinkTarget is not null)
            throw new LibraryPathRedirectedException();
    }
}

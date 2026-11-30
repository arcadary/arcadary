using Godot;

namespace Arcadary.Client;

internal static class NativeLibraryPath
{
    internal static string BesideExecutable(string filename) =>
        Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, filename);
}

namespace Arcadary.LibraryCheck;

internal static class Program
{
    private const string Usage = "Usage: Arcadary.LibraryCheck --library PATH --cores DIR [--output DIR] [--system NAME] " +
        "[--game NAME] [--release SHA1] [--route NAME] [--chapter N] [--build TEXT]";
    private static readonly string[] Options =
        ["--library", "--cores", "--output", "--system", "--game", "--release", "--route", "--chapter", "--build"];

    private static int Main(string[] args)
    {
        var values = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i += 2)
        {
            if (!Options.Contains(args[i]) || i + 1 == args.Length)
                return Fail(Usage);
            values[args[i]] = args[i + 1];
        }
        if (!values.TryGetValue("--library", out string? library) || !values.TryGetValue("--cores", out string? cores))
            return Fail(Usage);
        library = Path.TrimEndingDirectorySeparator(ResolveDirectory(library));
        if (!Directory.Exists(library))
            return Fail($"{library} is not a folder.");
        int? chapter = null;
        if (values.TryGetValue("--chapter", out string? number))
        {
            if (!int.TryParse(number, out int parsed) || parsed < 1)
                return Fail(Usage);
            chapter = parsed;
        }
        string output = Path.TrimEndingDirectorySeparator(ResolveDirectory(values.GetValueOrDefault("--output") ??
            Path.Combine(Path.GetTempPath(), $"arcadary-library-check-{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}")));
        string temp = ResolveDirectory(Path.GetTempPath());
        if (IsWithin(output, library) || IsWithin(temp, library))
            return Fail("The report and temporary files must be outside the library.");

        var report = VerifiedLibrary.Run(new LibraryCheckOptions(library, Path.GetFullPath(cores), values.GetValueOrDefault("--system"),
            values.GetValueOrDefault("--game"), values.GetValueOrDefault("--release")?.ToLowerInvariant(),
            values.GetValueOrDefault("--route"), chapter));
        string? build = values.GetValueOrDefault("--build");
        Directory.CreateDirectory(output);
        WriteReport(output, "library-check.json", report.ToJson(build));
        WriteReport(output, "library-check.md", report.ToMarkdown(build));
        foreach (var result in report.Results.Where(result => result.Outcome is Outcome.Fail or Outcome.MissingEvidence))
            Console.WriteLine($"{LibraryReport.Name(result.Outcome)}: {result.System} / {result.Game} / {result.Release ?? result.Sha1} " +
                $"({result.Route}) {result.Check}: {result.Detail}");
        Console.WriteLine(string.Join(", ", report.Totals.Select(total => $"{total.Count} {LibraryReport.Name(total.Outcome)}")) +
            $". Reports in {output}");
        return report.Green ? 0 : 1;
    }

    private static string ResolveDirectory(string path)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(path));
        if (directory.Parent is not { } parent)
            return directory.FullName;
        directory = new DirectoryInfo(Path.Combine(ResolveDirectory(parent.FullName), directory.Name));
        return directory.LinkTarget is not null && directory.ResolveLinkTarget(returnFinalTarget: true) is { } target
            ? ResolveDirectory(target.FullName)
            : directory.FullName;
    }

    private static bool IsWithin(string path, string folder) =>
        Path.EndsInDirectorySeparator(folder) || path == folder ||
        path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private static void WriteReport(string output, string name, string content)
    {
        string temporary = Path.Combine(output, $"{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (var writer = new StreamWriter(stream))
                writer.Write(content);
            File.Move(temporary, Path.Combine(output, name), overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}

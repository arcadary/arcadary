using System.Text;
using System.Text.Json.Nodes;

namespace Arcadary.LibraryCheck;

internal sealed record LibraryReport(string Library, IReadOnlyDictionary<string, string> Cores, IReadOnlyList<CheckResult> Results,
    IReadOnlyList<string> SkippedSystems)
{
    internal static readonly string[] NotCoveredYet =
    [
        "Controller mapping: physical inputs through the launcher, press, hold and release, shared bindings and Controls labels.",
        "Launcher behavior: grouping, defaults across systems, persistence, per-device status and the Releases icons.",
        "Video and catalog: published chapters, starts and durations against the approved cut.",
        "Header aliases of one release, each checked on its own.",
        "Releases that replay another release's recording through compatibility.json.",
        "RAM hashes: the launcher compares pictures only.",
        "Interior video positions, a live input injected after takeover, and restoring in a fresh process.",
        "Catalog input overrides: savepoint sessions here run with core defaults.",
    ];

    internal bool Green => Results.All(result => result.Outcome is Outcome.Pass or Outcome.NotApplicable);

    internal static string Name(Outcome outcome) => outcome switch
    {
        Outcome.Pass => "pass",
        Outcome.Fail => "fail",
        Outcome.MissingEvidence => "missing evidence",
        _ => "not applicable",
    };

    internal IEnumerable<(Outcome Outcome, int Count)> Totals => Enum.GetValues<Outcome>()
        .Select(outcome => (outcome, Results.Count(result => result.Outcome == outcome)));

    internal string ToJson(string? build)
    {
        var document = new JsonObject
        {
            ["library"] = Library,
            ["build"] = build,
            ["cores"] = new JsonObject(Cores.Select(core => KeyValuePair.Create(core.Key, (JsonNode?)core.Value))),
            ["totals"] = new JsonObject(Totals.Select(total => KeyValuePair.Create(Name(total.Outcome), (JsonNode?)total.Count))),
            ["skippedSystems"] = new JsonArray(SkippedSystems.Select(system => (JsonNode?)system).ToArray()),
            ["notCoveredYet"] = new JsonArray(NotCoveredYet.Select(item => (JsonNode?)item).ToArray()),
            ["results"] = new JsonArray(Results.Select(result => (JsonNode?)new JsonObject
            {
                ["system"] = result.System,
                ["game"] = result.Game,
                ["release"] = result.Release,
                ["sha1"] = result.Sha1,
                ["route"] = result.Route,
                ["check"] = result.Check,
                ["outcome"] = Name(result.Outcome),
                ["detail"] = result.Detail,
                ["rerun"] = result.Rerun,
            }).ToArray()),
        };
        return document.ToJsonString(new() { WriteIndented = true }) + "\n";
    }

    internal string ToMarkdown(string? build)
    {
        var text = new StringBuilder();
        text.AppendLine("# Verified library check").AppendLine();
        text.AppendLine($"- Library: `{Library}`");
        if (build is not null)
            text.AppendLine($"- Launcher build: `{build}`");
        foreach (var core in Cores)
            text.AppendLine($"- {core.Key} core: `{core.Value}`");
        if (SkippedSystems.Count > 0)
            text.AppendLine($"- Not checked, the launcher replays no recordings for: {string.Join(", ", SkippedSystems)}");
        text.AppendLine().AppendLine("| Outcome | Count |").AppendLine("| --- | ---: |");
        foreach (var (outcome, count) in Totals)
            text.AppendLine($"| {Name(outcome)} | {count} |");

        var attention = Results.Where(result => result.Outcome is Outcome.Fail or Outcome.MissingEvidence).ToList();
        if (attention.Count > 0)
        {
            text.AppendLine().AppendLine("## Failures and missing evidence");
            foreach (var result in attention)
            {
                text.AppendLine().AppendLine($"### {result.System} / {result.Game} / {Release(result)}: {result.Check}, {Name(result.Outcome)}")
                    .AppendLine().AppendLine(result.Detail);
                if (result.Rerun is not null)
                    text.AppendLine().AppendLine("```sh").AppendLine(result.Rerun).AppendLine("```");
            }
        }

        text.AppendLine().AppendLine("## Results").AppendLine()
            .AppendLine("| System | Game | Release | Check | Outcome | Detail |").AppendLine("| --- | --- | --- | --- | --- | --- |");
        foreach (var result in Results)
            text.AppendLine($"| {Cell(result.System)} | {Cell(result.Game)} | {Cell(Release(result))} | {result.Check} | " +
                $"{Name(result.Outcome)} | {Cell(result.Detail)} |");

        text.AppendLine().AppendLine("## Not covered yet").AppendLine();
        foreach (string item in NotCoveredYet)
            text.AppendLine($"- {item}");
        return text.ToString();
    }

    private static string Release(CheckResult result) =>
        (result.Release ?? result.Sha1) + (result.Route == VerifiedLibrary.MainRoute ? "" : $" (route {result.Route})");

    private static string Cell(string value) => value.Replace("|", "\\|").Replace("\n", " ");
}

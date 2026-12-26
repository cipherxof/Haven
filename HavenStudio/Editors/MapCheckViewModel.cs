using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.MapCheck;

namespace HavenStudio.Editors;

/// <summary>The list of what is wrong with the open map. It stays open while the user fixes things.</summary>
public sealed class MapCheckViewModel : StageListViewModel<MapCheckReport>
{
    private readonly IReadOnlyList<IMapCheck> _checks;

    /// <param name="checks">The default is all of them.</param>
    public MapCheckViewModel(MainWindowViewModel editors, IReadOnlyList<IMapCheck>? checks = null) : base(editors)
    {
        _checks = checks ?? MapChecker.Checks;
    }

    public IReadOnlyList<MapFinding> Findings { get; private set; } = [];

    private protected override (string Running, string NoStage, string Failed, string Outdated) Texts => (
        $"Checking {Editors.StageName}…",
        "Open a stage to check it.",
        "The map could not be checked:",
        "Another stage was opened. Check it to see its problems.");

    public void Show(MapFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        Show(finding.Target);
    }

    private protected override Task<MapCheckReport> FindAsync(MapSnapshot map, CancellationToken cancellationToken) =>
        Task.Run(() => MapChecker.Run(map, _checks, cancellationToken), cancellationToken);

    private protected override IReadOnlyList<SkippedCheck> GetSkipped(MapCheckReport report) => report.Skipped;

    private protected override void SetEntries(MapCheckReport? report) => Findings = report?.Findings ?? [];

    private protected override string Summarize(MapCheckReport report)
    {
        var stage = Editors.StageName;
        var problems = report.Findings.Count(finding => finding.IsProblem);
        var found = (problems, report.Findings.Count - problems) switch
        {
            (0, 0) => $"Nothing was found in {stage}.",
            (var count, 0) => $"{Count(count, "problem")} in {stage}.",
            (0, var count) => $"{Count(count, "warning")} in {stage}.",
            var (first, second) => $"{Count(first, "problem")} and {Count(second, "warning")} in {stage}."
        };
        return report.Skipped.Count == 0
            ? $"{found} All {report.Finished.Count} checks ran."
            : $"{found} {report.Finished.Count} of {report.Finished.Count + report.Skipped.Count} checks ran.";

        static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count:N0} {noun}s";
    }
}

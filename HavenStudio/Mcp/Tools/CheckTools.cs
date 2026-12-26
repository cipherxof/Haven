using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors;
using HavenStudio.Editors.MapCheck;
using ModelContextProtocol.Server;

namespace HavenStudio.Mcp.Tools;

public sealed class CheckTools(MapSession session)
{
    [McpServerTool(Name = "check_map", Title = "Check the map", ReadOnly = true, OpenWorld = false)]
    [Description("Looks for mistakes in the stage, with all unsaved changes: game modes without spawns, spawns without ground, missing models, textures and collision meshes, lights that reach nothing, broken navigation, scripts and GEOMs, and too much memory. It changes nothing. The maps of the game have almost none of these. It takes some seconds.")]
    public async Task<CheckReport> CheckMap(
        [Description("The most findings to return, up to 500. Problems come first.")] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var editors = session.Stage.Editors;
        var map = await MapSnapshot.TakeAsync(editors, cancellationToken)
            ?? throw new ToolException("The stage was closed. Use open_stage first.");
        var report = await Task.Run(() => MapChecker.Run(map, MapChecker.Checks, cancellationToken), cancellationToken);
        // The user of a window can open another stage in the meantime, and this tells the agent about it.
        var stage = session.Stage;
        return new CheckReport(
            report.Findings.Count(finding => finding.IsProblem),
            report.Findings.Count(finding => !finding.IsProblem),
            Arguments.Take(report.Findings.Select(finding => Describe(stage, finding)), limit).Items,
            report.Finished,
            report.Skipped);
    }

    private static FindingInfo Describe(OpenStage stage, MapFinding finding)
    {
        var info = new FindingInfo(finding.IsProblem ? "problem" : "warning", finding.Text);
        return finding.Target switch
        {
            MarkerTarget { Marker: var marker } => info with { Marker = stage.Markers.GetId(marker) },
            // A change of the script in the meantime makes all objects anew.
            ObjectTarget { Placement: var placement } when stage.Script.Placements.Contains(placement) =>
                info with { Object = stage.Objects.GetId(placement) },
            LightTarget { Light: var light } => info with { Light = stage.Ids.Lights.GetId(light) },
            NavigationTarget place => info with { Zone = place.Zone, Node = place.Node },
            _ => info
        };
    }
}

/// <param name="Severity">"problem" when it does not work in the game, "warning" when it is only likely a mistake.</param>
/// <param name="Object">The id for edit_object. The others are for the tools of their kind.</param>
public sealed record FindingInfo(
    string Severity,
    string Text,
    int? Object = null,
    int? Marker = null,
    int? Light = null,
    int? Zone = null,
    int? Node = null);

/// <param name="Checked">What was looked at.</param>
/// <param name="NotChecked">What was not, and why.</param>
public sealed record CheckReport(
    int Problems,
    int Warnings,
    IReadOnlyList<FindingInfo> Findings,
    IReadOnlyList<string> Checked,
    IReadOnlyList<SkippedCheck> NotChecked);

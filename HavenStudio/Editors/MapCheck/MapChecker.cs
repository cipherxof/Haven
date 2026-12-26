using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Serilog;

namespace HavenStudio.Editors.MapCheck;

/// <param name="Reason">Why it did not run.</param>
public sealed record SkippedCheck(string Name, string Reason);

/// <param name="Findings">Problems first.</param>
/// <param name="Finished">The checks that looked at the map.</param>
public sealed record MapCheckReport(
    IReadOnlyList<MapFinding> Findings, IReadOnlyList<string> Finished, IReadOnlyList<SkippedCheck> Skipped);

/// <summary>Runs all checks of a map.</summary>
public static class MapChecker
{
    private static readonly ILogger Log = Serilog.Log.ForContext(typeof(MapChecker));

    public static IReadOnlyList<IMapCheck> Checks { get; } =
    [
        new ScriptCheck(),
        new ModeSpawnCheck(),
        new SpawnPlaceCheck(),
        new ModelCheck(),
        new TextureCheck(),
        new CollisionMeshCheck(),
        new CollisionFileCheck(),
        new LightCheck(),
        new NavigationCheck(),
        new MemoryCheck()
    ];

    public static MapCheckReport Run(
        MapSnapshot map, IReadOnlyList<IMapCheck> checks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(checks);
        var findings = new List<MapFinding>();
        var finished = new List<string>();
        var skipped = new List<SkippedCheck>();
        foreach (var check in checks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = Run(check, map, cancellationToken);
            findings.AddRange(result.Findings);
            if (result.WhyNot is { } reason)
            {
                skipped.Add(new SkippedCheck(check.Name, reason));
            }
            else
            {
                finished.Add(check.Name);
            }
        }
        return new MapCheckReport(findings.OrderBy(finding => finding.Severity).ToArray(), finished, skipped);
    }

    /// <summary>A file that cannot be read stops only the checks that need it.</summary>
    private static MapCheckResult Run(IMapCheck check, MapSnapshot map, CancellationToken cancellationToken)
    {
        try
        {
            return check.Run(map, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                              or InvalidOperationException or NotSupportedException)
        {
            Log.Error(exception, "The check of {Check} failed", check.Name);
            return MapCheckResult.NotRun($"A file could not be read: {exception.Message}");
        }
    }
}

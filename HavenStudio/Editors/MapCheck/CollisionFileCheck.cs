using System.Threading;
using HavenStudio.Formats.Geo;

namespace HavenStudio.Editors.MapCheck;

/// <summary>Whether the game can find its way through the GEOM.</summary>
public sealed class CollisionFileCheck : IMapCheck
{
    public string Name => "Structure of the GEOM";

    public MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken)
    {
        if (map.Geometry is not { } geometry)
        {
            return MapCheckResult.NotRun("No GEOM is open.");
        }
        // One mistake often leads to many others, and none of them has a place on the map.
        return GeoStructureValidator.Validate(geometry).Issues is { Count: > 0 } issues
            ? new MapCheckResult(
            [
                new MapFinding(
                    FindingSeverity.Problem,
                    $"The structure of the GEOM has {(issues.Count == 1 ? "a mistake" : $"{issues.Count} mistakes")}, so the game can miss parts of the collision. The first is: {issues[0]}.")
            ])
            : new MapCheckResult([]);
    }
}

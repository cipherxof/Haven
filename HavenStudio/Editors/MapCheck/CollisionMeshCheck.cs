using System.Linq;
using System.Threading;

namespace HavenStudio.Editors.MapCheck;

/// <summary>Whether the GEOM has the collision meshes that objects refer to.</summary>
public sealed class CollisionMeshCheck : IMapCheck
{
    public string Name => "Collision of the objects";

    public MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken)
    {
        if (map.Geometry is not { } geometry)
        {
            return MapCheckResult.NotRun("No GEOM is open.");
        }
        var meshes = geometry.GeomRefs.Select(reference => reference.Hash).ToHashSet();
        return new MapCheckResult(map.Objects
            .Where(placed => placed.Collision is { } mesh && !meshes.Contains(mesh))
            .GroupBy(placed => (placed.Model, placed.Collision))
            .Select(group => new MapFinding(
                FindingSeverity.Warning,
                $"The GEOM lacks the collision 0x{group.Key.Collision:X6} of " +
                (group.Count() == 1 ? "an object" : $"{group.Count()} objects") +
                $" with the model {map.NameModel(group.Key.Model)}, so players walk through.",
                group.First().Target))
            .ToArray());
    }
}

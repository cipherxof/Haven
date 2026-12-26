using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using HavenStudio.Editors.GcxEditing;

namespace HavenStudio.Editors.MapCheck;

/// <summary>Whether players start on the ground, and not in the air or inside something.</summary>
public sealed class SpawnPlaceCheck : IMapCheck
{
    /// <summary>Some spawns of the game are up to 3 m above the ground.</summary>
    private const float HighestDrop = 4000;
    private const float Meter = 1000;

    public string Name => "Ground at the spawns";

    public MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken)
    {
        if (map.Markers == null || map.Geometry is not { } geometry)
        {
            return MapCheckResult.NotRun("No GEOM is open.");
        }
        if (map.Modes is not { Spawns.Count: > 0 } modes)
        {
            return MapCheckResult.NotRun("The script does not set the spawns of game modes.");
        }
        return new MapCheckResult(Find(
            modes.Spawns, map.Markers, map.ModeNames, PlayerCollision.Create(geometry, map.Objects), cancellationToken));
    }

    internal static IReadOnlyList<MapFinding> Find(
        IReadOnlyList<ModeSpawns> spawns,
        IReadOnlyList<MarkerCopy> markers,
        IReadOnlyDictionary<GameMode, string> modeNames,
        PlayerCollision collision,
        CancellationToken cancellationToken = default)
    {
        if (collision.IsEmpty)
        {
            return
            [
                new MapFinding(
                    FindingSeverity.Problem,
                    "The collision has no part that stops players, so they fall out of the map.")
            ];
        }
        // The first mode that a spawn is for says enough about it.
        var uses = spawns
            .SelectMany(list => list.Markers.Select(marker => (Marker: marker, list.Mode)))
            .DistinctBy(use => use.Marker)
            .ToDictionary(use => use.Marker, use => modeNames[use.Mode]);
        // Several modes often have spawns in the same place.
        return markers
            .Where(marker => marker.Position != null && uses.ContainsKey(marker.Hash))
            .GroupBy(marker => marker.Position!.Value)
            .SelectMany(place =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Check(collision, place.Key) is var (severity, text)
                    ? place.Select(marker => new MapFinding(
                        severity, $"{marker.Name} of {uses[marker.Hash]} {text}", new MarkerTarget(marker.Marker)))
                    : [];
            })
            .ToArray();
    }

    private static (FindingSeverity, string)? Check(PlayerCollision collision, OpenTK.Mathematics.Vector3 position)
    {
        if (collision.FindFloor(position) is not { } floor)
        {
            return (FindingSeverity.Problem, "has no ground below it, so players who start there fall out of the map.");
        }
        if (position.Y - floor > HighestDrop)
        {
            var height = ((position.Y - floor) / Meter).ToString("0.0", CultureInfo.InvariantCulture);
            return (FindingSeverity.Warning, $"is {height} m above the ground, so players start with a fall.");
        }
        return collision.IsClosedIn(position, floor)
            ? (FindingSeverity.Problem, "is inside something solid, so players who start there cannot get out.")
            : null;
    }
}

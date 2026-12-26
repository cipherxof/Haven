using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Utils;

namespace HavenStudio.Editors.MapCheck;

/// <summary>
/// Whether the stage has the spawns and goals that the script names for every mode. The maps of the game have all of
/// them, also for the modes that a map is not played in.
/// </summary>
public sealed class ModeSpawnCheck : IMapCheck
{
    private const int MostNames = 4;

    public string Name => "Spawns of the game modes";

    public MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken)
    {
        if (map.Markers == null)
        {
            return MapCheckResult.NotRun("No GEOM is open.");
        }
        if (map.Modes is not { Spawns.Count: > 0 } modes)
        {
            return MapCheckResult.NotRun("The script does not set the spawns of game modes.");
        }
        return new MapCheckResult(Find(modes.Spawns, map.Markers, map.ModeNames));
    }

    internal static IReadOnlyList<MapFinding> Find(
        IReadOnlyList<ModeSpawns> spawns,
        IReadOnlyList<MarkerCopy> markers,
        IReadOnlyDictionary<GameMode, string> modeNames)
    {
        var placed = markers.Select(marker => marker.Hash).ToHashSet();
        if (!spawns.Any(list => list.Markers.Any(placed.Contains)))
        {
            return
            [
                new MapFinding(
                    FindingSeverity.Problem,
                    "The map has none of the markers where players start, so no game mode works.")
            ];
        }

        var findings = new List<MapFinding>();
        foreach (var mode in spawns.GroupBy(list => list.Mode))
        {
            // Most mistakes are in the rooms of both sizes. They have markers of their own.
            foreach (var problem in mode
                         .GroupBy(list => list.IsSmallRoom)
                         .Select(room => (Room: room, Text: DescribeEmpty([.. room], placed)))
                         .Where(room => room.Text != null)
                         .GroupBy(room => room.Text, room => room.Room))
            {
                findings.Add(new MapFinding(
                    FindingSeverity.Problem,
                    $"{Title(mode.Key, problem.Select(room => room.Key))} has no spawns for {problem.Key}, so it cannot be played."));
            }
            foreach (var room in mode.GroupBy(list => list.IsSmallRoom))
            {
                foreach (var side in room.Where(list => HasSome(list, placed)).GroupBy(list => list.Side))
                {
                    var missing = side.SelectMany(list => list.Markers).Distinct().Where(name => !placed.Contains(name)).ToArray();
                    if (missing.Length > 0)
                    {
                        findings.Add(new MapFinding(
                            FindingSeverity.Warning,
                            $"{Title(mode.Key, [room.Key])} has fewer spawns for {Describe(side.Key, [.. room])} than the script names. Missing: {ListNames(missing)}."));
                    }
                }
                var goals = StageModes.GetGoals(mode.Key, room.Key).Where(name => !placed.Contains(name)).ToArray();
                if (goals.Length > 0)
                {
                    findings.Add(new MapFinding(
                        FindingSeverity.Problem,
                        $"{Title(mode.Key, [room.Key])} has no goal, because the game looks for the marker {ListNames(goals)}."));
                }
            }
        }
        return findings;

        string Title(GameMode mode, IEnumerable<bool> rooms) => rooms.ToArray() switch
        {
            [true] => $"{modeNames[mode]} in small rooms",
            [false] => $"{modeNames[mode]} in large rooms",
            _ => modeNames[mode]
        };
    }

    private static bool HasSome(ModeSpawns list, HashSet<uint> placed) => list.Markers.Any(placed.Contains);

    /// <returns>Who has no spawn at all. Null when everybody has one.</returns>
    private static string? DescribeEmpty(ModeSpawns[] room, HashSet<uint> placed)
    {
        var empty = room
            .GroupBy(list => list.Side)
            .Select(side => (side.Key, Lists: side.Where(list => !HasSome(list, placed)).ToArray(), Count: side.Count()))
            .Where(side => side.Lists.Length > 0)
            .Select(side =>
                Describe(side.Key, room) +
                (side.Lists.Length == side.Count ? string.Empty
                    : side.Lists[0].IsRespawn ? " to come back"
                    : " at the start"))
            .Distinct()
            .ToArray();
        return empty.Length == 0 ? null : string.Join(" and ", empty);
    }

    /// <summary>Everybody has the same spawns in the modes without teams.</summary>
    private static string Describe(SpawnSide side, ModeSpawns[] room) =>
        side == SpawnSide.Snake ? "Snake"
        : MarkersOf(room, SpawnSide.A).SetEquals(MarkersOf(room, SpawnSide.B)) ? "the players"
        : $"team {side}";

    private static HashSet<uint> MarkersOf(ModeSpawns[] room, SpawnSide side) =>
        room.Where(list => list.Side == side).SelectMany(list => list.Markers).ToHashSet();

    private static string ListNames(IReadOnlyList<uint> names)
    {
        var shown = names.Take(MostNames).Select(DictionaryFile.GetHashString);
        return string.Join(", ", shown) + (names.Count > MostNames ? $" and {names.Count - MostNames} more" : string.Empty);
    }
}

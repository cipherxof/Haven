using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.GcxEditing;

namespace HavenStudio.Editors;

/// <summary>A sign that the game has on its full map.</summary>
public sealed record GameMapSign(CollisionEffectViewModel Marker, MapSign Sign, int? Number);

/// <summary>Spawns that belong together. The game does not show them on its map.</summary>
/// <param name="Side">Null for spawns that every player can use.</param>
/// <param name="IsRespawn">Whether players only come back there. They start the round at the others.</param>
public sealed record GameMapSpawns(
    string Name, SpawnSide? Side, bool IsRespawn, IReadOnlyList<CollisionEffectViewModel> Markers);

/// <summary>What there is to see of one mode from above.</summary>
public sealed record GameMap(IReadOnlyList<GameMapSign> Signs, IReadOnlyList<GameMapSpawns> Spawns);

public sealed partial class MapEditorViewModel
{
    /// <returns>Null for a stage whose script does not ask for the mode.</returns>
    public async Task<GameMap?> FindGameMapAsync(
        GameMode mode, bool isSmallRoom, CancellationToken cancellationToken = default)
    {
        if (await GetStageModesAsync(cancellationToken) is not { } modes)
        {
            return null;
        }
        var markers = FindMarkers();
        var signs = modes.FindMapObjectives(markers.Keys.ToHashSet(), mode, isSmallRoom);
        var spawns = DescribeSpawns(
                [.. modes.Spawns.Where(list => list.Mode == mode && list.IsSmallRoom == isSmallRoom)])
            .Select(list => Create(NameOf(list), list.Side, list.IsRespawn == true, list.Names))
            .ToList();

        // Whoever holds a base or starts from a checkpoint can come back around it.
        var known = spawns.SelectMany(list => list.Markers).Select(marker => unchecked((uint)marker.Effect.Name)).ToHashSet();
        var shown = signs.Select(sign => sign.Marker).ToHashSet();
        spawns.Add(Create(
            mode == GameMode.RaceMission ? "Around the checkpoints" : "Around the bases",
            null,
            isRespawn: true,
            modes.Objectives
                .Where(objective => objective.Mode == mode && objective.IsSmallRoom == isSmallRoom && shown.Contains(objective.Marker))
                .SelectMany(objective => objective.Spawns)
                .Distinct()
                .Where(marker => !known.Contains(marker))));
        return new GameMap(
            [.. signs.Select(sign => new GameMapSign(markers[sign.Marker], sign.Sign, sign.Number))],
            [.. spawns.Where(list => list.Markers.Count > 0)]);

        GameMapSpawns Create(string name, SpawnSide? side, bool isRespawn, IEnumerable<uint> names) => new(
            name, side, isRespawn, [.. names.Where(markers.ContainsKey).Select(marker => markers[marker])]);
    }

    /// <summary>Gives the pins of terminals, bases, goals and targets the signs that they have on the map.</summary>
    private void RefreshSigns()
    {
        var placed = FindMarkers().Keys.ToHashSet();
        // Without a mode, a base has no number, because it can have another one in each mode.
        var signs = HasGameModes && SelectedGameMode.Mode is { } mode && _stageModes != null
            ? _stageModes.FindMapObjectives(placed, mode, IsSmallRoom)
            : placed.Select(marker => (Marker: marker, Sign: MapSigns.Find(_scriptModels[marker])))
                .Where(entry => entry.Sign != null)
                .Select(entry => new MapObjective(entry.Marker, entry.Sign!.Value));
        // The lines of a race have the signs of the checkpoints at their ends.
        var drawn = RaceLines.Count == 0
            ? []
            : _raceCheckpoints.Select(checkpoint => unchecked((uint)checkpoint.Effect.Name)).ToHashSet();
        _collisionEditor.SetSigns(signs
            .Where(sign => !drawn.Contains(sign.Marker))
            .DistinctBy(sign => sign.Marker)
            .ToDictionary(sign => sign.Marker));
    }

    /// <summary>The game calls the first team red in the first round. The teams change sides after that.</summary>
    private static string NameOf(TeamSpawns spawns)
    {
        var players = spawns.Side switch
        {
            null => "All players",
            SpawnSide.A => "Red team",
            SpawnSide.B => "Blue team",
            _ => "Snake"
        };
        return spawns.IsRespawn switch
        {
            null => players,
            true => $"{players}, respawn",
            false => $"{players}, start"
        };
    }
}

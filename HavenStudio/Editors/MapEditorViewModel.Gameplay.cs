using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia3DControl.Core.Models;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Services.Scripting;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>Markers of a game mode that are placed together, such as the spawns of a team, or a base with its spawns.</summary>
/// <param name="Missing">How many of them the map does not have yet.</param>
/// <param name="OtherModes">The other modes that use some of them, too.</param>
public sealed record GameplayMarkers(
    GameMode Mode,
    bool IsSmallRoom,
    string Title,
    IReadOnlyList<uint> Names,
    bool AreSpawns,
    int Missing,
    IReadOnlyList<string> OtherModes);

/// <summary>
/// Putting the spawns, bases and targets of the game modes where the map needs them. The scripts name every one of these
/// markers, so another copy of a marker does nothing. The ones with these names have to be at the right place.
/// </summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>One meter between two spawns, so that players do not stand in each other.</summary>
    private const float SpawnDistance = 1_000;

    /// <summary>The spawns of a base are around it.</summary>
    private const float BaseSpawnDistance = 2_000;

    /// <summary>
    /// How far the ground around the place can be above or below it, for slopes and steps. Behind an edge it is deeper.
    /// </summary>
    private const float LargestStep = 1_500;

    /// <summary>What the script of the stage looks for in the game modes. Empty for stages without modes.</summary>
    public async Task<IReadOnlyList<GameplayMarkers>> FindGameplayMarkersAsync(CancellationToken cancellationToken = default)
    {
        if (await GetStageModesAsync(cancellationToken) is not { } modes)
        {
            return [];
        }
        var placed = FindMarkers().Keys.ToHashSet();
        var uses = modes.Spawns
            .SelectMany(list => list.Markers.Select(marker => (Marker: marker, list.Mode)))
            .Concat(modes.Objectives.SelectMany(objective =>
                objective.Spawns.Append(objective.Marker).Select(marker => (Marker: marker, objective.Mode))))
            .ToLookup(use => use.Marker, use => use.Mode);

        var spawns = modes.Spawns
            .GroupBy(list => (list.Mode, list.IsSmallRoom))
            .SelectMany(room => DescribeSpawns([.. room])
                .Select(spawns => Create(room.Key.Mode, room.Key.IsSmallRoom, spawns.Title, spawns.Names, areSpawns: true)));
        var objectives = modes.Objectives.Select(objective => Create(
            objective.Mode,
            objective.IsSmallRoom,
            GclLanguageStore.Current.Names.Format(objective.Marker),
            [objective.Marker, .. objective.Spawns.Where(spawn => spawn != objective.Marker)],
            areSpawns: false));
        return spawns.Concat(objectives).ToArray();

        GameplayMarkers Create(GameMode mode, bool isSmallRoom, string title, IReadOnlyList<uint> names, bool areSpawns)
        {
            var otherModes = names.SelectMany(name => uses[name]).Where(other => other != mode).ToHashSet();
            return new GameplayMarkers(
                mode,
                isSmallRoom,
                title,
                names,
                areSpawns,
                names.Count(name => !placed.Contains(name)),
                GameModes.Where(option => option.Mode is { } other && otherModes.Contains(other)).Select(option => option.Name).ToArray());
        }
    }

    /// <summary>The spawns of a mode by team. In the modes without teams, everybody has the same ones.</summary>
    private static IEnumerable<TeamSpawns> DescribeSpawns(ModeSpawns[] room)
    {
        var isWithoutTeams = NamesOf(room.Where(list => list.Side == SpawnSide.A))
            .ToHashSet()
            .SetEquals(NamesOf(room.Where(list => list.Side == SpawnSide.B)));
        foreach (var side in room.GroupBy(list => list.Side))
        {
            if (isWithoutTeams && side.Key == SpawnSide.B)
            {
                continue;
            }
            SpawnSide? team = isWithoutTeams && side.Key == SpawnSide.A ? null : side.Key;
            var start = NamesOf(side.Where(list => !list.IsRespawn));
            var later = NamesOf(side.Where(list => list.IsRespawn));
            var isSame = start.ToHashSet().SetEquals(later);
            if (start.Length > 0)
            {
                yield return new TeamSpawns(team, isSame ? null : false, start);
            }
            if (later.Length > 0 && !isSame)
            {
                yield return new TeamSpawns(team, true, later);
            }
        }

        static uint[] NamesOf(IEnumerable<ModeSpawns> lists) => lists.SelectMany(list => list.Markers).Distinct().ToArray();
    }

    /// <param name="Side">Null for the players of a mode without teams.</param>
    /// <param name="IsRespawn">Null when players start and come back at the same markers.</param>
    private sealed record TeamSpawns(SpawnSide? Side, bool? IsRespawn, uint[] Names)
    {
        public string Title
        {
            get
            {
                var title = Side switch
                {
                    null => "Spawns of the players",
                    SpawnSide.Snake => "Spawns of Snake",
                    _ => $"Spawns of team {Side}"
                };
                return IsRespawn switch
                {
                    null => title,
                    true => $"{title} to come back",
                    false => $"{title} at the start"
                };
            }
        }
    }

    /// <summary>Moves the markers to a place, adds those that the map does not have, and selects them.</summary>
    public void PlaceGameplayMarkers(GameplayMarkers gameplay, Vector3 place)
    {
        ArgumentNullException.ThrowIfNull(gameplay);
        if (!_collisionEditor.CanAddEffect)
        {
            return;
        }
        CancelManipulation();
        EffectsVisible = true;
        ShowModeOf(gameplay);

        var problems = new List<string>();
        var description = $"place {gameplay.Title}";
        using (var group = _history.BeginGroup(description))
        {
            foreach (var name in gameplay.Names)
            {
                if (!FindMarkers().ContainsKey(name))
                {
                    AddMarker(name, gameplay, place);
                }
            }
            var markers = FindMarkers();
            var ground = CreateGroundFinder(new HashSet<Model3D>());
            var floating = 0;
            var places = new List<NewPlace>();
            foreach (var (name, offset) in gameplay.Names.Zip(Arrange(gameplay)))
            {
                var entity = new EffectEntity(markers[name]);
                if (!CanMove(entity))
                {
                    problems.Add($"{entity.DisplayName} stayed, because its place cannot be changed here.");
                    continue;
                }
                var position = place + offset;
                var found = ground.Find(position + Vector3.UnitY * LargestStep);
                if (found == null || position.Y - found.Value.Point.Y > LargestStep)
                {
                    floating++;
                    found = null;
                }
                places.Add(new NewPlace(entity, found?.Point ?? position));
            }
            WritePlaces(description, places, problems);
            group.Complete();
            if (floating > 0)
            {
                problems.Add($"There is no ground near {Count(floating, "marker")}, so more space around the place is needed.");
            }
        }

        var placed = FindMarkers();
        SelectEntities(gameplay.Names.Select(name => (MapEntity)new EffectEntity(placed[name])).ToArray());
        if (gameplay.OtherModes.Count > 0)
        {
            problems.Add($"Also used by {string.Join(", ", gameplay.OtherModes)}.");
        }
        SetManipulationStatus(string.Join(" ", problems.Distinct()));
    }

    /// <summary>The markers of another mode than the one that is shown would not be visible.</summary>
    private void ShowModeOf(GameplayMarkers gameplay)
    {
        if (HasGameMode && (SelectedGameMode.Mode != gameplay.Mode || IsSmallRoom != gameplay.IsSmallRoom))
        {
            SelectedGameMode = GameModes.First(option => option.Mode == gameplay.Mode);
            IsSmallRoom = gameplay.IsSmallRoom;
        }
    }

    private void AddMarker(uint name, GameplayMarkers gameplay, Vector3 place)
    {
        // One of the same kind has what the game expects, such as a direction, and it is in the right folder.
        var markers = FindMarkers();
        var like = gameplay.Names
            .Skip(gameplay.AreSpawns || name == gameplay.Names[0] ? 0 : 1)
            .Select(other => markers.GetValueOrDefault(other))
            .FirstOrDefault(marker => marker is { Children.Count: 0 });
        var change = like != null
            ? _collisionEditor.DuplicateEffect(like.Effect, name).Change
            : _collisionEditor.AddEffect(place, name)!;
        _history.RecordApplied(
            "add effect",
            () => _collisionEditor.RemoveEffect(change, null),
            () => _collisionEditor.RestoreEffect(change, change.Effect));
    }

    private Dictionary<uint, CollisionEffectViewModel> FindMarkers() =>
        TreeTraversal.Flatten(_collisionEditor.Effects, effect => effect.Children)
            .DistinctBy(effect => unchecked((uint)effect.Effect.Name))
            .ToDictionary(effect => unchecked((uint)effect.Effect.Name));

    /// <summary>Where the markers go around the place: spawns in rows, and those of a base in a ring around it.</summary>
    private static IEnumerable<Vector3> Arrange(GameplayMarkers gameplay)
    {
        var count = gameplay.Names.Count;
        if (!gameplay.AreSpawns)
        {
            return Enumerable.Range(0, count).Select(index => index == 0
                ? Vector3.Zero
                : Vector3.TransformVector(
                    Vector3.UnitZ * BaseSpawnDistance, Matrix4.CreateRotationY(MathF.Tau * (index - 1) / (count - 1))));
        }
        var columns = (int)MathF.Ceiling(MathF.Sqrt(count));
        var rows = (count + columns - 1) / columns;
        return Enumerable.Range(0, count).Select(index => SpawnDistance * new Vector3(
            index % columns - (columns - 1) / 2f, 0, index / columns - (rows - 1) / 2f));
    }
}

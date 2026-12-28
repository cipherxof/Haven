using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services;
using HavenStudio.Services.Game;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>
/// The parts of the static collision that belong to objects. The game does not connect the two, so they are found again
/// by their name, which says for which model and place they were made.
/// </summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>How far around an object other collision can be a part of it.</summary>
    private const float ShapeReach = 3000;

    /// <summary>No object with a shape is this large.</summary>
    private const float LargestShape = 100_000;

    private IReadOnlyDictionary<uint, GameShape> _gameShapes = new Dictionary<uint, GameShape>();
    private IReadOnlyDictionary<PlacedModelReference, BakedShape> _shapes = NoShapes;
    private bool _areShapesKnown;
    private bool _isChangingShapes;

    private static IReadOnlyDictionary<PlacedModelReference, BakedShape> NoShapes { get; } =
        new Dictionary<PlacedModelReference, BakedShape>();

    /// <param name="Shape">In the space of the object.</param>
    /// <param name="Fingerprint">Differs once the blocks were edited.</param>
    private sealed record BakedShape(
        GeoShape Shape, GeoShapeBlocks Blocks, int Fingerprint, uint Model, Vector3 Position, Vector3 Rotation)
    {
        public bool IsAt(PlacedModelReference placement) =>
            placement.ModelHash == Model && placement.Position == Position &&
            placement.Rotation.GetValueOrDefault() == Rotation;
    }

    private sealed record ShapeChange(
        IReadOnlyCollection<GeoShapeBlocks> Removed,
        IReadOnlyCollection<GeoShapeBlocks> Added,
        IReadOnlyDictionary<PlacedModelReference, BakedShape> Before,
        IReadOnlyDictionary<PlacedModelReference, BakedShape> After)
    {
        public ShapeChange Reverse() => new(Added, Removed, After, Before);
    }

    /// <summary>What the stages of the game have around their objects, by the hash of the model.</summary>
    public void SetGameShapes(IReadOnlyDictionary<uint, GameShape> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        _gameShapes = shapes;
        (_selectedEntity as PlacementEntity)?.Shape?.Refresh();
    }

    /// <summary>The shape that the stages of the game have around a model. Null when they have none.</summary>
    public GeoShape? FindGameShape(uint model) => _gameShapes.GetValueOrDefault(model)?.Shape;

    internal bool CanHaveShape(PlacementEntity entity) =>
        _collisionEditor.GeomFile is { GeomGroups.Count: > 0 } && entity.Placement.Position != null;

    internal IReadOnlyList<ObjectShapeOption> GetShapeOptions(PlacementEntity entity)
    {
        var options = new List<ObjectShapeOption> { new(ObjectShapeKind.None, "None") };
        if (_gameShapes.TryGetValue(entity.Placement.ModelHash, out var game))
        {
            options.Add(new(ObjectShapeKind.Game, game.Alike > 1 ? $"As in the game ({game.Alike} objects)" : "As in the game"));
        }
        if (MakeShape(entity, ObjectShapeKind.Mesh) != null)
        {
            options.Add(new(ObjectShapeKind.Mesh, "Like its collision mesh"));
        }
        if (MakeShape(entity, ObjectShapeKind.Box) != null)
        {
            options.Add(new(ObjectShapeKind.Box, "Box"));
        }
        if (GetShapeKind(entity) == ObjectShapeKind.Other)
        {
            options.Add(new(ObjectShapeKind.Other, "Own shape"));
        }
        return options;
    }

    public ObjectShapeKind GetShapeKind(PlacementEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (!_shapes.TryGetValue(entity.Placement, out var baked))
        {
            return ObjectShapeKind.None;
        }
        var shape = GetShape(baked);
        return new[] { ObjectShapeKind.Game, ObjectShapeKind.Mesh, ObjectShapeKind.Box }
            .Where(kind => MakeShape(entity, kind)?.IsSame(shape) == true)
            .DefaultIfEmpty(ObjectShapeKind.Other)
            .First();
    }

    /// <summary>Gives an object a shape in the static collision, or takes it away.</summary>
    /// <returns>False when that is not possible, which the notice explains.</returns>
    public bool SetShape(PlacementEntity entity, ObjectShapeKind kind)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (kind == ObjectShapeKind.Other || kind == GetShapeKind(entity))
        {
            return true;
        }
        if (!CanHaveShape(entity) || kind != ObjectShapeKind.None && MakeShape(entity, kind) == null)
        {
            SetManipulationStatus($"{entity.ModelName} cannot have this shape.");
            return false;
        }
        var isDone = Bake(
            kind == ObjectShapeKind.None ? $"remove shape of {entity.ModelName}" : $"add shape to {entity.ModelName}",
            [(entity.Placement, kind == ObjectShapeKind.None ? null : MakeShape(entity, kind))]);
        entity.Shape?.Refresh();
        return isDone;
    }

    /// <summary>What the collision around an object does, for the inspector.</summary>
    internal string DescribeShape(PlacementEntity entity)
    {
        if (!CanHaveShape(entity))
        {
            return "This stage has no static collision that a shape could be added to.";
        }
        if (_shapes.TryGetValue(entity.Placement, out var baked))
        {
            var stops = (baked.Shape.StopsPlayers, baked.Shape.StopsBullets) switch
            {
                (true, true) => "players and bullets",
                (true, false) => "players",
                _ => "bullets"
            };
            return $"{baked.Shape.Polygons.Count} polygons in the static collision stop {stops}. They follow the object.";
        }
        if (GetSpace(entity) is not { } space)
        {
            return string.Empty;
        }
        // A wall beside the object can reach into its space, but players still get into the object from elsewhere.
        if (FindExistingShape(entity.Placement, space) is { } existing &&
            (existing.StopsBullets || ObjectShape.IsAround(existing, space)))
        {
            return "The stage has other collision in this place already. It stays there when the object moves.";
        }
        return space.StopsPlayers ? string.Empty
            : space.StopsBullets ? "Its collision mesh stops bullets, but not players."
            // Some objects, such as bottles, come with physics that no file of the stage has.
            : "It has no collision mesh, and the stage has no collision around it.";
    }

    /// <summary>What the stage has around an object that was not added here.</summary>
    private GeoShape? FindExistingShape(PlacedModelReference placement, ObjectSpace space)
    {
        if (_collisionEditor.GeomFile is not { } geometry || placement.Position is not { } position)
        {
            return null;
        }
        var reach = new Vector3(Vector3.ComponentMax(-space.Minimum, space.Maximum).Length + ShapeReach);
        return ObjectShape.Find(
            GeomMeshExchange.ReadStaticPolygons(geometry, position - reach, position + reach),
            space,
            EulerRotation.ToMatrix(placement.Rotation.GetValueOrDefault()),
            position);
    }

    private GeoShape? MakeShape(PlacementEntity entity, ObjectShapeKind kind)
    {
        if (kind == ObjectShapeKind.Game)
        {
            return FindGameShape(entity.Placement.ModelHash);
        }
        // With both, there is nothing left to stop.
        if (GetSpace(entity) is not { } space || space is { StopsPlayers: true, StopsBullets: true })
        {
            return null;
        }
        return kind switch
        {
            ObjectShapeKind.Box => ShapeMaker.MakeBox(space),
            ObjectShapeKind.Mesh when _collisionEditor.GeomFile is { } geometry => ShapeMaker.CopyMesh(
                GeomMeshExchange.ReadMeshPolygons(geometry, entity.Placement.CollisionReferenceHash.GetValueOrDefault()), space),
            _ => null
        };
    }

    /// <summary>The space of the object's collision mesh, or else of what is visible.</summary>
    private ObjectSpace? GetSpace(PlacementEntity entity)
    {
        if (_collisionEditor.GeomFile is { } geometry &&
            entity.Placement.CollisionReferenceHash is > 0 and var mesh &&
            ObjectSpace.Read(geometry, mesh) is { } space)
        {
            return space;
        }
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        foreach (var positions in entity.Models.Where(model => !model.IsDecoration).Select(model => model.Positions))
        {
            for (var index = 0; index + 2 < positions.Length; index += 3)
            {
                var corner = new Vector3(positions[index], positions[index + 1], positions[index + 2]);
                low = Vector3.ComponentMin(low, corner);
                high = Vector3.ComponentMax(high, corner);
            }
        }
        return low.X <= high.X ? new ObjectSpace(low, high) : null;
    }

    /// <summary>Changes the shapes of objects as one undoable edit.</summary>
    /// <returns>False when there is no room for them, which the notice explains.</returns>
    private bool Bake(string description, IReadOnlyList<(PlacedModelReference Placement, GeoShape? Shape)> shapes)
    {
        if (ChangeShapes(shapes, out var problem) is { } change)
        {
            _history.RecordApplied(description, () => Apply(change.Reverse()), () => Apply(change));
        }
        SetManipulationStatus(problem ?? string.Empty);
        return problem == null;
    }

    /// <param name="shapes">In the space of the object. Null takes the shape away.</param>
    /// <param name="problem">Why nothing was changed.</param>
    private ShapeChange? ChangeShapes(
        IReadOnlyList<(PlacedModelReference Placement, GeoShape? Shape)> shapes, out string? problem)
    {
        problem = null;
        if (_collisionEditor.GeomFile is not { } geometry)
        {
            problem = "This stage has no GEOM, so objects cannot have a shape in it.";
            return null;
        }
        var after = new Dictionary<PlacedModelReference, BakedShape>(_shapes);
        var removed = new List<GeoShapeBlocks>();
        var added = new List<GeoShapeBlocks>();
        try
        {
            foreach (var (placement, _) in shapes)
            {
                if (after.Remove(placement, out var old))
                {
                    removed.Add(old.Blocks);
                }
            }
            var names = after.Values.Select(baked => baked.Blocks.Name).ToHashSet();
            foreach (var (placement, shape) in shapes)
            {
                if (shape == null || placement.Position is not { } position)
                {
                    continue;
                }
                var rotation = placement.Rotation.GetValueOrDefault();
                var blocks = GeomMeshExchange.CompileShape(
                    geometry,
                    shape.Place(EulerRotation.ToMatrix(rotation), position),
                    GetShapeNames(placement.ModelHash, position).First(names.Add));
                added.Add(blocks);
                after[placement] = new BakedShape(
                    shape, blocks, GetFingerprint(blocks), placement.ModelHash, position, rotation);
            }
            if (removed.Count == 0 && added.Count == 0)
            {
                return null;
            }
            var change = new ShapeChange(removed, added, _shapes, after);
            Apply(change);
            return change;
        }
        catch (InvalidDataException exception)
        {
            problem = $"The shape could not be added to the static collision. {exception.Message}";
            return null;
        }
    }

    private void Apply(ShapeChange change)
    {
        _isChangingShapes = true;
        try
        {
            _collisionEditor.ChangeShapes(change.Removed, change.Added);
        }
        finally
        {
            _isChangingShapes = false;
        }
        _shapes = change.After;
        (_selectedEntity as PlacementEntity)?.Shape?.Refresh();
    }

    /// <summary>
    /// Lets the shapes follow their objects after an edit: they move and turn with them, and go when the object is
    /// deleted or gets another model.
    /// </summary>
    private EditHistory.Entry? FollowObjects(string description)
    {
        if (_shapes.Count == 0)
        {
            return null;
        }
        var present = _gcxEditor.Placements.ToHashSet();
        var moved = _shapes
            .Where(pair => !present.Contains(pair.Key) || !pair.Value.IsAt(pair.Key))
            .Select(pair => (
                Placement: pair.Key,
                Shape: present.Contains(pair.Key) && pair.Key.ModelHash == pair.Value.Model ? GetShape(pair.Value) : null))
            .ToArray();
        if (moved.Length == 0)
        {
            return null;
        }
        var change = ChangeShapes(moved, out var problem);
        if (problem != null)
        {
            // It must not stay behind, where nobody sees what it belongs to.
            change = ChangeShapes(moved.Select(item => (item.Placement, (GeoShape?)null)).ToArray(), out _);
            _addObjectStatus = $"{problem} So the object has no shape any more.";
            NotifyNoticeChanged();
        }
        return change == null ? null
            : new EditHistory.Entry(description, () => Apply(change.Reverse()), () => Apply(change));
    }

    /// <summary>The shape of an object, for a copy of the object. Null when it has none.</summary>
    private GeoShape? GetShape(PlacedModelReference placement) =>
        _shapes.TryGetValue(placement, out var baked) ? GetShape(baked) : null;

    /// <summary>Gives a copy of an object the same shape. A marker that was copied brings all objects that stand on it.</summary>
    private void CopyShapes(PlacedModelReference source, PlacedModelReference copy)
    {
        var pairs = copy.StandsOnPropertyChild
            ? StandingOn(source).Zip(StandingOn(copy)).Where(pair => pair.First.ModelHash == pair.Second.ModelHash)
            : [(source, copy)];
        var problems = new List<string>();
        BakeCopies(pairs.Select(pair => (pair.Item2, GetShape(pair.Item1))), problems);
        _addObjectStatus = string.Join(" ", problems.Prepend(_addObjectStatus).Where(text => text.Length > 0));

        IEnumerable<PlacedModelReference> StandingOn(PlacedModelReference placement) => _gcxEditor.Placements
            .Where(candidate => ReferenceEquals(candidate.SourceEffect, placement.SourceEffect))
            .OrderBy(candidate => candidate.ModelHash);
    }

    private void PasteShapes(
        IEnumerable<(uint Model, Vector3 Position, GeoShape Shape)> shapes,
        IReadOnlyList<PlacedModelReference> placements,
        List<string> problems)
    {
        var free = placements.ToList();
        var copies = new List<(PlacedModelReference, GeoShape?)>();
        foreach (var (model, position, shape) in shapes)
        {
            if (free.Find(placement => placement.ModelHash == model && placement.Position == position) is { } placement)
            {
                free.Remove(placement);
                copies.Add((placement, shape));
            }
        }
        BakeCopies(copies, problems);
    }

    private void BakeCopies(IEnumerable<(PlacedModelReference Placement, GeoShape? Shape)> copies, List<string> problems)
    {
        var shapes = copies.Where(copy => copy.Shape != null && !_shapes.ContainsKey(copy.Placement)).ToArray();
        if (shapes.Length > 0 && !Bake("copy shape", shapes))
        {
            problems.Add(ManipulationStatus);
        }
    }

    /// <summary>The shape as it is now. Its blocks can be edited like all other collision.</summary>
    private GeoShape GetShape(BakedShape baked) =>
        GetFingerprint(baked.Blocks) != baked.Fingerprint && _collisionEditor.GeomFile is { } geometry
            ? GeomMeshExchange.ReadShape(geometry, baked.Blocks)
                .TakeFrom(EulerRotation.ToMatrix(baked.Rotation), baked.Position)
            : baked.Shape;

    private static int GetFingerprint(GeoShapeBlocks blocks)
    {
        var result = new HashCode();
        foreach (var part in blocks.Parts)
        {
            foreach (var record in part.Records)
            {
                result.Add(record.Attribute);
            }
            foreach (var vertex in part.Header.Data)
            {
                result.Add(vertex);
            }
        }
        return result.ToHashCode();
    }

    /// <summary>The names for shapes of a model at a place. The first is used, unless another copy stands in the same place.</summary>
    private static IEnumerable<uint> GetShapeNames(uint model, Vector3 position) => Enumerable.Range(0, int.MaxValue)
        .Select(number => Utils.String.HashString(string.Create(
            CultureInfo.InvariantCulture,
            $"haven shape {model:x6} {position.X:R} {position.Y:R} {position.Z:R} {number}")));

    /// <summary>Finds the shapes in the GEOM again and the objects that they belong to.</summary>
    private void FindShapes()
    {
        _areShapesKnown = true;
        _shapes = NoShapes;
        if (_collisionEditor.GeomFile is not { } geometry)
        {
            return;
        }
        var owners = new Dictionary<uint, PlacedModelReference>();
        foreach (var placement in _gcxEditor.Placements)
        {
            if (placement.Position is { } position && placement.ModelHash != 0)
            {
                owners.TryAdd(GetShapeNames(placement.ModelHash, position).First(name => !owners.ContainsKey(name)), placement);
            }
        }
        var found = new Dictionary<PlacedModelReference, BakedShape>();
        foreach (var (world, blocks) in GeomMeshExchange.FindShapes(geometry, owners.Keys.ToHashSet()))
        {
            var placement = owners[blocks.Name];
            var position = placement.Position!.Value;
            // The collision of the game has names too, and one of them could be equal by chance.
            if (world.Polygons.Any(polygon => polygon.Corners.Any(corner => (corner - position).Length > LargestShape)))
            {
                continue;
            }
            var rotation = placement.Rotation.GetValueOrDefault();
            found[placement] = new BakedShape(
                world.TakeFrom(EulerRotation.ToMatrix(rotation), position),
                blocks,
                GetFingerprint(blocks),
                placement.ModelHash,
                position,
                rotation);
        }
        _shapes = found;
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia3DControl.Core.Models;
using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services.Game;
using ModelContextProtocol.Server;
using OpenTK.Mathematics;

namespace HavenStudio.Mcp.Tools;

public sealed class ObjectTools(MapSession session)
{
    /// <summary>Higher than every stage, but low enough that heights stay exact to a tenth of a unit.</summary>
    private const float AboveEverything = 300_000;

    [McpServerTool(Name = "list_objects", Title = "List objects", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the objects that the script places, with position, rotation and the box that they fill in the stage.")]
    public ObjectList ListObjects(
        [Description("Only objects whose model, hash, collision mesh or script contains this.")] string? text = null,
        [Description("Sorts by the distance to this place, nearest first: [x, y, z].")] float[]? near = null,
        [Description("Only objects that are at most this far from near.")] float? radius = null,
        [Description("The most objects to return, up to 500.")] int limit = 50)
    {
        var stage = session.Stage;
        var objects = Arguments.Take(stage.Script.Placements
            .Select(placement => Describe(stage, placement))
            .Where(item => Arguments.Matches(text, item.Model, item.ModelHash, item.Collision, item.Script))
            .Near(near, radius, item => item.Position), limit);
        return new ObjectList(objects.Total, objects.Items);
    }

    [McpServerTool(Name = "place_object", Title = "Place an object", Destructive = false, OpenWorld = false)]
    [Description("Adds a model to the script of the stage. The model has to be in the stage or be shared by all stages, see list_models.")]
    public async Task<ObjectResult> PlaceObject(
        [Description("The model's name or hash.")] string model,
        [Description("[x, y, z]. Most models have their origin at the bottom.")] float[] position,
        [Description("[x, y, z] in degrees.")] float[]? rotation = null,
        [Description("The script to add the object to, one of the procedures of get_stage. The default is the first one that already places models.")] string? procedure = null,
        [Description("\"auto\" gives the object the collision mesh of its model, if there is one, and the shape that the game has around such objects. \"none\" lets players walk through it. Or the name or hash of a mesh in the stage.")] string collision = "auto")
    {
        var stage = await session.BeginEditAsync();
        var place = Arguments.ReadVector(position, "position");
        var angles = rotation == null ? (Vector3?)null : Arguments.ReadRotation(rotation);
        if (!stage.Script.HasDocument)
        {
            throw new ToolException("This stage has no script, and models are placed by the script.");
        }
        if (!SettingsStore.Current.LoadSceneFromGcx)
        {
            throw new ToolException(StageTools.SceneIsOff);
        }
        var found = ModelTools.Find(session, model);
        procedure = FindProcedure(stage, procedure);
        var (mesh, warning) = await FindCollisionAsync(stage, found, collision);

        await stage.EditAsync($"place {found.Name}", async () =>
        {
            var shape = IsAuto(collision) ? stage.Map.FindGameShape(found.Hash) : null;
            if (!await stage.Map.PlaceModelAsync(found.Hash, found.Name, place, procedure, mesh, shape: shape))
            {
                throw new ToolException($"{stage.Notice ?? $"{found.Name} could not be placed."} That was taken back, so nothing is changed.");
            }
            if (angles is { } value && stage.Map.SelectedOutlineItem is PlacementEntity added)
            {
                Rotate(added, value);
            }
        });
        return stage.Map.SelectedOutlineItem is PlacementEntity entity
            ? new ObjectResult(Describe(stage, entity.Placement), warning ?? stage.Notice)
            : throw new ToolException("The object was placed, but it is not on the map. Use list_objects to find it.");
    }

    [McpServerTool(Name = "edit_object", Title = "Edit an object", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Moves or turns an object, or gives it another model or collision mesh. What is left out stays as it is. Either everything is changed or nothing.")]
    public async Task<ObjectResult> EditObject(
        [Description("The object's id.")] int id,
        [Description("[x, y, z].")] float[]? position = null,
        [Description("[x, y, z] in degrees.")] float[]? rotation = null,
        [Description("The name or hash of another model of the stage.")] string? model = null,
        [Description("The name or hash of a collision mesh in the stage, or \"none\".")] string? collision = null,
        [Description("What the static collision gets for the object, for example because its mesh only stops bullets: \"game\" as other stages have it around this model, \"mesh\" like its collision mesh, \"box\", or \"none\". It follows the object.")] string? shape = null)
    {
        var stage = await session.BeginEditAsync();
        var placement = FindObject(stage, id);
        var entity = FindEntity(stage, placement);
        var place = position == null ? (Vector3?)null : Arguments.ReadVector(position, "position");
        var angles = rotation == null ? (Vector3?)null : Arguments.ReadRotation(rotation);
        var found = model == null ? null : ModelTools.Find(session, model);
        var mesh = collision == null || IsNone(collision) ? 0 : FindMesh(stage, collision);
        var kind = shape == null ? (ObjectShapeKind?)null : ReadShapeKind(shape);

        await stage.EditAsync($"edit {entity.ModelName}", async () =>
        {
            Transform(entity, place, angles);
            if (collision != null)
            {
                entity.SelectedGeoReference = entity.GeoReferences.FirstOrDefault(option => option.Hash == mesh);
                Expect(placement.CollisionReferenceHash.GetValueOrDefault() == mesh, entity.CollisionReferenceEditMessage);
            }
            if (found != null)
            {
                entity.SelectedProjectModel = entity.ProjectModels.FirstOrDefault(option => option.Hash == found.Hash);
                Expect(placement.ModelHash == found.Hash, entity.ModelEditMessage);
                await stage.WaitUntilLoadedAsync();
            }
            if (kind is { } wanted)
            {
                // Another model or mesh has brought a new entity.
                var current = FindEntity(stage, placement);
                Expect(
                    stage.Map.SetShape(current, wanted),
                    $"{stage.Notice} It can have: {string.Join(", ", current.Shape!.Options.Select(option => WriteShapeKind(option.Kind)))}.");
            }
        });
        return new ObjectResult(Describe(stage, placement), stage.Notice);
    }

    [McpServerTool(Name = "duplicate_object", Title = "Duplicate an object", Destructive = false, OpenWorld = false)]
    [Description("Copies an object with all options that its command in the script has. The copy is at the same place unless a position is passed.")]
    public async Task<ObjectResult> DuplicateObject(
        [Description("The object's id.")] int id,
        [Description("[x, y, z] of the copy.")] float[]? position = null,
        [Description("[x, y, z] of the copy in degrees.")] float[]? rotation = null)
    {
        var stage = await session.BeginEditAsync();
        var entity = FindEntity(stage, FindObject(stage, id));
        var place = position == null ? (Vector3?)null : Arguments.ReadVector(position, "position");
        var angles = rotation == null ? (Vector3?)null : Arguments.ReadRotation(rotation);

        PlacedModelReference? copy = null;
        await stage.EditAsync($"duplicate {entity.ModelName}", async () =>
        {
            var before = stage.Script.Placements.ToHashSet(ReferenceEqualityComparer.Instance);
            await stage.Map.DuplicatePlacementAsync(entity);
            if (stage.Map.SelectedOutlineItem is not PlacementEntity added || before.Contains(added.Placement))
            {
                throw new ToolException(stage.Notice ?? $"{entity.ModelName} could not be duplicated.");
            }
            copy = added.Placement;
            Transform(added, place, angles);
        });
        return new ObjectResult(Describe(stage, copy!), stage.Notice);
    }

    [McpServerTool(Name = "delete_object", Title = "Delete an object", Destructive = true, OpenWorld = false)]
    [Description("Deletes an object from the script. Can be undone. When one line of the script places several objects they all go, and the answer says so.")]
    public async Task<DeleteResult> DeleteObject([Description("The object's id.")] int id)
    {
        var stage = await session.BeginEditAsync();
        var placement = FindObject(stage, id);
        var entity = FindEntity(stage, placement);
        var before = stage.Script.Placements.Select(stage.Objects.GetId).ToArray();
        await stage.EditAsync($"delete {entity.ModelName}", () =>
        {
            stage.Map.SelectedOutlineItem = entity;
            stage.Map.DeleteSelected();
            Expect(!stage.Script.Placements.Contains(placement, ReferenceEqualityComparer.Instance), stage.Notice);
            return Task.CompletedTask;
        });
        return new DeleteResult(before.Except(stage.Script.Placements.Select(stage.Objects.GetId)).ToArray(), stage.Notice);
    }

    [McpServerTool(Name = "find_ground", Title = "Find the ground", ReadOnly = true, OpenWorld = false)]
    [Description("Lists every surface straight above and below a point, from top to bottom. Collision with the attribute Floor is ground to stand on. Models are only what is visible. The underside of a floor or a roof is a surface, too.")]
    public SurfaceList FindGround(
        float x,
        float z,
        [Description("Only surfaces below this height, for example to stay under a roof.")] float? below = null)
    {
        var stage = session.Stage;
        var top = below ?? AboveEverything;
        var models = stage.Scene.GetLayerModels(SceneLayer.VisualModels)
            .Where(model => model is { IsDecoration: false, IsSky: false })
            .Concat(stage.Scene.GetLayerModels(SceneLayer.Collision));
        var surfaces = SelectionRaycaster.FindSurfaces(new Vector3(x, top, z), -Vector3.UnitY, models)
            .Select(hit => Describe(stage, hit, top - hit.Distance))
            // Two triangles share every edge.
            .DistinctBy(surface => (surface.Kind, surface.Name, surface.Object, surface.Block, surface.Y))
            .ToArray();
        return new SurfaceList(surfaces);
    }

    private static bool IsAuto(string collision) => collision.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase);

    private static ObjectShapeKind ReadShapeKind(string shape) =>
        Enum.TryParse<ObjectShapeKind>(shape.Trim(), ignoreCase: true, out var kind) &&
        kind != ObjectShapeKind.Other && Enum.IsDefined(kind) && !int.TryParse(shape, out _)
            ? kind
            : throw new ToolException($"{shape} is not a shape. Use game, mesh, box or none.");

    private static string WriteShapeKind(ObjectShapeKind kind) => kind.ToString().ToLowerInvariant();

    internal static ObjectInfo Describe(OpenStage stage, PlacedModelReference placement)
    {
        var entity = stage.FindEntity(placement);
        var fixedParts = new List<string>();
        if (entity != null)
        {
            Add(entity.CanEditPosition, "position");
            Add(entity.CanEditRotation, "rotation");
            Add(entity.CanEditModelHash, "model");
            Add(entity.CanEditCollisionReference, "collision");
            Add(entity.CanDuplicate, "duplicate");
        }
        return new ObjectInfo(
            stage.Objects.GetId(placement),
            entity?.ModelName ?? ModelTools.FindName(stage, placement.ModelHash),
            Arguments.Write(placement.ModelHash),
            placement.Position is { } position ? Arguments.Write(position) : null,
            placement.Rotation is { } rotation ? Arguments.WriteRotation(rotation) : null,
            entity == null ? null : GetBounds(entity.Models),
            placement.CollisionReferenceHash is { } mesh and not 0 ? Arguments.Write(mesh) : null,
            entity != null && stage.Map.GetShapeKind(entity) is var kind and not ObjectShapeKind.None ? WriteShapeKind(kind) : null,
            placement.Binding?.ScriptName,
            placement.SourceEffect is { } marker ? stage.Markers.GetId(marker) : null,
            fixedParts.Count == 0 ? null : fixedParts,
            entity == null ? "The model was not found, so this object can only be changed in the script." : null);

        void Add(bool isEditable, string part)
        {
            if (!isEditable)
            {
                fixedParts.Add(part);
            }
        }
    }

    internal static Bounds? GetBounds(IReadOnlyList<Model3D> models)
    {
        if (models.Count == 0)
        {
            return null;
        }
        var boxes = models.Select(model => model.GetBoundingBox()).ToArray();
        return new Bounds(
            Round(boxes.Select(box => box.Min).Aggregate(Vector3.ComponentMin)),
            Round(boxes.Select(box => box.Max).Aggregate(Vector3.ComponentMax)));

        static int[] Round(Vector3 corner) =>
            [(int)MathF.Round(corner.X), (int)MathF.Round(corner.Y), (int)MathF.Round(corner.Z)];
    }

    private static Surface Describe(OpenStage stage, SelectionHit hit, float height)
    {
        var y = Arguments.Write(new Vector3(0, height, 0))[1];
        if (stage.Collision.TryResolveHit(hit, out var collision))
        {
            var attributes = collision.Prim?.Prim.Attribute ?? collision.Block?.Block.Attribute ?? 0;
            return new Surface(
                y,
                "collision",
                null,
                null,
                collision.Block is { } block ? stage.Ids.Blocks.GetId(block.Block) : null,
                collision.Prim?.Index,
                CollisionTools.DescribeAttributes(attributes));
        }
        return stage.Scene.TryGetPlacement(hit.Model, out var placement)
            ? new Surface(y, "object", stage.FindEntity(placement)?.ModelName, stage.Objects.GetId(placement), null, null, null)
            : new Surface(y, "model", hit.Model.Name, null, null, null, null);
    }

    private static PlacedModelReference FindObject(OpenStage stage, int id) =>
        stage.Objects.TryGet(id, out var placement) &&
        stage.Script.Placements.Contains(placement, ReferenceEqualityComparer.Instance)
            ? placement
            : throw new ToolException(
                $"There is no object {id}. It was deleted, or the script was edited since. Use list_objects to get the ids of now.");

    private static PlacementEntity FindEntity(OpenStage stage, PlacedModelReference placement) =>
        stage.FindEntity(placement) ?? throw new ToolException(
            $"The model {Arguments.Write(placement.ModelHash)} of this object was not found, so the map cannot change it. Use edit_script instead.");

    private static void Transform(PlacementEntity entity, Vector3? position, Vector3? rotation)
    {
        if (position is { } place)
        {
            Expect(entity.TryUpdatePosition(place), entity.PositionEditMessage);
        }
        if (rotation is { } angles)
        {
            Rotate(entity, angles);
        }
    }

    private static void Rotate(PlacementEntity entity, Vector3 rotation) =>
        Expect(entity.TryUpdateRotation(rotation), entity.RotationEditMessage);

    private static void Expect(bool isDone, string? message)
    {
        if (!isDone)
        {
            throw new ToolException(string.IsNullOrWhiteSpace(message) ? "This object cannot be changed like that." : message);
        }
    }

    private static string FindProcedure(OpenStage stage, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return stage.Script.DefaultPlacementProcedureName
                ?? throw new ToolException("The script of this stage has no procedure that an object can be added to.");
        }
        // The script text writes "proc 1" for what the map calls "proc1".
        var wanted = name.Replace(" ", string.Empty);
        return stage.Script.ProcedureNames.FirstOrDefault(other => other.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolException($"There is no procedure {name}. There are {StageTools.DescribeProcedures(stage.Script.ProcedureNames)}.");
    }

    private static bool IsNone(string collision) => collision.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);

    private static uint FindMesh(OpenStage stage, string collision)
    {
        var hash = Arguments.ReadHash(collision);
        if (stage.Map.HasCollisionMesh(hash) == true)
        {
            return hash;
        }
        // Meshes have no names of their own. People know them by their models.
        return CollisionMeshName.GetCandidates(collision.Trim())
            .FirstOrDefault(candidate => stage.Map.HasCollisionMesh(candidate) == true) is var mesh and not 0
            ? mesh
            : throw new ToolException($"The stage has no collision mesh {collision}. Use import_model to copy one with its model.");
    }

    /// <returns>The mesh, and why a model that should have one is placed without it.</returns>
    private async Task<(PlacedCollision? Mesh, string? Warning)> FindCollisionAsync(
        OpenStage stage, FoundModel model, string collision)
    {
        if (IsNone(collision))
        {
            return (null, null);
        }
        if (!IsAuto(collision))
        {
            return (new PlacedCollision(FindMesh(stage, collision)), null);
        }

        var known = session.Library.Prefabs.FirstOrDefault(prefab => prefab.Hash == model.Hash)?.Mesh;
        var candidates = known == null ? CollisionMeshName.GetCandidates(model.Name) : [known.Hash];
        foreach (var candidate in candidates)
        {
            if (stage.Map.HasCollisionMesh(candidate) == true)
            {
                return (new PlacedCollision(candidate), null);
            }
        }
        if (known == null)
        {
            return (null, null);
        }
        if (stage.Map.HasCollisionMesh(known.Hash) == null)
        {
            return (null, $"This stage has no GEOM, so {model.Name} comes without its collision.");
        }
        return await session.Library.ReadMeshAsync(known, EndianBinaryReader.DefaultEndianness) is { } copy
            ? (new PlacedCollision(known.Hash, copy.Mesh), null)
            : (null, $"The collision mesh of {model.Name} could not be read, so it comes without collision.");
    }
}

/// <param name="Bounds">The box around the object in the stage, with its rotation, in whole units.</param>
/// <param name="Shape">Where its part of the static collision comes from. Null when it has none, or none that was added in Haven.</param>
/// <param name="Script">The procedure that places the object.</param>
/// <param name="Marker">The marker that the object takes its position from, or is attached to.</param>
/// <param name="Fixed">What cannot be changed on the map, because the script calculates it.</param>
public sealed record ObjectInfo(
    int Id,
    string Model,
    string ModelHash,
    float[]? Position,
    float[]? Rotation,
    Bounds? Bounds,
    string? Collision,
    string? Shape,
    string? Script,
    int? Marker,
    IReadOnlyList<string>? Fixed,
    string? Note);

public sealed record Bounds(int[] Min, int[] Max);

public sealed record ObjectList(int Total, IReadOnlyList<ObjectInfo> Objects);

public sealed record ObjectResult(ObjectInfo Object, string? Notice);

public sealed record DeleteResult(IReadOnlyList<int> Deleted, string? Notice);

/// <param name="Kind">"collision", "object" or "model", which is a part of the stage itself.</param>
/// <param name="Block">The block of the collision, for edit_collision.</param>
/// <param name="Part">The part of the block.</param>
public sealed record Surface(
    float Y, string Kind, string? Name, int? Object, int? Block, int? Part, IReadOnlyList<string>? Attributes);

public sealed record SurfaceList(IReadOnlyList<Surface> Surfaces);

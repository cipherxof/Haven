using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using HavenStudio.Editors;
using HavenStudio.Formats.Geo;
using HavenStudio.Utils;
using ModelContextProtocol.Server;
using OpenTK.Mathematics;

namespace HavenStudio.Mcp.Tools;

public sealed class MarkerTools(MapSession session)
{
    [McpServerTool(Name = "list_markers", Title = "List markers", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the markers in the GEOM file: named places that scripts use for spawns, effects, sounds and objects. Haven calls them effects.")]
    public MarkerList ListMarkers(
        [Description("Only markers whose name or hash contains this.")] string? text = null,
        [Description("Only the children of the marker with this id.")] int? parent = null,
        [Description("Sorts by the distance to this place, nearest first: [x, y, z].")] float[]? near = null,
        [Description("Only markers that are at most this far from near.")] float? radius = null,
        [Description("The most markers to return, up to 500.")] int limit = 50)
    {
        var stage = session.Stage;
        IEnumerable<CollisionEffectViewModel> markers = parent is { } id
            ? FindMarker(stage, id).Children
            : TreeTraversal.Flatten(stage.Collision.Effects, marker => marker.Children);
        var found = Arguments.Take(markers
            .Select(marker => Describe(stage, marker))
            .Where(marker => Arguments.Matches(text, marker.Name, marker.Hash))
            .Near(near, radius, marker => marker.Position), limit);
        return new MarkerList(found.Total, found.Items);
    }

    [McpServerTool(Name = "add_marker", Title = "Add a marker", Destructive = false, OpenWorld = false)]
    [Description("Adds a marker to the GEOM file. It does nothing until a script uses its name.")]
    public async Task<MarkerResult> AddMarker(
        [Description("The name that scripts use for the marker, or its hash. Only the hash is stored.")] string name,
        [Description("[x, y, z].")] float[] position,
        [Description("[x, y, z] in degrees.")] float[]? rotation = null)
    {
        var stage = await session.BeginEditAsync();
        var hash = Arguments.ReadHash(name);
        var place = Arguments.ReadVector(position, "position");
        var angles = rotation == null ? (Vector3?)null : Arguments.ReadRotation(rotation);
        if (!stage.Collision.CanAddEffect)
        {
            throw new ToolException("This stage has no GEOM file that markers can be added to.");
        }

        CollisionEffectViewModel? marker = null;
        await stage.EditAsync($"add marker {name}", () =>
        {
            stage.Map.AddEffect(place);
            marker = stage.Collision.SelectedEffect
                ?? throw new ToolException("The marker could not be added.");
            marker.NameText = Arguments.Write(hash);
            if (angles != null)
            {
                Transform(stage, marker.Effect, null, angles);
            }
            return Task.CompletedTask;
        });
        return new MarkerResult(Describe(stage, marker!), stage.Notice);
    }

    [McpServerTool(Name = "edit_marker", Title = "Edit a marker", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Moves or turns a marker, together with every object that stands on it. What is left out stays as it is.")]
    public async Task<MarkerResult> EditMarker(
        [Description("The marker's id.")] int id,
        [Description("[x, y, z].")] float[]? position = null,
        [Description("[x, y, z] in degrees.")] float[]? rotation = null)
    {
        var stage = await session.BeginEditAsync();
        var marker = FindMarker(stage, id);
        var place = position == null ? (Vector3?)null : Arguments.ReadVector(position, "position");
        var angles = rotation == null ? (Vector3?)null : Arguments.ReadRotation(rotation);
        await stage.EditAsync($"edit marker {marker.DisplayName}", () =>
        {
            Transform(stage, marker.Effect, place, angles);
            return Task.CompletedTask;
        });
        return new MarkerResult(Describe(stage, marker), stage.Notice);
    }

    [McpServerTool(Name = "delete_marker", Title = "Delete a marker", Destructive = true, OpenWorld = false)]
    [Description("Deletes a marker and its children. Can be undone. Scripts that still use its name can behave differently in the game.")]
    public async Task<DeleteResult> DeleteMarker([Description("The marker's id.")] int id)
    {
        var stage = await session.BeginEditAsync();
        var marker = FindMarker(stage, id);
        var deleted = TreeTraversal.Flatten([marker], child => child.Children)
            .Select(child => stage.Markers.GetId(child.Effect))
            .ToArray();
        await stage.EditAsync($"delete marker {marker.DisplayName}", () =>
        {
            stage.Collision.SelectedEffect = marker;
            stage.Map.DeleteSelectedEffect();
            return stage.Collision.FindEffect(marker.Effect) == null
                ? Task.CompletedTask
                : throw new ToolException(stage.Notice ?? "The marker could not be deleted.");
        });
        return new DeleteResult(deleted, stage.Notice);
    }

    private static void Transform(OpenStage stage, GeoEffect marker, Vector3? position, Vector3? rotation)
    {
        if (stage.Map.TransformEffect(marker, position, rotation) is { } error)
        {
            throw new ToolException(error);
        }
    }

    private static CollisionEffectViewModel FindMarker(OpenStage stage, int id) =>
        stage.Markers.TryGet(id, out var effect) && stage.Collision.FindEffect(effect) is { } marker
            ? marker
            : throw new ToolException($"There is no marker {id}. Use list_markers to get the ids of now.");

    private static MarkerInfo Describe(OpenStage stage, CollisionEffectViewModel marker)
    {
        var effect = marker.Effect;
        var hasPosition = GeoEffectLayout.CanRotate(effect);
        var objects = stage.Script.Placements
            .Where(placement => ReferenceEquals(placement.SourceEffect, effect))
            .Select(stage.Objects.GetId)
            .ToArray();
        return new MarkerInfo(
            stage.Markers.GetId(effect),
            marker.DisplayName,
            Arguments.Write(unchecked((uint)effect.Name)),
            marker.Parent is { } parent ? stage.Markers.GetId(parent.Effect) : null,
            hasPosition ? Arguments.Write(new Vector3(effect.X, effect.Y, effect.Z)) : null,
            hasPosition ? Arguments.WriteRotation(new Vector3(effect.RotationX, effect.RotationY, effect.RotationZ)) : null,
            marker.Children.Count == 0 ? null : marker.Children.Count,
            objects.Length == 0 ? null : objects);
    }
}

/// <param name="Objects">The objects that stand on the marker.</param>
public sealed record MarkerInfo(
    int Id,
    string Name,
    string Hash,
    int? Parent,
    float[]? Position,
    float[]? Rotation,
    int? Children,
    IReadOnlyList<int>? Objects);

public sealed record MarkerList(int Total, IReadOnlyList<MarkerInfo> Markers);

public sealed record MarkerResult(MarkerInfo Marker, string? Notice);

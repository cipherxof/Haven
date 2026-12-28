using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using HavenStudio.Editors;
using HavenStudio.Formats.Lit;
using ModelContextProtocol.Server;
using OpenTK.Mathematics;

namespace HavenStudio.Mcp.Tools;

public sealed class LightTools(MapSession session)
{
    private const string ColorDescription = "[red, green, blue], or with a fourth number for the strength in files that have it, each from 0 to 255.";

    private const string BoxDescription = "One corner of the box that the light shines in: [x, y, z]. Not for point lights.";
    private const float DefaultReach = 500;

    [McpServerTool(Name = "list_lights", Title = "List lights", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the lights in the .lt2 and .lt3 files of the stage. The global light of a file is the sun and the ambient light. Other lights are in groups, and only shine inside the box of their group. Spot, line, parallel and black point lights also have a box of their own, and shine only in there. Character lights do not shine on the stage: they say how characters and objects in their box look.")]
    public LightList ListLights(
        [Description("Only lights whose kind or file contains this, for example \"spot\" or \"global\".")] string? text = null,
        [Description("Sorts by the distance to this place, nearest first: [x, y, z].")] float[]? near = null,
        [Description("Only lights that are at most this far from near.")] float? radius = null,
        [Description("The most lights to return, up to 500.")] int limit = 50)
    {
        var stage = session.Stage;
        var found = Arguments.Take(GetLights(stage)
            .Select(light => Describe(stage, light))
            .Where(light => Arguments.Matches(text, light.Kind, light.File))
            .Near(near, radius, light => light.Position), limit);
        return new LightList(found.Total, found.Items);
    }

    [McpServerTool(Name = "add_light", Title = "Add a light", Destructive = false, OpenWorld = false)]
    [Description("Adds a light with the default values of its kind, and with those that you pass. It gets its own group, unless you pass the group of another light.")]
    public async Task<LightResult> AddLight(
        [Description("[x, y, z].")] float[] position,
        [Description("\"point\", \"spot\", \"line\", \"parallel\", \"black point\", which takes light away, or \"character\", which is a box that says how characters and objects in it look. A new character light looks like the light that was at its place, in a layer over the others. Not used with a group, because all lights of a group are of one kind.")] string kind = "point",
        [Description("The number of the group to add the light to, from list_lights.")] int? group = null,
        [Description("[x, y, z] that the light shines to. A line light goes along it.")] float[]? direction = null,
        [Description(ColorDescription)] int[]? color = null,
        [Description("How far the light reaches. The box of the light gets as large.")] float? range = null,
        [Description(BoxDescription)] float[]? box_min = null,
        [Description("The opposite corner of the box.")] float[]? box_max = null)
    {
        var stage = await session.BeginEditAsync();
        var place = Arguments.ReadVector(position, "position");
        if (stage.Map.PrimaryLightDocument == null)
        {
            throw new ToolException("This stage has no .lt2 or .lt3 file that lights can be added to.");
        }
        var type = kind.Trim().ToLowerInvariant() switch
        {
            "point" => 1u,
            "spot" => 2u,
            "line" => 4u,
            "black point" => 8u,
            "parallel" => 32u,
            "character" => 64u,
            _ => throw new ToolException($"\"{kind}\" is not a kind of light. Use point, spot, line, parallel, black point or character.")
        };
        var neighbour = group is { } number ? FindGroup(stage, number) : null;

        LightEntity? added = null;
        await stage.EditAsync("add light", () =>
        {
            var before = GetLights(stage).Select(GetKey).ToHashSet(ReferenceEqualityComparer.Instance);
            if (neighbour == null)
            {
                stage.Map.AddLightGroup(type, place);
            }
            else
            {
                stage.Map.SelectedOutlineItem = neighbour;
                stage.Map.AddLightToSelectedGroup();
            }
            added = GetLights(stage).FirstOrDefault(light => !before.Contains(GetKey(light)))
                ?? throw new ToolException("Lights of this kind cannot be added.");
            var reach = new Vector3(Math.Max(range ?? 0, DefaultReach));
            var box = box_min == null && box_max == null && added.Box != null ? (place - reach, place + reach) : ReadBox(added, box_min, box_max);
            Change(stage, added, added.CanEditPosition ? place : null, direction, color, null, new LightValues(range), box);
            return Task.CompletedTask;
        });
        return new LightResult(Describe(stage, added!));
    }

    [McpServerTool(Name = "edit_light", Title = "Edit a light", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Changes a light, or the global light of a file. What is left out stays as it is. list_lights shows which values a light has. The box of the group grows when the light would leave it.")]
    public async Task<LightResult> EditLight(
        [Description("The light's id.")] int id,
        [Description("[x, y, z].")] float[]? position = null,
        [Description("[x, y, z] that the light shines to.")] float[]? direction = null,
        [Description(ColorDescription)] int[]? color = null,
        [Description("The colour in the shadow, of global and parallel lights. For character lights, the colour of the side that looks away from the light. " + ColorDescription)] int[]? ambient = null,
        float? range = null,
        [Description("The size of the box that a point light is cut off at.")] float? box_range = null,
        [Description("The length of a line light.")] float? length = null,
        [Description("The inner cone of a spot light: the cosine of its angle.")] float? umbra = null,
        [Description("The outer cone of a spot light: the cosine of its angle.")] float? penumbra = null,
        [Description("The strength of a parallel light.")] float? force = null,
        [Description(BoxDescription + " It moves with the light unless you pass it.")] float[]? box_min = null,
        [Description("The opposite corner of the box.")] float[]? box_max = null,
        [Description("The size of a character light's box: [x, y, z].")] float[]? size = null,
        [Description("How the box of a character light is turned, in degrees: [x, y, z].")] float[]? rotation = null,
        [Description("How far a character light goes on outside its box until it is gone: one distance for all sides, or [low x, below, low z, high x, above, high z]. 0 is a hard edge.")] float[]? fade = null,
        [Description("The layer of a character light and its group, from 0 to 7. Where boxes overlap, the higher layer counts.")] int? layer = null)
    {
        var stage = await session.BeginEditAsync();
        var light = FindLight(stage, id);
        var place = position == null ? (Vector3?)null : Arguments.ReadVector(position, "position");
        await stage.EditAsync($"edit {light.Kind.ToLowerInvariant()} light", () =>
        {
            Change(stage, light, place, direction, color, ambient, new LightValues(range, box_range, length, umbra, penumbra, force), ReadBox(light, box_min, box_max));
            ChangeArea(light, size, rotation, fade, layer);
            return Task.CompletedTask;
        });
        return new LightResult(Describe(stage, light));
    }

    [McpServerTool(Name = "delete_light", Title = "Delete a light", Destructive = true, OpenWorld = false)]
    [Description("Deletes a light, and its group when it was the last one there. Can be undone.")]
    public async Task<DeleteResult> DeleteLight([Description("The light's id.")] int id)
    {
        var stage = await session.BeginEditAsync();
        var light = FindLight(stage, id);
        if (light.Group is not { } group)
        {
            throw new ToolException("A file always has a global light. To turn it off, make its colours black.");
        }
        await stage.EditAsync("delete light", () =>
        {
            stage.Map.SelectedOutlineItem = light;
            if (group.Lights.Count == 1)
            {
                stage.Map.DeleteSelectedLightGroup();
            }
            else
            {
                stage.Map.DeleteSelectedLight();
            }
            return Task.CompletedTask;
        });
        return new DeleteResult([id], stage.Notice);
    }

    private static void Change(
        OpenStage stage,
        LightEntity light,
        Vector3? position,
        float[]? direction,
        int[]? color,
        int[]? ambient,
        LightValues values,
        (Vector3 Min, Vector3 Max)? box)
    {
        if (position is { } place)
        {
            Expect(light.CanEditPosition, "position");
            var way = place - light.GetPosition()!.Value;
            if (light.Box is { } around)
            {
                box ??= (around.Min + way, around.Max + way);
            }
            (light.PositionX, light.PositionY, light.PositionZ) = (place.X, place.Y, place.Z);
        }
        if (direction != null)
        {
            Expect(light.CanEditDirection, "direction");
            var target = Arguments.ReadVector(direction, "direction");
            if (target.LengthSquared < 1e-6f)
            {
                throw new ToolException("The direction has no length.");
            }
            target.Normalize();
            (light.DirectionX, light.DirectionY, light.DirectionZ) = (target.X, target.Y, target.Z);
        }
        if (color != null)
        {
            Expect(light.CanEditColor, "color");
            var parts = ReadColor(color, "color");
            (light.ColorR, light.ColorG, light.ColorB) = (parts[0], parts[1], parts[2]);
            light.ColorA = parts.Length == 4 ? parts[3] : light.ColorA;
        }
        if (ambient != null)
        {
            Expect(light.CanEditAmbient, "ambient");
            var parts = ReadColor(ambient, "ambient");
            (light.AmbientR, light.AmbientG, light.AmbientB) = (parts[0], parts[1], parts[2]);
            light.AmbientA = parts.Length == 4 ? parts[3] : light.AmbientA;
        }
        Set(values.Range, light.HasRange, "range", value => light.RangeValue = value);
        Set(values.BoxRange, light.HasBoxRange, "box_range", value => light.BoxRangeValue = value);
        Set(values.Length, light.HasLength, "length", value => light.LengthValue = value);
        Set(values.Umbra, light.HasUmbra, "umbra", value => light.UmbraValue = value);
        Set(values.Penumbra, light.HasPenumbra, "penumbra", value => light.PenumbraValue = value);
        Set(values.Force, light.HasForce, "force", value => light.ForceValue = value);
        if (box is { } limits)
        {
            light.Box = limits;
            stage.Map.GrowLightGroup(light, limits.Min, limits.Max);
        }
        if (light.IsOutsideGroupBounds)
        {
            stage.Map.SelectedOutlineItem = light;
            stage.Map.GrowSelectedLightBounds();
        }

        void Set(float? value, bool isPossible, string name, Action<float> set)
        {
            if (value is not { } number)
            {
                return;
            }
            Expect(isPossible, name);
            set(float.IsFinite(number) && number >= 0 ? number : throw new ToolException($"{name} cannot be {number}."));
        }

        void Expect(bool isPossible, string name)
        {
            if (!isPossible)
            {
                throw new ToolException($"A {light.Kind.ToLowerInvariant()} light in {light.FileName} has no {name}. Nothing was changed.");
            }
        }
    }

    private static void ChangeArea(LightEntity light, float[]? size, float[]? rotation, float[]? fade, int? layer)
    {
        if (size == null && rotation == null && fade == null && layer == null)
        {
            return;
        }
        if (!light.IsCharacterLight)
        {
            throw new ToolException("Only character lights have a size, a rotation, a fade and a layer. Nothing was changed.");
        }
        if (size != null)
        {
            (light.SizeX, light.SizeY, light.SizeZ) = Arguments.ReadVector(size, "size");
        }
        if (rotation != null)
        {
            (light.TurnX, light.TurnY, light.TurnZ) = Arguments.ReadVector(rotation, "rotation");
        }
        if (fade != null)
        {
            if (fade.Length is not (1 or 6) || fade.Any(distance => !float.IsFinite(distance) || distance < 0))
            {
                throw new ToolException("fade needs one distance or six, and none below 0.");
            }
            var sides = fade.Length == 6 ? fade : Enumerable.Repeat(fade[0], 6).ToArray();
            (light.FadeMinX, light.FadeMinY, light.FadeMinZ) = (sides[0], sides[1], sides[2]);
            (light.FadeMaxX, light.FadeMaxY, light.FadeMaxZ) = (sides[3], sides[4], sides[5]);
        }
        if (layer is { } number)
        {
            light.Layer = number is >= 0 and < LitCharacterLight.LayerCount
                ? number
                : throw new ToolException($"layer has to be from 0 to {LitCharacterLight.LayerCount - 1}.");
        }
    }

    private static (Vector3 Min, Vector3 Max)? ReadBox(LightEntity light, float[]? min, float[]? max)
    {
        if (min == null && max == null)
        {
            return null;
        }
        if (light.Box == null)
        {
            throw new ToolException($"A {light.Kind.ToLowerInvariant()} light has no box of its own. Nothing was changed.");
        }
        if (min == null || max == null)
        {
            throw new ToolException("A box needs box_min and box_max.");
        }
        var (first, second) = (Arguments.ReadVector(min, "box_min"), Arguments.ReadVector(max, "box_max"));
        return (Vector3.ComponentMin(first, second), Vector3.ComponentMax(first, second));
    }

    private static int[] ReadColor(int[] values, string name) =>
        values.Length is 3 or 4 && values.All(value => value is >= 0 and <= 255)
            ? values
            : throw new ToolException($"{name} needs three or four numbers from 0 to 255.");

    private static IEnumerable<LightEntity> GetLights(OpenStage stage) => stage.Map.Outline
        .Single(group => group.Layer == OutlineLayer.Lights).Children
        .OfType<LightFileOutline>()
        .SelectMany(file => file.Children)
        .SelectMany(child => child is LightGroupOutline group ? group.Children : [child])
        .OfType<LightEntity>();

    /// <summary>What a light still is when the outline was built again.</summary>
    private static object GetKey(LightEntity light) => (object?)light.Light ?? light.Session;

    private static LightEntity FindLight(OpenStage stage, int id) =>
        stage.Ids.Lights.TryGet(id, out var key) && GetLights(stage).FirstOrDefault(light => ReferenceEquals(GetKey(light), key)) is { } found
            ? found
            : throw new ToolException($"There is no light {id}. Use list_lights to get the ids of now.");

    private static LightEntity FindGroup(OpenStage stage, int id) =>
        stage.Ids.LightGroups.TryGet(id, out var group) && GetLights(stage).FirstOrDefault(light => ReferenceEquals(light.Group, group)) is { } found
            ? found
            : throw new ToolException($"There is no group {id}. Use list_lights to get the groups of now.");

    private static LightInfo Describe(OpenStage stage, LightEntity light)
    {
        return new LightInfo(
            stage.Ids.Lights.GetId(GetKey(light)),
            light.Kind.ToLowerInvariant(),
            light.FileName,
            light.GetPosition() is { } position ? Arguments.Write(position) : null,
            light.GetDirection() is { } direction
                ? [MathF.Round(direction.X, 4), MathF.Round(direction.Y, 4), MathF.Round(direction.Z, 4)]
                : null,
            light.GetColor() is { } color ? Write(color) : null,
            light.GetAmbient() is { } ambient ? Write(ambient) : null,
            light.HasRange ? light.RangeValue : null,
            light.HasBoxRange ? light.BoxRangeValue : null,
            light.HasLength ? light.LengthValue : null,
            light.HasUmbra ? light.UmbraValue : null,
            light.HasPenumbra ? light.PenumbraValue : null,
            light.HasForce ? light.ForceValue : null,
            light.Box is { } box ? new Bounds(Round(box.Min), Round(box.Max)) : null,
            light.IsCharacterLight
                ? new CharacterBox(
                    [light.SizeX, light.SizeY, light.SizeZ],
                    [light.TurnX, light.TurnY, light.TurnZ],
                    [light.FadeMinX, light.FadeMinY, light.FadeMinZ, light.FadeMaxX, light.FadeMaxY, light.FadeMaxZ],
                    light.Layer)
                : null,
            light.Group is { } group
                ? new LightBox(stage.Ids.LightGroups.GetId(group), group.Lights.Count, new Bounds(Round(group.BoundsMin.Xyz), Round(group.BoundsMax.Xyz)))
                : null);

        static int[] Write(LitColor color) => [color.R, color.G, color.B, color.A];
        static int[] Round(Vector3 corner) =>
            [(int)MathF.Round(corner.X), (int)MathF.Round(corner.Y), (int)MathF.Round(corner.Z)];
    }

    private sealed record LightValues(
        float? Range = null, float? BoxRange = null, float? Length = null, float? Umbra = null, float? Penumbra = null, float? Force = null);
}

/// <param name="Lights">How many lights the group has.</param>
/// <param name="Box">The lights of the group shine only here.</param>
public sealed record LightBox(int Id, int Lights, Bounds Box);

/// <summary>The box of a character light. Its middle is the position of the light.</summary>
/// <param name="Rotation">In degrees.</param>
/// <param name="Fade">How far the light goes on outside the box: low x, below, low z, high x, above, high z.</param>
public sealed record CharacterBox(float[] Size, float[] Rotation, float[] Fade, int Layer);

public sealed record LightInfo(
    int Id,
    string Kind,
    string File,
    float[]? Position,
    float[]? Direction,
    int[]? Color,
    int[]? Ambient,
    float? Range,
    float? BoxRange,
    float? Length,
    float? Umbra,
    float? Penumbra,
    float? Force,
    Bounds? Box,
    CharacterBox? CharacterBox,
    LightBox? Group);

public sealed record LightList(int Total, IReadOnlyList<LightInfo> Lights);

public sealed record LightResult(LightInfo Light);

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HavenStudio.Editors;
using HavenStudio.Formats.Geo;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using ModelContextProtocol.Server;

namespace HavenStudio.Mcp.Tools;

public sealed class CollisionTools(MapSession session)
{
    /// <summary>The parts of a GEOM store distances to each other in this many bytes.</summary>
    private const int LinkUnit = 0x10;

    [McpServerTool(Name = "list_collision", Title = "List collision", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the collision of the stage in blocks, with what each does: Floor carries players, Player and Bullet stop them, Camera stops the camera and so on. find_ground tells the block and the part at a place.")]
    public CollisionList ListCollision(
        [Description("Only blocks with this attribute, for example \"Water\".")] string? attribute = null,
        [Description("Only the block with this id, with all its parts.")] int? block = null,
        [Description("Only the mesh with this name or hash that objects use. Its positions are relative to the object.")] string? mesh = null,
        [Description("Sorts by the distance of the middle of the block to this place, nearest first: [x, y, z].")] float[]? near = null,
        [Description("Only blocks that are at most this far from near.")] float? radius = null,
        [Description("The most blocks to return, up to 500.")] int limit = 30)
    {
        var stage = session.Stage;
        var geometry = GetGeometry(stage);
        var flag = attribute == null ? (ulong?)null : ReadAttribute(attribute);
        var meshes = geometry.GeomRefBlocks
            .SelectMany(pair => pair.Value.Select(item => (Block: item, pair.Key.Hash)))
            .DistinctBy(pair => pair.Block)
            .ToDictionary(pair => pair.Block, pair => pair.Hash);
        var wanted = mesh == null ? [] : CollisionMeshHashes(mesh);
        var found = Arguments.Take((block is { } id ? [FindBlock(stage, id)] : stage.Collision.Blocks.AsEnumerable())
            .Where(item => flag == null || (item.Block.Attribute & flag) != 0)
            .Select(item => (Block: item, Mesh: meshes.GetValueOrDefault(item.Block)))
            // Without a filter only what stands in the stage itself is listed.
            .Where(item => block != null || (mesh == null ? item.Mesh == 0 : wanted.Contains(item.Mesh)))
            .Select(item => Describe(stage, item.Block, item.Mesh, withParts: block != null))
            .Near(near, radius, item => item.Bounds is { } box
                ? [(box.Min[0] + box.Max[0]) / 2f, (box.Min[1] + box.Max[1]) / 2f, (box.Min[2] + box.Max[2]) / 2f]
                : null), limit);
        return new CollisionList(found.Total, found.Items, GeoCollisionAttributes.Definitions.Select(definition => definition.DisplayName).ToArray());
    }

    [McpServerTool(Name = "edit_collision", Title = "Edit collision attributes", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Changes what a piece of collision does, for example lets bullets through. Its shape is changed with export_collision and import_collision.")]
    public async Task<CollisionResult> EditCollision(
        [Description("The block's id, from find_ground or list_collision.")] int block,
        [Description("The number of a part. The default is the whole block.")] int? part = null,
        [Description("Attributes to turn on, for example [\"Player\", \"Camera\"].")] string[]? add = null,
        [Description("Attributes to turn off.")] string[]? remove = null)
    {
        var stage = await session.BeginEditAsync();
        var target = FindBlock(stage, block);
        var on = (add ?? []).Select(ReadAttribute).Aggregate(0ul, (all, flag) => all | flag);
        var off = (remove ?? []).Select(ReadAttribute).Aggregate(0ul, (all, flag) => all | flag);
        if ((on | off) == 0 || (on & off) != 0)
        {
            throw new ToolException((on & off) != 0 ? "The same attribute cannot be turned on and off." : "Pass attributes to add or to remove.");
        }
        var parts = part is { } index
            ? [target.Prims.ElementAtOrDefault(index) ?? throw new ToolException($"Block {block} has no part {index}. Use list_collision with the block to see its parts.")]
            : target.Prims;
        await stage.EditAsync("edit collision attributes", () =>
        {
            Change(stage.Map, target, parts, on, off);
            return Task.CompletedTask;
        });
        return new CollisionResult(Describe(stage, target, 0, withParts: true));
    }

    [McpServerTool(Name = "export_collision", Title = "Copy the collision out of the stage", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Writes the collision with the edits that are not saved yet as a .gltf file, for Blender or a script. Every part is a mesh with its own name, and the materials are named after the attributes.")]
    public async Task<CollisionExport> ExportCollision(
        [Description("The full path of the .gltf file to write. It must not be in the stage or the game.")] string file,
        [Description("Replaces a file that is there already.")] bool overwrite = false)
    {
        var stage = session.Stage;
        GetGeometry(stage);
        var output = StagePath.ReadOutput(session, file, "file");
        if (!output.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolException("The name of the file has to end with .gltf.");
        }
        if (File.Exists(output) && !overwrite)
        {
            throw new ToolException($"{output} exists already. Choose another name, or pass overwrite.");
        }
        var data = stage.Read(stage.GeometryPath!);
        var summary = await Task.Run(() => Edit(stage, data, geometry =>
        {
            using var content = new MemoryStream();
            var exported = GeomMeshExchange.ExportGltf(geometry, content);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllBytes(output, content.ToArray());
            return exported;
        }));
        return new CollisionExport(output, summary.Blocks, summary.Vertices, summary.Triangles);
    }

    [McpServerTool(Name = "import_collision", Title = "Put collision into the stage", Destructive = true, OpenWorld = false)]
    [Description(
        """
        Changes the shape of the collision with a .gltf file. Clears the undo history, but nothing is written before save_stage. Edits of the GEOM that are not saved yet are kept.
        - "move": moves the vertices of a file from export_collision. The meshes, their names and their number of vertices have to be the same.
        - "reshape": also takes new and deleted vertices and faces. The meshes and their names have to be the same.
        - "replace": builds all collision of the stage again from any meshes. The material of a mesh says what it does and what it is made of: "attr_0x20A000834 SAND_A CLBR", with an attribute like in a file from export_collision, a surface and a colour. The last two can be left out. Objects keep their own collision. Markers move to nodes without a mesh that have their names, for example PRP_....
        """)]
    public async Task<CollisionImport> ImportCollision(
        [Description("The full path of the .gltf file.")] string file,
        [Description("\"move\", \"reshape\" or \"replace\".")] string mode)
    {
        var stage = await session.BeginEditAsync();
        var input = StagePath.ReadInput(file);
        var groups = stage.Collision.GeomFile?.GeomGroups.Count ?? 0;
        var kind = mode.Trim().ToLowerInvariant();
        if (kind is not ("move" or "reshape" or "replace"))
        {
            throw new ToolException($"\"{mode}\" is not a mode. Use move, reshape or replace.");
        }
        if (stage.GeometryPath is not { } path)
        {
            if (kind != "replace")
            {
                throw new ToolException("This stage has no GEOM file yet. Only \"replace\" can make one.");
            }
            path = WorkspacePath.Physical(stage.Files.GetPhysicalPath($"{stage.Name}.geom"));
        }

        var data = stage.GeometryPath == null ? null : stage.Read(path);
        var (changed, text, warnings) = await RunAsync(() => Task.Run(() =>
            data == null ? CreateNew() : Edit(stage, data, geometry => Import(geometry, data, input, kind, stage.Files.Endianness))));
        var volumes = kind == "replace" ? StageVolumes.UpdateForOneGroup(stage.Files, groups) : new VolumeUpdate([]);
        text = volumes.Notice == null ? text : $"{text} {volumes.Notice}";
        warnings = volumes.Warning == null ? warnings : [.. warnings, volumes.Warning];
        var result = await FileTools.ChangeAsync(
            stage, "import collision", [new WorkspaceChange(path, changed), .. volumes.Changes], 0, [.. warnings], discardEdits: true);
        return new CollisionImport(text, result.Notice, result.Warnings);

        (byte[], string, IReadOnlyList<string>) CreateNew()
        {
            using var compiled = new MemoryStream();
            var summary = GeomMeshExchange.ImportAsNew(input, compiled, endianness: stage.Files.Endianness);
            return (compiled.ToArray(), $"Built {path.FileName} with {summary.Blocks} blocks from {summary.Triangles} triangles.", summary.Warnings);
        }
    }

    [McpServerTool(Name = "copy_markers", Title = "Take the markers of another GEOM", Destructive = true, OpenWorld = false)]
    [Description("Replaces all markers of the stage with those of another .geom file. Use export_files on the other stage to get one. Clears the undo history, but nothing is written before save_stage.")]
    public async Task<CollisionImport> CopyMarkers(
        [Description("The full path of the .geom file.")] string file)
    {
        var stage = await session.BeginEditAsync();
        var input = StagePath.ReadInput(file);
        GetGeometry(stage);
        var data = stage.Read(stage.GeometryPath!);
        var (changed, count) = await RunAsync(() => Task.Run(() => Edit(stage, data, geometry =>
        {
            using var stream = new StageFiles().OpenRead(input);
            var source = new GeomFile(stream, stage.Files.Endianness);
            var copied = geometry.TransportEffectsFrom(source);
            return (Save(geometry, stage.Files.Endianness), copied);
        })));
        var result = await FileTools.ChangeAsync(
            stage, "copy markers", [new WorkspaceChange(stage.GeometryPath!, changed)], 0, [], discardEdits: true);
        return new CollisionImport($"The stage has the {count} markers of {Path.GetFileName(input)}.", result.Notice, result.Warnings);
    }

    internal static IReadOnlyList<string> DescribeAttributes(ulong attributes) => GeoCollisionAttributes.Definitions
        .Where(definition => (attributes & definition.Flag) != 0)
        .Select(definition => definition.DisplayName)
        .ToArray();

    private static (byte[], string, IReadOnlyList<string>) Import(
        GeomFile geometry, byte[] before, string file, string mode, Extensions.Endianness byteOrder)
    {
        switch (mode)
        {
            case "move":
                var moved = GeomMeshExchange.ImportPositions(geometry, file);
                return (moved.UpdatedVertices == 0 ? before : Save(geometry, byteOrder), $"Moved {moved.UpdatedVertices} vertices.", moved.Warnings);
            case "reshape":
                var reshaped = GeomMeshExchange.ImportTopology(geometry, file);
                return (reshaped.UpdatedBlocks == 0 ? before : Save(geometry, byteOrder), $"Built {reshaped.UpdatedBlocks} blocks again from {reshaped.Triangles} triangles.", reshaped.Warnings);
            default:
                var (summary, markers, compiled) = GeomMeshExchange.BuildMap(geometry, file, byteOrder);
                return (compiled, $"Replaced all collision with {summary.Triangles} triangles in {summary.Blocks} blocks, and moved {markers} markers.", summary.Warnings);
        }
    }

    private static async Task<T> RunAsync<T>(Func<Task<T>> import)
    {
        try
        {
            return await import();
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Text.Json.JsonException or IOException or NotSupportedException)
        {
            throw new ToolException($"The file cannot be used: {exception.Message} Nothing was changed.");
        }
    }

    private static T Edit<T>(OpenStage stage, byte[] data, Func<GeomFile, T> edit)
    {
        var geometry = new GeomFile(new MemoryStream(data, writable: false), stage.Files.Endianness);
        try
        {
            return edit(geometry);
        }
        finally
        {
            geometry.CloseStream();
        }
    }

    private static byte[] Save(GeomFile geometry, Extensions.Endianness byteOrder)
    {
        using var compiled = new MemoryStream();
        geometry.Save(compiled, byteOrder);
        return compiled.ToArray();
    }

    /// <summary>
    /// A block has every attribute of its parts, and so does a field, which is the box around other parts. The game
    /// would not look inside for an attribute that they do not have.
    /// </summary>
    private static void Change(
        MapEditorViewModel map, CollisionBlockViewModel block, IReadOnlyList<CollisionPrimViewModel> parts, ulong on, ulong off)
    {
        var before = GetUnion(block.Prims);
        var fields = FindFields(block);
        foreach (var part in parts)
        {
            var fieldBefore = fields.TryGetValue(part, out var field) ? GetUnion(field.Children) : 0;
            map.SetCollisionAttribute(part, (part.Prim.Attribute | on) & ~off);
            if (field != null)
            {
                map.SetCollisionAttribute(field.Field, (field.Field.Prim.Attribute & ~fieldBefore) | GetUnion(field.Children));
            }
        }
        map.SetCollisionAttribute(block, (block.Block.Attribute & ~before) | GetUnion(block.Prims));

        static ulong GetUnion(IEnumerable<CollisionPrimViewModel> parts) =>
            parts.Aggregate(0ul, (all, part) => all | part.Prim.Attribute);
    }

    private static Dictionary<CollisionPrimViewModel, PartField> FindFields(CollisionBlockViewModel block)
    {
        var parts = block.Prims.ToDictionary(part => part.Prim.Offset);
        var result = new Dictionary<CollisionPrimViewModel, PartField>();
        foreach (var field in block.Prims.Where(part => part.Prim.Child != 0))
        {
            var children = new List<CollisionPrimViewModel>();
            var next = field.Prim.Offset + field.Prim.Child * LinkUnit;
            while (parts.TryGetValue(next, out var child) && !children.Contains(child))
            {
                children.Add(child);
                if (child.Prim.Next == 0)
                {
                    break;
                }
                next = child.Prim.Offset + child.Prim.Next * LinkUnit;
            }
            children.ForEach(child => result[child] = new PartField(field, children));
        }
        return result;
    }

    private static GeomFile GetGeometry(OpenStage stage) =>
        stage.Collision.GeomFile ?? throw new ToolException("This stage has no GEOM file, so it has no collision.");

    private static CollisionBlockViewModel FindBlock(OpenStage stage, int id) =>
        stage.Ids.Blocks.TryGet(id, out var block) && stage.Collision.Blocks.FirstOrDefault(item => item.Block == block) is { } found
            ? found
            : throw new ToolException($"There is no block {id}. Use find_ground or list_collision to get the ids of now.");

    private static HashSet<uint> CollisionMeshHashes(string mesh) =>
        [Arguments.ReadHash(mesh), .. Services.Game.CollisionMeshName.GetCandidates(mesh.Trim())];

    private static ulong ReadAttribute(string name)
    {
        var wanted = Simplify(name);
        return GeoCollisionAttributes.Definitions.FirstOrDefault(definition => Simplify(definition.DisplayName) == wanted) is { Flag: not 0 } found
            ? found.Flag
            : throw new ToolException($"There is no attribute \"{name}\". There are {string.Join(", ", GeoCollisionAttributes.Definitions.Select(definition => definition.DisplayName))}.");

        static string Simplify(string text) => string.Concat(text.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
    }

    private static CollisionInfo Describe(OpenStage stage, CollisionBlockViewModel block, uint mesh, bool withParts) => new(
        stage.Ids.Blocks.GetId(block.Block),
        mesh == 0 ? null : Arguments.Write(mesh),
        ObjectTools.GetBounds(stage.Collision.FindBlockModel(block) is { } model ? [model] : []),
        DescribeAttributes(block.Block.Attribute),
        $"attr_0x{block.Block.Attribute:X}",
        block.Prims.Count(IsShape),
        withParts
            ? block.Prims.Where(IsShape).Select(part => new CollisionPart(part.Index, part.TypeName, DescribeAttributes(part.Prim.Attribute))).ToArray()
            : null);

    private static bool IsShape(CollisionPrimViewModel part) => part.Prim.GetPrimType() != Geom.Primitive.GEO_FIELD;

    private sealed record PartField(CollisionPrimViewModel Field, IReadOnlyList<CollisionPrimViewModel> Children);
}

public sealed record CollisionPart(int Part, string Type, IReadOnlyList<string> Attributes);

/// <param name="Mesh">The mesh that the block belongs to, when objects use it.</param>
/// <param name="Attributes">What any part of the block does.</param>
/// <param name="Material">The attributes the way a .gltf file for import_collision names them.</param>
/// <param name="Parts">How many parts the block has.</param>
public sealed record CollisionInfo(
    int Block,
    string? Mesh,
    Bounds? Bounds,
    IReadOnlyList<string> Attributes,
    string Material,
    int Parts,
    IReadOnlyList<CollisionPart>? PartList);

/// <param name="KnownAttributes">All attributes that there are.</param>
public sealed record CollisionList(int Total, IReadOnlyList<CollisionInfo> Blocks, IReadOnlyList<string> KnownAttributes);

public sealed record CollisionResult(CollisionInfo Block);

public sealed record CollisionExport(string File, int Blocks, int Vertices, int Triangles);

public sealed record CollisionImport(string Result, string? Notice, IReadOnlyList<string>? Warnings);

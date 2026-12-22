using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HavenStudio.Editors.Navigation;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;
using HavenStudio.Navigation;
using HavenStudio.Services.Workspace;
using ModelContextProtocol.Server;
using OpenTK.Mathematics;

namespace HavenStudio.Mcp.Tools;

public sealed class NavigationTools(MapSession session)
{
    [McpServerTool(Name = "list_nodes", Title = "List navigation nodes", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the nodes that computer players walk between, and their links, from the .zon file of the stage. A zone is a separate set of nodes.")]
    public NodeList ListNodes(
        [Description("Only the nodes of this zone.")] int? zone = null,
        [Description("Sorts by the distance to this place, nearest first: [x, y, z].")] float[]? near = null,
        [Description("Only nodes that are at most this far from near.")] float? radius = null,
        [Description("The most nodes to return, up to 500.")] int limit = 100)
    {
        var stage = session.Stage;
        var zones = GetGraph(stage).Document.Zones;
        var found = Arguments.Take(Enumerable.Range(0, zones.Count)
            .Where(index => zone == null || index == zone)
            .SelectMany(index => Enumerable.Range(0, zones[index].Nodes.Count).Select(node => Describe(zones, index, node)))
            .Near(near, radius, node => node.Position), limit);
        return new NodeList(found.Total, found.Items);
    }

    [McpServerTool(Name = "edit_node", Title = "Edit a navigation node", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Moves a node or changes its size. Links keep their distances, which decide the way that is taken. Use link_nodes to set new ones. Nodes cannot be added or deleted one by one, see generate_navigation.")]
    public async Task<NodeInfo> EditNode(
        int zone,
        int node,
        [Description("[x, y, z].")] float[]? position = null,
        [Description("[x, y, z].")] float[]? size = null)
    {
        var stage = await session.BeginEditAsync();
        var before = Find(GetGraph(stage), zone, node);
        var place = position == null ? before.Position : Convert(Arguments.ReadVector(position, "position"));
        var extent = size == null ? before.Size : Convert(Arguments.ReadVector(size, "size"));
        await EditAsync(stage, $"edit node {node}", graph => stage.Map.EditNavigation(history => graph.EditNode(zone, node, place, extent, history)));
        return Describe(GetGraph(stage).Document.Zones, zone, node);

        static ZonVector Convert(Vector3 value) => new(value.X, value.Y, value.Z);
    }

    [McpServerTool(Name = "link_nodes", Title = "Link navigation nodes", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Lets computer players walk between two nodes of a zone, changes the distance of a link, or removes it. A node has at most twelve links.")]
    public async Task<NodeInfo> LinkNodes(
        int zone,
        int from,
        int to,
        [Description("What the way costs. The default is the distance between the nodes.")] int? distance = null,
        [Description("Also does it for the way back.")] bool both_ways = true,
        [Description("Removes the link.")] bool remove = false)
    {
        var stage = await session.BeginEditAsync();
        var graph = GetGraph(stage);
        var (start, end) = (Find(graph, zone, from).Position, Find(graph, zone, to).Position);
        // The files of the game have the straight distance, rounded down.
        var length = distance ?? Math.Max(1, (int)new Vector3d(start.X - end.X, start.Y - end.Y, start.Z - end.Z).Length);
        await EditAsync(stage, remove ? $"unlink nodes {from} and {to}" : $"link nodes {from} and {to}", current =>
            stage.Map.EditNavigation(history => current.SetLink(zone, from, to, remove ? null : length, both_ways, history)));
        return Describe(GetGraph(stage).Document.Zones, zone, from);
    }

    [McpServerTool(Name = "generate_navigation", Title = "Generate navigation", Destructive = true, OpenWorld = false)]
    [Description("Builds the .zon and .nv2 files of the stage again from its collision, for example after the floor or walls changed. Only the largest connected area with even floors gets nodes, so rough ground can leave you with a few: check the number in the answer. Replaces all nodes and their edits, and clears the undo history. Nothing is written before save_stage. Can take a minute.")]
    public async Task<NavigationResult> GenerateNavigation(
        [Description("How many cells of 0.25 metres are between two nodes, from 1 to 512. The default is as few as fit into the file.")] int? node_stride = null)
    {
        var stage = await session.BeginEditAsync();
        if (stage.GeometryPath is not { } geometry)
        {
            throw new ToolException("This stage has no GEOM file to build navigation from.");
        }
        if (node_stride is < 1 or > 512)
        {
            throw new ToolException("node_stride has to be from 1 to 512.");
        }
        var navigation = stage.Map.NavigationEditor;
        // The nodes of now show on which floors the game walks.
        var options = navigation.ZonDocument is { } known ? NavigationGenerator.FromReferenceZon(known.Document) : null;
        if (node_stride is { } stride)
        {
            options = (options ?? new NavBuildOptions()) with { NodeStride = stride };
        }
        var data = stage.Read(geometry);
        var byteOrder = stage.Files.Endianness;
        NavigationOutput output;
        try
        {
            output = await Task.Run(() =>
            {
                var source = new GeomFile(new MemoryStream(data, writable: false), byteOrder);
                try
                {
                    return NavigationGenerator.Generate(
                        source, options, new ZonGenerateOptions { Endianness = byteOrder }, new Nv2GenerateOptions { Endianness = byteOrder });
                }
                finally
                {
                    source.CloseStream();
                }
            });
        }
        catch (InvalidDataException exception)
        {
            throw new ToolException($"Navigation could not be built: {exception.Message} Nothing was changed.");
        }

        var name = Path.GetFileNameWithoutExtension(geometry.FileName);
        var result = await FileTools.ChangeAsync(
            stage,
            "generate navigation",
            [
                new WorkspaceChange(navigation.ZonDocument?.Path ?? Place(".zon"), output.Zon),
                new WorkspaceChange(navigation.Nv2Document?.Path ?? Place(".nv2"), output.Nv2)
            ],
            0,
            [],
            discardEdits: true);
        return new NavigationResult(
            output.Graph.Nodes.Length, output.Graph.Edges.Length, output.Options.NodeStride, result.Files, result.Notice, result.Warnings);

        WorkspacePath Place(string extension) =>
            stage.Files.Snapshot!.WithExtension(extension).FirstOrDefault(file => Path.GetFileNameWithoutExtension(file.Name) == name)?.Path
            ?? WorkspacePath.Physical(Path.Combine(stage.Files.RootPath, name + extension));
    }

    private static async Task EditAsync(OpenStage stage, string description, Action<ZonDocumentSession> edit)
    {
        try
        {
            await stage.EditAsync(description, () =>
            {
                edit(GetGraph(stage));
                return Task.CompletedTask;
            });
        }
        catch (InvalidDataException exception)
        {
            throw new ToolException($"{exception.Message} Nothing was changed.");
        }
    }

    private static ZonDocumentSession GetGraph(OpenStage stage) =>
        stage.Map.NavigationEditor.ZonDocument
        ?? throw new ToolException("This stage has no .zon file. Use generate_navigation to make one.");

    private static ZonNode Find(ZonDocumentSession graph, int zone, int node) =>
        graph.Document.Zones.ElementAtOrDefault(zone)?.Nodes.ElementAtOrDefault(node)
        ?? throw new ToolException($"There is no node {node} in zone {zone}. Use list_nodes to see them.");

    private static NodeInfo Describe(IReadOnlyList<ZonZone> zones, int zone, int index)
    {
        var node = zones[zone].Nodes[index];
        return new NodeInfo(
            zone,
            index,
            Arguments.Write(new Vector3(node.Position.X, node.Position.Y, node.Position.Z)),
            Arguments.Write(new Vector3(node.Size.X, node.Size.Y, node.Size.Z)),
            node.Links.Take(node.LinkCount).Select(link => new NodeLink(link.LinkId, link.Distance)).ToArray());
    }
}

public sealed record NodeLink(int Node, int Distance);

public sealed record NodeInfo(int Zone, int Node, float[] Position, float[] Size, IReadOnlyList<NodeLink> Links);

public sealed record NodeList(int Total, IReadOnlyList<NodeInfo> Nodes);

public sealed record NavigationResult(
    int Nodes, int Links, int NodeStride, IReadOnlyList<ChangedFile> Files, string? Notice, IReadOnlyList<string>? Warnings);

using System.Buffers.Binary;
using Avalonia;
using Avalonia3DControl.Core.Cameras;
using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Zon;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

/// <summary>The movement graph over the viewport: what it holds, where it appears, and what a click hits.</summary>
public sealed class NavigationGraphTests
{
    private static readonly Size Viewport = new(1200, 800);
    private static readonly NavigationSceneFilter Everything = new();

    [Fact]
    public void Graph_joins_both_directions_of_a_link_and_fades_the_other_zones()
    {
        // Three nodes that all link to each other, in both directions.
        var graph = NavigationGraph.Create(OneZone(), null, Everything);
        Assert.Equal(3, graph.Nodes.Count);
        Assert.Equal(3, graph.Links.Count);
        Assert.All(graph.Nodes, node => Assert.True(node is { IsShown: true, IsFaded: false }));

        var zones = NavigationGraph.Create(TwoZones(), 1, Everything);
        Assert.Equal([true, true, false], zones.Nodes.Select(node => node.IsFaded));
        Assert.Equal(new NavigationGraphLink(0, 1), Assert.Single(zones.Links));
        Assert.Equal(2, zones.IndexOf(1, 0));
        Assert.Equal(-1, zones.IndexOf(1, 1));

        var moved = zones.WithNodeAt(2, new Vector3(1, 2, 3));
        Assert.Equal(new Vector3(1, 2, 3), moved.Nodes[2].Position);
        Assert.Equal(new Vector3(0, 200, 0), zones.Nodes[2].Position);
        Assert.Equal(2, moved.IndexOf(1, 0));
    }

    [Fact]
    public void Filters_hide_nodes_but_keep_links_that_lead_to_a_shown_one()
    {
        var upstairs = NavigationGraph.Create(OneZone(), null, new NavigationSceneFilter(MinimumY: 400));
        Assert.Equal([false, false, true], upstairs.Nodes.Select(node => node.IsShown));
        Assert.Equal(2, upstairs.Links.Count);
        Assert.All(upstairs.Links, link => Assert.True(link.From == 2 || link.To == 2));

        var isolated = NavigationGraph.Create(TwoZones(), null, new NavigationSceneFilter(ZoneIndex: 1));
        Assert.Equal([false, false, true], isolated.Nodes.Select(node => node.IsShown));
        Assert.Empty(isolated.Links);
    }

    [Fact]
    public void Clicks_hit_nodes_at_their_size_on_screen_from_any_distance()
    {
        var graph = NavigationGraph.Create(OneZone(), null, Everything);
        foreach (var distance in new[] { 1000f, 300_000f })
        {
            var view = View(graph, Camera(new Vector3(0, 0, distance), Vector3.Zero));
            var point = view.Nodes.Single(node => node.Index == 0).Point;
            Assert.Equal(new Point(600, 400), new Point(Math.Round(point.X), Math.Round(point.Y)));
            Assert.Equal(0, view.HitTest(point + new Vector(-8, 0), onlyNodesInSight: true)?.NodeIndex);
            Assert.Null(view.HitTest(point + new Vector(-12, 0), onlyNodesInSight: false));
        }
    }

    [Fact]
    public void A_click_on_a_link_selects_its_nearer_end_that_is_shown()
    {
        var camera = Camera(new Vector3(0, 0, 2000), Vector3.Zero);
        var view = View(NavigationGraph.Create(OneZone(), null, Everything), camera);
        var (left, right) = (Point(view, 0), Point(view, 1));
        Assert.Equal(0, view.HitTest(left + (right - left) * 0.3 + new Vector(0, 3), false)?.NodeIndex);
        Assert.Equal(1, view.HitTest(left + (right - left) * 0.7 + new Vector(0, 3), false)?.NodeIndex);
        Assert.Null(view.HitTest(left + (right - left) * 0.7 + new Vector(0, 3), onlyNodesInSight: true));

        // Node 0 is hidden, so its end of the link leads to node 2.
        var upstairs = View(NavigationGraph.Create(OneZone(), null, new NavigationSceneFilter(MinimumY: 400)), camera);
        var bottom = ScreenProjection.Project(Matrix(camera), Viewport, Vector3.Zero)!.Value;
        Assert.Null(upstairs.HitTest(bottom + new Vector(-7, 0), false));
        Assert.Equal(2, upstairs.HitTest(bottom + (Point(upstairs, 2) - bottom) * 0.1, false)?.NodeIndex);
    }

    [Fact]
    public void Nodes_behind_walls_give_way_to_visible_ones_and_to_other_objects()
    {
        var graph = NavigationGraph.Create(OneZone(), null, Everything)
            .WithNodeAt(1, new Vector3(4, 0, 0));
        var sight = new NavigationSight([false, true, true], [true, true, true]);
        var view = NavigationGraphView.Create(graph, Matrix(Camera(new Vector3(0, 0, 1000), Vector3.Zero)), Viewport, sight);
        Assert.Equal(1, view.HitTest(Point(view, 0), onlyNodesInSight: false)?.NodeIndex);
        Assert.Equal(0, view.HitTest(Point(view, 0) + new Vector(-7, 0), onlyNodesInSight: false)?.NodeIndex);
        Assert.Null(view.HitTest(Point(view, 0) + new Vector(-7, 0), onlyNodesInSight: true));
    }

    [Fact]
    public void Lines_are_cut_where_they_pass_the_camera()
    {
        var matrix = Matrix(Camera(new Vector3(0, 0, 1000), Vector3.Zero));
        var line = ScreenProjection.ProjectLine(matrix, Viewport, new Vector3(0, -100, 0), new Vector3(0, -100, 5000));
        Assert.NotNull(line);
        Assert.Equal(600, line.Value.Start.X, 1);
        Assert.Equal(600, line.Value.End.X, 1);
        Assert.InRange(line.Value.End.Y, 800, 900);
        Assert.Null(ScreenProjection.ProjectLine(matrix, Viewport, new Vector3(0, 0, 2000), new Vector3(0, 0, 5000)));
        Assert.Null(ScreenProjection.ProjectLine(matrix, Viewport, new Vector3(9000, 0, 0), new Vector3(9000, 90, 0)));
    }

    [Fact]
    public void Labels_need_room_except_for_the_selected_node()
    {
        var graph = NavigationGraph.Create(OneZone(), null, Everything)
            .WithNodeAt(1, new Vector3(6, 0, 0));
        var view = View(graph, Camera(new Vector3(0, 0, 2000), Vector3.Zero));
        var labels = view.PlaceLabels(_ => new Size(20, 16), selected: -1);
        Assert.Contains(labels, label => label.Index == 2);
        Assert.Single(labels, label => label.Index is 0 or 1);
        Assert.All(labels, label => Assert.DoesNotContain(
            labels, other => other.Index != label.Index && other.Box.Intersects(label.Box)));
        foreach (var selected in new[] { 0, 1 })
        {
            Assert.Equal(selected, view.PlaceLabels(_ => new Size(20, 16), selected).Single(label => label.Index is 0 or 1).Index);
        }

        var hidden = new NavigationSight([true, true, false], [true, true, true]);
        view = NavigationGraphView.Create(graph, Matrix(Camera(new Vector3(0, 0, 2000), Vector3.Zero)), Viewport, hidden);
        Assert.DoesNotContain(view.PlaceLabels(_ => new Size(20, 16), selected: -1), label => label.Index == 2);
    }

    [Fact]
    public void Walls_hide_what_is_behind_them_but_glass_and_fences_do_not()
    {
        var graph = NavigationGraph.Create(OneZone(), null, Everything);
        var eye = new Vector3(0, 0, 9000);
        // In front of nodes 0 and 1, and too low for node 2.
        var wall = Wall(new Vector3(0, 0, 4000), 400);
        var blockers = SightBlockers.Collect([wall], SightBlockers.None);
        var sight = NavigationSight.Find(graph, blockers, eye);
        Assert.Equal([false, false, true], sight.Nodes);
        Assert.False(sight.Links[graph.Links.ToList().IndexOf(new NavigationGraphLink(0, 1))]);
        Assert.Same(blockers, SightBlockers.Collect([wall], blockers));

        wall.Position += new Vector3(5000, 0, 0);
        var moved = SightBlockers.Collect([wall], blockers);
        Assert.NotSame(blockers, moved);
        Assert.All(NavigationSight.Find(graph, moved, eye).Nodes, Assert.True);

        // A surface right at the node, such as the floor it lies on, does not hide it.
        wall.Position = new Vector3(0, 0, 100);
        Assert.All(NavigationSight.Find(graph, SightBlockers.Collect([wall], moved), eye).Nodes, Assert.True);

        wall.Position = new Vector3(0, 0, 4000);
        foreach (var change in new Action<Model3D>[] { m => m.Visible = false, m => m.BlendEnabled = true, m => m.AlphaTestRef = 0.5f })
        {
            var other = Wall(wall.Position, 400);
            change(other);
            Assert.All(NavigationSight.Find(graph, SightBlockers.Collect([other], SightBlockers.None), eye).Nodes, Assert.True);
        }
    }

    [Fact]
    public void The_largest_stages_have_a_color_for_every_zone()
    {
        Assert.True(ZoneColors.Count >= 19);
        Assert.Equal(ZoneColors.Count, Enumerable.Range(0, ZoneColors.Count).Select(i => ZoneColors.Of(i).Color).Distinct().Count());
        Assert.Equal(ZoneColors.Of(0), ZoneColors.Of(ZoneColors.Count));
    }

    [Fact]
    public void Muting_changes_only_the_stage_and_its_objects()
    {
        var host = new SceneHost();
        var (stage, portal, added) = (new Model3D(), new Model3D(), new Model3D());
        host.ReplaceLayer(SceneLayer.VisualModels, [stage]);
        host.ReplaceLayer(SceneLayer.Navigation, [portal]);
        host.MuteVisualModels(0.6f);
        host.ReplaceLayer(SceneLayer.VisualModels, [stage, added]);
        Assert.Equal([0.6f, 0f, 0.6f], new[] { stage, portal, added }.Select(model => model.Mute));
        host.MuteVisualModels(0);
        Assert.Equal([0f, 0f], new[] { stage, added }.Select(model => model.Mute));
    }

    private static NavigationGraphView View(NavigationGraph graph, Camera camera) =>
        NavigationGraphView.Create(graph, Matrix(camera), Viewport, sight: null);

    private static Point Point(NavigationGraphView view, int index) => view.Nodes.Single(node => node.Index == index).Point;

    private static Matrix4 Matrix(Camera camera) => camera.GetViewMatrix() * camera.GetProjectionMatrix();

    private static Camera Camera(Vector3 position, Vector3 target) => new()
    {
        Position = position,
        Target = target,
        Up = Vector3.UnitY,
        AspectRatio = (float)(Viewport.Width / Viewport.Height),
        FieldOfView = MathHelper.DegreesToRadians(45),
        NearPlane = 10,
        FarPlane = 10_000_000,
        Mode = ProjectionMode.Perspective
    };

    /// <summary>A square that faces the camera, with the given half width.</summary>
    private static Model3D Wall(Vector3 position, float size) => new()
    {
        Positions = [-size, -size, 0, size, -size, 0, size, size, 0, -size, size, 0],
        Indices = [0, 1, 2, 0, 2, 3],
        VertexCount = 4,
        IndexCount = 6,
        Position = position
    };

    private static ZonFile OneZone() => ZonFile.Read(new MemoryStream(NavigationFixtures.Zon()));

    private static ZonFile TwoZones()
    {
        byte[] file = new byte[0x1C4];
        WriteUInt32(file, 0x00, ZonFile.ArcadeVersion);
        WriteUInt32(file, 0x04, (uint)file.Length);
        WriteUInt32(file, 0x08, 2); // zone count
        WriteUInt32(file, 0x0C, 0x10); // zone table offset

        // Zone 0: 2 nodes at 0x38.
        WriteUInt32(file, 0x10, 0);
        WriteUInt32(file, 0x14, 0x0000ABCD);
        WriteUInt16(file, 0x18, 2);
        WriteUInt16(file, 0x1A, 0);
        WriteUInt32(file, 0x1C, 0);
        WriteUInt32(file, 0x20, 0x38);

        // Zone 1: 1 node at 0x140.
        WriteUInt32(file, 0x24, 1);
        WriteUInt32(file, 0x28, 0x0000DEF0);
        WriteUInt16(file, 0x2C, 1);
        WriteUInt16(file, 0x2E, 0);
        WriteUInt32(file, 0x30, 0);
        WriteUInt32(file, 0x34, 0x140);

        // Node 0 @0x38: id 1, 1 active link to node id 2, at (0,0,0).
        WriteUInt16(file, 0x38, 1);
        file[0x3A] = 0;
        file[0x3B] = 1;
        WriteUInt32(file, 0x3C, 0x00001111);
        WriteUInt32(file, 0x44, 2); // link id
        WriteUInt32(file, 0x48, 100); // link distance
        WriteSingle(file, 0xA4, 0);
        WriteSingle(file, 0xB0, 1);

        // Node 1 @0xBC: id 2, no links, at (100,0,0).
        WriteUInt16(file, 0xBC, 2);
        file[0xBE] = 0;
        file[0xBF] = 0;
        WriteUInt32(file, 0xC0, 0x00002222);
        WriteSingle(file, 0x128, 100);
        WriteSingle(file, 0x134, 1);

        // Node 2 @0x140 (zone 1): id 3, no links, at (0,200,0).
        WriteUInt16(file, 0x140, 3);
        file[0x142] = 1;
        file[0x143] = 0;
        WriteUInt32(file, 0x144, 0x00003333);
        WriteSingle(file, 0x1B0, 200); // position Y (X @0x1AC, Z @0x1B4 stay 0)
        WriteSingle(file, 0x1B8, 1);

        return ZonFile.Read(new MemoryStream(file));
    }

    private static void WriteUInt16(Span<byte> destination, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), value);

    private static void WriteUInt32(Span<byte> destination, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(offset, 4), value);

    private static void WriteSingle(Span<byte> destination, int offset, float value) =>
        WriteUInt32(destination, offset, unchecked((uint)BitConverter.SingleToInt32Bits(value)));
}

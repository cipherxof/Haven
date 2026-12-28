using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Threading;
using HavenStudio.Editors;
using HavenStudio.Editors.Navigation;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Editors;

/// <summary>Scene list, modes, inspector flags and search, on real light and navigation documents.</summary>
public sealed class MapEditorShellTests
{
    [Fact]
    public void Scene_list_flattens_expanded_items_only() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        var tree = stage.Tree;
        Assert.Equal(
            ["Stage models", "Placements", "Collision", "Effects", "Cameras", "Lights", "Navigation"],
            Titles(tree).Take(7));
        Assert.Equal(7, tree.Rows.Count);

        var lights = Row(tree, "Lights");
        tree.Toggle(lights);
        var file = Row(tree, "mo_st01_d.lt2");
        Assert.Equal(1, file.Depth);
        tree.Toggle(file);
        Assert.Contains("Global light", Titles(tree));
        var expanded = tree.Rows.Count;

        tree.Toggle(lights);
        Assert.Equal(7, tree.Rows.Count);
        tree.Toggle(lights);
        Assert.Equal(expanded, tree.Rows.Count);

        // A refresh recreates the light outline, and the open items stay open.
        stage.Map.AddLightGroup();
        tree.Rebuild();
        Assert.True(Row(tree, "mo_st01_d.lt2").IsExpanded);
        Assert.True(tree.Rows.Count > expanded);
    });

    [Fact]
    public void Scene_list_filter_keeps_ancestors_and_restores_expansion() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        var tree = stage.Tree;

        tree.Filter = "Node 1";
        Assert.Equal(["Navigation", "stage.zon"], Titles(tree).Take(2));
        Assert.Contains(tree.Rows, row => row is SceneTreeRow { Title: "Node 1" });
        Assert.DoesNotContain(tree.Rows, row => row is SceneTreeRow { Title: "Node 2" });

        tree.Filter = "nothing has this name";
        Assert.True(tree.HasNoMatches);

        tree.Filter = string.Empty;
        Assert.Equal(7, tree.Rows.Count);
    });

    [Fact]
    public void Scene_list_and_navigation_share_one_selection() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        var revealed = -1;
        stage.Tree.RevealRequested += index => revealed = index;

        // As a click on a node in the viewport does.
        stage.Map.NavigationEditor.SelectPrimitive(new NavigationPrimitive(false, 0, 1, 0));

        var row = Assert.IsType<SceneTreeRow>(stage.Tree.SelectedRow);
        Assert.Equal("Node 1", row.Title);
        Assert.Equal(stage.Tree.Rows.IndexOf(row), revealed);
        Assert.Same(stage.Map.NavigationEditor, stage.Map.InspectorItem);

        // As a click on a light in the list does.
        var light = stage.Map.Outline.Single(group => group.Layer == OutlineLayer.Lights).Children
            .OfType<LightFileOutline>().First().Children.OfType<LightGroupOutline>().First().Children
            .OfType<LightEntity>().First();
        stage.Map.SelectedOutlineItem = light;
        Assert.Null(stage.Map.NavigationEditor.Selected);
        Assert.Same(light, stage.Map.InspectorItem);
        Assert.Same(light, Assert.IsType<SceneTreeRow>(stage.Tree.SelectedRow).Item);

        // And back, from the list this time.
        stage.Tree.Filter = "Node 2";
        Click(stage.Tree, "Node 2");
        Assert.Equal(2, stage.Map.NavigationEditor.Selected?.NodeIndex);
        Assert.Null(stage.Map.SelectedEntity);
    });

    [Fact]
    public void List_control_keeps_the_selected_row_when_rows_are_replaced() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        stage.Tree.Filter = "Node";
        var list = SceneList(stage.Tree);
        Click(stage.Tree, "Node 1");
        Assert.Same(stage.Tree.SelectedRow, list.SelectedItem);

        stage.Tree.Rebuild();

        Assert.Equal("Node 1", Assert.IsType<SceneTreeRow>(list.SelectedItem).Title);
        Assert.Same(stage.Tree.SelectedRow, list.SelectedItem);
        Assert.Equal(1, stage.Map.NavigationEditor.Selected?.NodeIndex);
    });

    [Fact]
    public void List_control_selects_several_rows_and_keeps_them_when_rows_are_replaced() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        stage.Tree.Filter = "Light";
        var lights = stage.Tree.Rows.OfType<SceneTreeRow>()
            .Where(row => row.Item is LightEntity { CanEditStructure: true }).Take(2).ToArray();
        var indexes = lights.Select(row => stage.Tree.Rows.IndexOf(row)).ToArray();
        var list = SceneList(stage.Tree);

        list.Selection.Select(indexes[0]);
        list.Selection.Select(indexes[1]);
        Assert.Equal(2, Assert.IsType<MultiSelectionEntity>(stage.Map.SelectedEntity).Items.Count);
        Assert.Equal(indexes, list.Selection.SelectedIndexes.Order());

        stage.Tree.Rebuild();
        Assert.Equal(2, Assert.IsType<MultiSelectionEntity>(stage.Map.SelectedEntity).Items.Count);
        Assert.Equal(indexes, list.Selection.SelectedIndexes.Order());

        list.Selection.Deselect(indexes[1]);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(lights[0].Item, stage.Map.SelectedEntity);
        Assert.Equal([indexes[0]], list.Selection.SelectedIndexes);
        // The only selected row stays selected.
        list.Selection.Deselect(indexes[0]);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(lights[0].Item, stage.Map.SelectedEntity);
        Assert.Equal([indexes[0]], list.Selection.SelectedIndexes);

        // Selecting on the map selects in the list.
        stage.Map.SelectItems([lights[0].Item, lights[1].Item]);
        Assert.Equal(indexes, list.Selection.SelectedIndexes.Order());
        stage.Map.ClearMultiSelection();
        Assert.Empty(list.Selection.SelectedIndexes);
    });

    [Fact]
    public void Lights_selected_together_are_deleted_in_one_step() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        var group = stage.Map.Outline.Single(group => group.Layer == OutlineLayer.Lights);
        LightEntity[] Lights() => group.Children.OfType<LightFileOutline>()
            .SelectMany(file => file.Children.OfType<LightGroupOutline>())
            .SelectMany(lights => lights.Children.OfType<LightEntity>())
            .ToArray();
        var before = Lights().Select(entity => entity.Light).ToArray();

        // Two of one group, so the second one has moved up when its turn comes.
        stage.Map.SelectItems([Lights()[0], Lights()[1]]);
        stage.Map.DeleteSelected();

        Assert.Equal(before[2..], Lights().Select(entity => entity.Light));
        stage.Map.Undo();
        Assert.False(stage.Map.CanUndo);
        Assert.Equal(before, Lights().Select(entity => entity.Light));
        var selected = Assert.IsType<MultiSelectionEntity>(stage.Map.SelectedEntity).Items;
        Assert.Equal(before[..2], selected.Cast<LightEntity>().Select(entity => entity.Light));
    });

    [Fact]
    public void Modes_choose_layers_and_remember_changes_without_moving_the_camera() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        var map = stage.Map;
        var camera = stage.Host.Scene.Camera.Position;
        Assert.False(map.EffectsVisible);
        Assert.Equal(ViewportShading.GameLighting, map.Shading);

        map.Mode = EditorMode.Navigation;
        Assert.True(map.NavigationVisible);
        Assert.False(map.LightsVisible);
        Assert.Equal(camera, stage.Host.Scene.Camera.Position);

        map.Mode = EditorMode.Lighting;
        Assert.True(map.LightsVisible);
        Assert.False(map.NavigationVisible);
        Assert.Equal(ViewportShading.GameLighting, map.Shading);

        map.Mode = EditorMode.Collision;
        Assert.True(map.CollisionVisible);
        Assert.False(map.LightsVisible);
        Assert.Equal(ViewportShading.GameLighting, map.Shading);
        map.LightsVisible = true;
        map.Shading = ViewportShading.Wireframe;

        map.Mode = EditorMode.Scene;
        Assert.False(map.EffectsVisible);
        Assert.False(map.LightsVisible);
        Assert.True(map.GameLightingEnabled);
        Assert.Equal(ViewportShading.GameLighting, map.Shading);
        map.Shading = ViewportShading.Shaded;

        map.Mode = EditorMode.Collision;
        Assert.True(map.LightsVisible);
        Assert.Equal(ViewportShading.Wireframe, map.Shading);
        map.Mode = EditorMode.Scene;
        Assert.Equal(ViewportShading.Shaded, map.Shading);
    });

    [Fact]
    public void Reweighting_a_one_way_link_does_not_add_the_way_back() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        var navigation = stage.Map.NavigationEditor;
        navigation.SelectPrimitive(new NavigationPrimitive(false, 0, 0, 0));
        Assert.Equal([1, 2], navigation.Links.Select(link => link.Slot));

        navigation.SetLinkDistance(1, "12");
        Assert.Equal(12, navigation.Links.Single(link => link.Slot == 1).Distance);
        navigation.SelectSlot(1);
        Assert.Equal(12, navigation.Links.Single(link => link.Slot == 0).Distance);

        // Costs are stored once per pair, so only a link off the shortest path may be one-way.
        navigation.SelectSlot(2);
        navigation.Reciprocal = false;
        navigation.DisconnectFrom(0);
        Assert.DoesNotContain(navigation.Links, link => link.Slot == 0);
        navigation.Reciprocal = true;
        navigation.SelectSlot(0);
        navigation.SetLinkDistance(2, "60");
        Assert.Empty(navigation.Status);
        Assert.Equal(60, navigation.Links.Single(link => link.Slot == 2).Distance);
        Assert.True(navigation.Reciprocal);
        navigation.SelectSlot(2);
        Assert.DoesNotContain(navigation.Links, link => link.Slot == 0);
    });

    [Fact]
    public void Connecting_measures_new_links_and_keeps_existing_ones() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        var navigation = stage.Map.NavigationEditor;
        navigation.SelectPrimitive(new NavigationPrimitive(false, 0, 0, 0));

        navigation.ConnectTo(2);
        Assert.Contains("already linked", navigation.Status);
        Assert.Equal(40, navigation.Links.Single(link => link.Slot == 2).Distance);
        Assert.False(stage.Map.CanUndo);

        navigation.DisconnectFrom(2);
        Assert.DoesNotContain(navigation.Links, link => link.Slot == 2);
        navigation.ConnectTo(2);
        Assert.Empty(navigation.Status);
        // From (0, 0, 0) to (200, 500, 0), rounded down.
        Assert.Equal(538, navigation.Links.Single(link => link.Slot == 2).Distance);
        Assert.Empty(navigation.Distance);
    });

    [Fact]
    public void Route_preview_is_drawn_until_the_selection_changes() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        var navigation = stage.Map.NavigationEditor;
        navigation.SelectPrimitive(new NavigationPrimitive(false, 0, 0, 0));
        navigation.RouteTo(2);
        Assert.True(navigation.HasRoute);
        Assert.Equal(0, navigation.Route[0]);
        Assert.Equal(2, navigation.Route[^1]);
        Assert.Equal(navigation.Route.Count, stage.Map.NavigationRoute.Count);
        Assert.Equal(stage.Map.SelectedNavigationNode, stage.Map.NavigationRoute[0]);

        navigation.SelectSlot(1);
        Assert.False(navigation.HasRoute);
        Assert.Empty(stage.Map.NavigationRoute);
    });

    [Fact]
    public void Zone_highlight_survives_edits_and_navigation_mode_mutes_the_stage() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        var map = stage.Map;
        var wall = new Avalonia3DControl.Core.Models.Model3D();
        stage.Host.ReplaceLayer(SceneLayer.VisualModels, [wall]);
        Assert.Equal(0, wall.Mute);
        map.Mode = EditorMode.Navigation;
        Assert.InRange(wall.Mute, 0.1f, 0.9f);
        map.NavigationVisible = false;
        Assert.Equal(0, wall.Mute);
        map.NavigationVisible = true;

        Assert.Equal("3 nodes, 3 links", map.NavigationCounts);
        var zones = map.NavigationZones;
        map.HighlightedNavigationZone = zones[0];
        map.NavigationEditor.SelectPrimitive(new NavigationPrimitive(false, 0, 1, 0));
        map.NavigationEditor.X = "150";
        map.NavigationEditor.ApplyNodeEdits();
        Assert.Same(zones, map.NavigationZones);
        Assert.Same(zones[0], map.HighlightedNavigationZone);
        Assert.Equal(150, map.NavigationGraph.Nodes[map.SelectedNavigationNode].Position.X);

        map.NavigationShowZon = false;
        Assert.False(map.IsNavigationGraphVisible);
        Assert.Equal(-1, map.SelectedNavigationNode);
        map.Mode = EditorMode.Scene;
        Assert.Equal(0, wall.Mute);
    });

    [Fact]
    public void Search_finds_objects_and_commands() => SingleThreadPump.Run(async () =>
    {
        using var stage = await Stage.OpenAsync();
        SceneTreeMatch? opened = null;
        var ran = false;
        var palette = new CommandPaletteViewModel(stage.Tree, match => opened = match);
        palette.SetCommands([new PaletteEntry("Save map", "Ctrl+S", () => ran = true)]);

        palette.Open();
        Assert.Equal("Save map", Assert.Single(palette.Results).Title);
        palette.RunSelected();
        Assert.True(ran);
        Assert.False(palette.IsOpen);

        palette.Open();
        palette.Query = "node 2";
        Assert.Equal("Node 2", palette.Results[0].Title);
        palette.RunSelected();
        Assert.Equal(OutlineLayer.Navigation, opened?.Layer);
    });

    [Fact]
    public void Attribute_flags_change_one_bit_and_keep_unnamed_bits()
    {
        const ulong unnamed = 1UL << 40;
        var block = new CollisionBlockViewModel(new GeoBlock { Attribute = GeoCollisionAttributes.Floor | unnamed }, 0, [], () => { }, _ => { });
        using var flags = new CollisionAttributeFlags(
            block,
            () => block.Block.Attribute,
            value => block.AttributeText = $"0x{value:X}");
        var water = flags.Flags.Single(flag => flag.Flag == GeoCollisionAttributes.Water);
        var notified = 0;
        water.PropertyChanged += (_, _) => notified++;

        water.IsSet = true;
        Assert.Equal(GeoCollisionAttributes.Floor | GeoCollisionAttributes.Water | unnamed, block.Block.Attribute);
        Assert.Equal(1, notified);

        flags.RawText = "not a number";
        Assert.Equal(GeoCollisionAttributes.Floor | GeoCollisionAttributes.Water | unnamed, block.Block.Attribute);
        flags.RawText = "0x4";
        Assert.False(water.IsSet);
        Assert.Equal("1 of 33", flags.Summary);
    }

    private static IEnumerable<string> Titles(SceneTreeViewModel tree) =>
        tree.Rows.OfType<SceneTreeRow>().Select(row => row.Title);

    private static SceneTreeRow Row(SceneTreeViewModel tree, string title) =>
        tree.Rows.OfType<SceneTreeRow>().First(row => row.Title == title);

    /// <summary>Selects one row, as a plain click in the list does.</summary>
    private static void Click(SceneTreeViewModel tree, string title) =>
        tree.Selection.SelectedIndex = tree.Rows.IndexOf(Row(tree, title));

    /// <summary>A list that is bound the way the scene panel binds it.</summary>
    private static ListBox SceneList(SceneTreeViewModel tree)
    {
        var list = new ListBox { SelectionMode = SelectionMode.Multiple, ItemsSource = tree.Rows };
        list.Bind(ListBox.SelectionProperty, new Binding(nameof(SceneTreeViewModel.Selection)) { Source = tree });
        return list;
    }

    private sealed class Stage : IDisposable
    {
        private readonly TempDirectory _directory = new();
        private readonly GcxEditorViewModel _gcx;

        private Stage()
        {
            Host = new SceneHost();
            _gcx = new GcxEditorViewModel(Host);
            Map = new MapEditorViewModel(Host, new CollisionEditorViewModel(Host), _gcx);
            Tree = new SceneTreeViewModel(Map);
        }

        public SceneHost Host { get; }
        public MapEditorViewModel Map { get; }
        public SceneTreeViewModel Tree { get; }

        public static async Task<Stage> OpenAsync()
        {
            var stage = new Stage();
            var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Lit", "mo_st01_d.lt2");
            await File.WriteAllBytesAsync(stage._directory.GetPath("mo_st01_d.lt2"), await File.ReadAllBytesAsync(fixture));
            await File.WriteAllBytesAsync(stage._directory.GetPath("stage.zon"), NavigationFixtures.Zon());
            var workspace = new WorkspaceCatalog(stage._directory.Path, Endianness.Little);
            await workspace.ScanAsync();
            await stage.Map.DiscoverLightsAsync(workspace, "mo_st01");
            await stage.Map.LoadNavigationFileAsync(
                WorkspacePath.Physical(stage._directory.GetPath("stage.zon")), workspace);
            Dispatcher.UIThread.RunJobs();
            stage.Tree.CollapseAll();
            return stage;
        }

        public void Dispose()
        {
            Tree.Dispose();
            Map.Dispose();
            _gcx.Dispose();
            _directory.Dispose();
        }
    }
}

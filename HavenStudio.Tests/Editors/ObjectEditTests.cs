using Avalonia3DControl;
using Avalonia3DControl.Core.Cameras;
using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;

namespace HavenStudio.Tests.Editors;

/// <summary>Deleting and rotating the objects of a stage, and undoing it.</summary>
public sealed class ObjectEditTests
{
    private const string Loop = "[082bc9] [542b2d] -argc 2 -repeat {0} -data {1} -exec {{\n" +
        "        chara [07a516] [111111] -model $arg1 -eft $arg2\n    }}\n";

    private static readonly uint Crate = GameFixtures.Hash("crate");

    [Theory]
    // In an if, a switch and the command of another object, every size around the object changes, too.
    [InlineData("if ($arg1 == 1) {\n        chara 5\n        #\n    } else {\n        chara 6\n    }\n")]
    [InlineData("switch ($arg1) {\n        case 1 {\n            chara 5\n            #\n        }\n    }\n")]
    [InlineData("chara 5 -exec {\n        chara 6\n        #\n    }\n")]
    [InlineData("chara 5\n    #\n    chara 6\n")]
    public void Deleting_an_object_gives_the_script_without_its_command(string surroundings)
    {
        // Large enough that the sizes need fewer bytes afterwards.
        var command = $"chara [07a516] [222222] -model crate -pos 1 2 3 -name \"{new string('x', 200)}\"";
        var with = Script(surroundings.Replace("#", command));
        var without = Script(surroundings.Replace("#\n", "\n"));
        var site = Assert.Single(FindSites(with), site => site.ModelHash == Crate);

        var result = GcxPlacementWriter.DeletePlacement(with, site).Bytes;

        Assert.Equal(Text(without), Text(result));
        Assert.Empty(FindSites(result));
    }

    [Fact]
    public void Deleting_a_row_leaves_the_loop_and_deleting_the_last_one_removes_it()
    {
        var script = Script("chara 5\n    " + string.Format(Loop, 3, "crate [aaaaaa] crate [bbbbbb] crate [cccccc]"));

        var two = GcxPlacementWriter.DeletePlacement(script, FindSites(script).Single(), 1).Bytes;
        Assert.Equal(Text(Script("chara 5\n    " + string.Format(Loop, 2, "crate [aaaaaa] crate [cccccc]"))), Text(two));
        var one = GcxPlacementWriter.DeletePlacement(two, FindSites(two).Single(), 0).Bytes;
        var none = GcxPlacementWriter.DeletePlacement(one, FindSites(one).Single(), 0).Bytes;
        Assert.Equal(Text(Script("chara 5\n")), Text(none));
    }

    [Fact]
    public void Rows_that_place_nothing_are_not_mixed_up_with_those_of_another_loop()
    {
        var script = Script(
            string.Format(Loop, 2, "crate [aaaaaa] crate [000000]") + "    " +
            string.Format(Loop, 1, "crate [bbbbbb]"));

        var placements = new GcxModelReferenceScanner()
            .Scan(new Gcx { MainScript = new GcxScript(script) }, geometry: null, isMgs3: false).PlacedModels;

        var second = Assert.Single(placements, placement => placement.EffectHash == 0xBBBBBB);
        Assert.Equal(0, second.Binding!.ForeachRowIndex);
        Assert.Single(second.Binding.Site.Foreach!.Rows);
    }

    [Fact]
    public void A_missing_rotation_is_added_and_removing_it_gives_the_old_bytes()
    {
        var script = Script("if ($arg1 == 1) {\n        chara [07a516] [222222] -model crate -pos 1 2 3 -flag 4\n    }\n");

        var turned = GcxPlacementWriter.WriteDirection(script, FindSites(script).Single(), new Vector3(0, MathF.PI / 2, 0)).Bytes;

        Assert.Equal(
            Text(Script("if ($arg1 == 1) {\n        chara [07a516] [222222] -model crate -pos 1 2 3 -dir 0 16384 0 -flag 4\n    }\n")),
            Text(turned));
        Assert.Equal(script, GcxPlacementWriter.WriteDirection(turned, FindSites(turned).Single(), null).Bytes);
    }

    [Fact]
    public void A_deleted_object_comes_back_with_its_earlier_edits() => Run(TwoCrates, NoMarkers(), (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        var (first, second) = (Object(map, 1), Object(map, 4));
        second.PositionX = 5000;
        first.RotationY = 90;
        var edited = gcx.CopyDocument();

        Select(map, first.Placement);
        map.DeleteSelected();
        Assert.False(map.HasNotice, map.Notice);
        Assert.Null(map.SelectedEntity);
        Assert.Equal("Undo delete crate (Ctrl+Z)", map.UndoToolTip);
        Assert.Same(second.Placement, Assert.Single(Objects(map)).Placement);

        // The command of the other object has moved.
        Object(map, 5000).PositionX = 6000;
        var last = gcx.CopyDocument();
        map.Undo();
        map.Undo();
        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal(edited, gcx.CopyDocument());
        Assert.Same(first.Placement, Assert.IsType<PlacementEntity>(map.SelectedEntity).Placement);
        Assert.Equal(90, Assert.IsType<PlacementEntity>(map.SelectedEntity).RotationY);
        Assert.Equal(2, Objects(map).Count);
        map.Undo();
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.CanUndo);

        for (var step = 0; step < 4; step++)
        {
            map.Redo();
        }
        Assert.Equal(last, gcx.CopyDocument());
        Assert.Equal(6000, Assert.Single(Objects(map)).PositionX);
        return Task.CompletedTask;
    });

    [Fact]
    public void Quick_changes_one_after_another_all_show_their_model() => Run(
        "main {\n    chara [07a516] [111111] -model crate -pos 1 0 0\n" +
        "    chara [07a516] [111111] -model crate -pos 2 0 0\n" +
        "    chara [07a516] [111111] -model crate -pos 3 0 0\n}\n", NoMarkers(), async (map, _, _) =>
    {
        foreach (var x in new[] { 1, 2, 3 })
        {
            var crate = Object(map, x);
            crate.SelectedProjectModel = crate.ProjectModels.Single(model => model.Hash == GameFixtures.Hash("barrel"));
        }

        await WaitFor(() => Objects(map).All(entity => IsShown(entity, "barrel")));
        Assert.Equal(3, Objects(map).Count);
    }, ("barrel.mdn", Barrel()));

    /// <summary>Numbers from 63 to 255 have an encoding of their own in scripts.</summary>
    [Theory]
    [InlineData("63 128 255", 64, 200, 254, true)]
    [InlineData("10 200 3", 300, -1, 100, false)]
    public void Every_plain_number_of_a_position_can_be_changed(
        string position, float x, float y, float z, bool keepsLength) =>
        Run($"main {{\n    chara [07a516] [111111] -model crate -pos {position}\n}}\n", NoMarkers(), (map, gcx, _) =>
        {
            var before = gcx.CopyDocument();
            var crate = Assert.Single(Objects(map));

            Assert.True(crate.TryUpdatePosition(new Vector3(x, y, z)), crate.PositionEditMessage);

            Assert.Equal(keepsLength, gcx.CopyDocument().Length == before.Length);
            Assert.Contains($"-pos {x} {y} {z}", Text(crate.Placement.Binding!.Script.Bytes));
            map.Undo();
            Assert.Equal(before, gcx.CopyDocument());
            return Task.CompletedTask;
        });

    [Fact]
    public void A_row_of_a_loop_with_many_rows_can_be_deleted()
    {
        var names = Enumerable.Range(1, 70).Select(index => $"[{index:x6}]").ToArray();
        Run(
            "main {\n    " + string.Format(Loop, names.Length, string.Join(" ", names.Select(name => $"crate {name}"))) + "}\n",
            Markers(names.Select((_, index) => GeomFixtures.Marker((uint)index + 1, 2, new Vector3(index, 0, 0))).ToArray()),
            (map, gcx, _) =>
            {
                var crate = Objects(map).Single(entity => entity.PositionX == 5);
                Assert.True(crate.CanDuplicate);
                map.SelectedOutlineItem = crate;

                map.DeleteSelected();

                Assert.False(map.HasNotice, map.Notice);
                Assert.Equal(69, gcx.Placements.Count);
                Assert.Equal(69, gcx.Placements[0].Binding!.Site.Foreach!.Repeat.Value);
                return Task.CompletedTask;
            });
    }

    [Fact]
    public void Rotation_is_shown_in_degrees_and_turns_the_model() => Run(TwoCrates, NoMarkers(), (map, gcx, _) =>
    {
        var crate = Object(map, 1);
        var before = gcx.CopyDocument();
        Assert.True(crate.CanEditRotation);
        Assert.Equal(0, crate.RotationX);

        // Leaving a field without a change writes its text back.
        crate.RotationX = 0;
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.CanUndo);

        crate.RotationX = 30;
        crate.RotationY = 180;
        Assert.Equal((30, 180, 0), (crate.RotationX, crate.RotationY, crate.RotationZ));
        Assert.All(crate.Models, model => Assert.Equal(MathF.PI / 6, model.Rotation.X, 0.0001f));
        Assert.Contains("-dir 5461 -32768 0", Text(crate.Placement.Binding!.Script.Bytes));

        map.Undo();
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.Null(crate.Placement.Rotation);
        Assert.All(crate.Models, model => Assert.Equal(Vector3.Zero, model.Rotation));
        return Task.CompletedTask;
    });

    [Fact]
    public void Dragging_a_ring_turns_the_object_in_one_step() => Run(TwoCrates, NoMarkers(), (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        var crate = Object(map, 1);
        Select(map, crate.Placement);
        var control = CreateViewport(new Vector3(1, 2, 3));
        var ring = map.GetGizmo(control)!.Rings.Single(ring => ring.Axis == MapDragAxis.TurnY);
        var start = ring.GetAngle(ring.Front[10]);

        Drag(50, isShiftHeld: false);
        Assert.Equal(50, map.TurnedDegrees);
        Assert.All(crate.Models, model => Assert.Equal(50, model.Rotation.Y * 180 / MathF.PI, 0.1f));
        map.CancelManipulation();
        Assert.All(crate.Models, model => Assert.Equal(Vector3.Zero, model.Rotation));
        Assert.Equal(before, gcx.CopyDocument());

        Drag(50, isShiftHeld: true);
        map.PointerReleased(At(50), control, isShiftHeld: true);
        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal((0, 45, 0), (crate.RotationX, crate.RotationY, crate.RotationZ));
        Assert.Equal((1, 2, 3), (crate.PositionX, crate.PositionY, crate.PositionZ));
        Assert.Equal("Undo rotate placement (Ctrl+Z)", map.UndoToolTip);
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.CanUndo);
        return Task.CompletedTask;

        void Drag(double degrees, bool isShiftHeld)
        {
            map.PointerPressed(At(0), control);
            Assert.Equal(MapDragAxis.TurnY, map.ActiveHandle);
            map.PointerMoved(At(degrees / 2), control, isShiftHeld);
            map.PointerMoved(At(degrees), control, isShiftHeld);
        }

        Avalonia.Point At(double degrees) => ring.GetArc(start, degrees * Math.PI / 180)[^1];
    });

    [Fact]
    public void Objects_follow_the_marker_that_they_stand_on() => Run(
        "main {\n    chara [07a516] [111111] -model crate -eft [aaaaaa]\n}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 4098, new Vector3(10, 20, 30))),
        (map, _, collision) =>
        {
            var crate = Assert.Single(Objects(map));
            var marker = Assert.Single(collision.Effects);
            marker.X = 500;
            marker.DegreesY = 90;
            Assert.Equal((500, 90), (crate.PositionX, crate.RotationY));
            Assert.All(crate.Models, model => Assert.Equal(new Vector3(500, 20, 30), model.Position));
            Assert.All(crate.Models, model => Assert.Equal(MathF.PI / 2, model.Rotation.Y, 0.0001f));

            collision.SelectedEffect = marker;
            map.EffectsVisible = true;
            var control = CreateViewport(new Vector3(500, 20, 30));
            var ring = map.GetGizmo(control)!.Rings.Single(ring => ring.Axis == MapDragAxis.TurnY);
            var end = ring.GetArc(ring.GetAngle(ring.Front[10]), -Math.PI / 6)[^1];
            map.PointerPressed(ring.Front[10], control);
            map.PointerReleased(end, control, isShiftHeld: false);
            Assert.Equal((60, 60), (marker.DegreesY, crate.RotationY));
            Assert.Equal("Undo rotate effect (Ctrl+Z)", map.UndoToolTip);
            map.Undo();
            Assert.Equal((90, 90), (marker.DegreesY, crate.RotationY));
            return Task.CompletedTask;
        });

    [Fact]
    public void A_marker_without_a_rotation_gets_one_that_is_saved() => Run(
        "main {\n    chara [07a516] [111111] -model crate -eft [aaaaaa]\n}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 2, new Vector3(10, 20, 30))),
        (map, _, collision) =>
        {
            var crate = Assert.Single(Objects(map));
            var before = collision.GeomFile!.GeomChunk6;
            crate.RotationY = 45;
            Assert.False(map.HasNotice, map.Notice);
            Assert.Equal(45, crate.RotationY);

            var saved = GeomFixtures.Load(
                GeomFixtures.Save(collision.GeomFile, EndianBinaryReader.DefaultEndianness), EndianBinaryReader.DefaultEndianness);
            var marker = Assert.Single(saved.GeoEffects);
            Assert.Equal(4098, marker.Index);
            Assert.Equal(MathF.PI / 4, marker.RotationY, 0.0001f);
            Assert.Equal((10, 20, 30), (marker.X, marker.Y, marker.Z));

            map.Undo();
            Assert.Equal(0, crate.RotationY);
            Assert.Equal(before, collision.GeomFile.GeomChunk6);
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(2, 4098)]
    [InlineData(4194306, 4200450)]
    [InlineData(4098, 4098)]
    [InlineData(0, 0)]
    public void New_rotations_are_where_the_markers_of_the_game_have_them(int index, int expected) =>
        Assert.Equal(expected, GeoEffectLayout.WithRotationSlot(index));

    [Fact]
    public void One_of_several_objects_of_a_command_goes_with_its_marker_and_the_last_with_the_command() => Run(
        "main {\n    chara 5\n    chara [656b68] [111111] -model crate -prop_pos [aaaaaa]\n}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 0, Vector3.Zero,
            GeomFixtures.Marker(0xBBBBB1, 2, new Vector3(1, 0, 0)),
            GeomFixtures.Marker(0xBBBBB2, 2, new Vector3(2, 0, 0)))),
        (map, gcx, collision) =>
        {
            var script = gcx.CopyDocument();
            Assert.Equal(2, Objects(map).Count);

            Select(map, Object(map, 1).Placement);
            map.DeleteSelected();
            Assert.False(map.HasNotice, map.Notice);
            Assert.Equal(script, gcx.CopyDocument());
            Assert.Single(collision.Effects.Single().Children);

            Select(map, Assert.Single(Objects(map)).Placement);
            map.DeleteSelected();
            Assert.Empty(Objects(map));
            Assert.NotEqual(script, gcx.CopyDocument());
            Assert.Single(collision.Effects.Single().Children);

            map.Undo();
            map.Undo();
            Assert.False(map.HasNotice, map.Notice);
            Assert.Equal(script, gcx.CopyDocument());
            Assert.Equal(2, collision.Effects.Single().Children.Count);
            Assert.Equal([1f, 2f], Objects(map).Select(entity => entity.PositionX).Order());
            Assert.Equal(1, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);
            return Task.CompletedTask;
        });

    [Fact]
    public void Deleting_a_marker_warns_about_an_object_that_still_uses_it() => Run(
        "main {\n    chara [07a516] [111111] -model crate -eft [aaaaaa]\n}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 2, Vector3.One)),
        (map, _, collision) =>
        {
            collision.SelectedEffect = collision.Effects.Single();
            Assert.True(map.CanDeleteSelection);
            map.DeleteSelected();
            Assert.Empty(collision.Effects);
            Assert.Contains("1 object in the script still used", map.Notice);
            map.Undo();
            Assert.Single(collision.Effects);
            return Task.CompletedTask;
        });

    [Fact]
    public void Changing_the_collision_mesh_can_be_undone() => Run(TwoCrates, NoMarkers(), (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        var crate = Object(map, 1);
        crate.SelectedGeoReference = crate.GeoReferences.Single(option => option.Hash == 0x111111);
        Object(map, 4).PositionX = 9;
        Assert.Contains("-pos 9 5 6", Text(crate.Placement.Binding!.Script.Bytes));

        map.Undo();
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.Null(crate.Placement.CollisionReferenceHash);
        Assert.Equal(0u, crate.SelectedGeoReference?.Hash);
        return Task.CompletedTask;
    });

    [Fact]
    public void Several_selected_objects_are_deleted_in_one_step_and_come_back_together() => Run(TwoCrates, NoMarkers(), (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        var (first, second) = (Object(map, 1), Object(map, 4));

        map.SelectItems([first, second]);
        Assert.Equal("2 objects", Assert.IsType<MultiSelectionEntity>(map.InspectorItem).Summary);
        Assert.True(map.CanDeleteSelection);
        map.DeleteSelected();

        Assert.False(map.HasNotice, map.Notice);
        Assert.Empty(Objects(map));
        Assert.Null(map.SelectedEntity);
        Assert.Equal("Undo delete 2 items (Ctrl+Z)", map.UndoToolTip);
        var without = gcx.CopyDocument();

        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.CanUndo);
        Assert.Equal(2, Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Count);
        map.Redo();
        Assert.Equal(without, gcx.CopyDocument());
        Assert.Null(map.SelectedEntity);
        Assert.False(map.CanRedo);
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        return Task.CompletedTask;
    });

    [Fact]
    public void Exactly_the_models_of_the_selected_objects_have_an_outline() => Run(TwoCrates, NoMarkers(), (map, _, _) =>
    {
        void AssertOutlined(params int[] indices) => Assert.All(Objects(map), entity =>
        {
            Assert.NotEmpty(entity.Models);
            Assert.All(entity.Models, model => Assert.Equal(indices.Contains((int)entity.PositionX), model.HasOutline));
        });

        AssertOutlined();
        map.SelectItems([Object(map, 1)]);
        AssertOutlined(1);
        map.SelectItems([Object(map, 4)]);
        AssertOutlined(4);
        map.SelectItems([Object(map, 1), Object(map, 4)]);
        AssertOutlined(1, 4);

        var models = Objects(map).SelectMany(entity => entity.Models).ToArray();
        map.DeleteSelected();
        Assert.All(models, model => Assert.False(model.HasOutline));
        map.Undo();
        AssertOutlined(1, 4);

        map.ClearSelection();
        AssertOutlined();
        return Task.CompletedTask;
    });

    [Fact]
    public void Rows_of_one_loop_are_deleted_together() => Run(
        "main {\n    chara 5\n    " + string.Format(Loop, 3, "crate [aaaaaa] crate [bbbbbb] crate [cccccc]") + "}\n",
        Markers(
            GeomFixtures.Marker(0xAAAAAA, 2, new Vector3(1, 0, 0)),
            GeomFixtures.Marker(0xBBBBBB, 2, new Vector3(2, 0, 0)),
            GeomFixtures.Marker(0xCCCCCC, 2, new Vector3(3, 0, 0))),
        (map, gcx, _) =>
        {
            var before = gcx.CopyDocument();

            map.SelectItems([Object(map, 1), Object(map, 3)]);
            map.DeleteSelected();

            Assert.False(map.HasNotice, map.Notice);
            Assert.Equal(
                Text(Script("chara 5\n    " + string.Format(Loop, 1, "crate [bbbbbb]"))),
                Text(Object(map, 2).Placement.Binding!.Script.Bytes));
            Assert.Single(Objects(map));
            map.Undo();
            Assert.Equal(before, gcx.CopyDocument());
            Assert.Equal([1f, 2f, 3f], Objects(map).Select(entity => entity.PositionX).Order());
            Assert.Equal(2, Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Count);
            return Task.CompletedTask;
        });

    [Fact]
    public void Objects_and_their_marker_selected_together_are_all_deleted() => Run(
        "main {\n    chara 5\n    chara [656b68] [111111] -model crate -prop_pos [aaaaaa]\n}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 0, Vector3.Zero,
            GeomFixtures.Marker(0xBBBBB1, 2, new Vector3(1, 0, 0)),
            GeomFixtures.Marker(0xBBBBB2, 2, new Vector3(2, 0, 0)))),
        (map, gcx, collision) =>
        {
            var script = gcx.CopyDocument();

            // The marker goes last and takes what is left of its children with it.
            map.SelectItems([collision.Effects.Single(), Object(map, 1), Object(map, 2)]);
            Assert.Equal("2 objects, 1 effect", Assert.IsType<MultiSelectionEntity>(map.InspectorItem).Summary);
            map.DeleteSelected();

            Assert.False(map.HasNotice, map.Notice);
            Assert.Empty(Objects(map));
            Assert.Empty(collision.Effects);
            map.Undo();
            Assert.False(map.HasNotice, map.Notice);
            Assert.False(map.CanUndo);
            Assert.Equal(script, gcx.CopyDocument());
            Assert.Equal(2, collision.Effects.Single().Children.Count);
            Assert.Equal(3, Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Count);
            return Task.CompletedTask;
        });

    [Fact]
    public void A_box_selects_the_objects_in_it_and_a_click_takes_one_out_again() => Run(
        "main {\n    chara [07a516] [111111] -model crate -pos 0 0 0\n" +
        "    chara [07a516] [111111] -model crate -pos 1000 0 0\n}\n",
        NoMarkers(),
        (map, _, _) =>
        {
            var control = CreateViewport(new Vector3(500, 100, 0));
            var camera = control.Scene.Camera;
            // A viewport that is never drawn keeps a camera that sees next to nothing.
            camera.Mode = ProjectionMode.Perspective;
            camera.AspectRatio = 1.5f;
            camera.NearPlane = 10;
            camera.FarPlane = 100000;

            // A drag with the key that adds draws a box, here around everything.
            map.PointerPressed(new(0, 0), control, isAddHeld: true);
            map.PointerMoved(new(1200, 800), control, isShiftHeld: false);
            Assert.True(map.HasSelectionBox);
            map.PointerReleased(new(1200, 800), control, isShiftHeld: false);
            Assert.False(map.HasSelectionBox);
            Assert.Equal(2, Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Count);
            Assert.Equal(2, map.MultiSelectionPositions.Count);

            Click(1000, isAddHeld: true);
            Assert.Equal(0, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);
            Click(1000, isAddHeld: true);
            Assert.IsType<MultiSelectionEntity>(map.SelectedEntity);
            Click(0, isAddHeld: false);
            Assert.Equal(0, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);
            return Task.CompletedTask;

            void Click(float x, bool isAddHeld)
            {
                var point = ScreenProjection.Project(
                    camera.GetViewMatrix() * camera.GetProjectionMatrix(), control.Bounds.Size,
                    new Vector3(x, 100, 0))!.Value;
                map.PointerPressed(point, control, isAddHeld: isAddHeld);
                map.PointerReleased(point, control, isShiftHeld: false);
            }
        });

    [Fact]
    public void Dragging_an_arrow_moves_all_selected_objects_in_one_step() => Run(TwoCrates, NoMarkers(), (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        var crates = new[] { Object(map, 1), Object(map, 4) };
        map.SelectItems(crates);
        var control = CreateViewport(new Vector3(2.5f, 3.5f, 4.5f));
        var gizmo = map.GetGizmo(control)!;
        Assert.Equal(PointAt(control, new Vector3(2.5f, 3.5f, 4.5f)), gizmo.Center);

        DragArrow(map, control, MapDragAxis.X, release: false);
        var distance = map.DragOffset.X;
        Assert.True(distance > 10);
        Assert.Equal([1 + distance, 4 + distance], crates.Select(crate => crate.Models[0].Position.X));
        Assert.Equal([1 + distance, 4 + distance], map.MultiSelectionPositions.Select(place => place.X));
        Assert.Equal(before, gcx.CopyDocument());
        map.CancelManipulation();
        Assert.Equal([1f, 4f], crates.Select(crate => crate.Models[0].Position.X));

        DragArrow(map, control, MapDragAxis.X);
        Assert.False(map.HasNotice, map.Notice);
        distance = MathF.Round(distance);
        Assert.Equal(
            [new Vector3(1 + distance, 2, 3), new Vector3(4 + distance, 5, 6)],
            Objects(map).Select(crate => crate.Placement.Position!.Value));
        Assert.Equal([1 + distance, 4 + distance], crates.Select(crate => crate.Models[0].Position.X));
        Assert.Contains($"-pos {4 + distance} 5 6", Text(crates[1].Placement.Binding!.Script.Bytes));
        Assert.Equal("Undo move 2 items (Ctrl+Z)", map.UndoToolTip);
        Assert.Equal(2, Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Count);
        var after = gcx.CopyDocument();

        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.CanUndo);
        Assert.Equal([1f, 4f], crates.Select(crate => crate.Models[0].Position.X));
        map.Redo();
        Assert.Equal(after, gcx.CopyDocument());
        Assert.Equal(2, Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public void Dragging_one_of_the_selected_objects_takes_the_others_with_it() => Run(
        "main {\n    chara [07a516] [111111] -model crate -pos 0 0 0\n" +
        "    chara [07a516] [111111] -model crate -pos 1000 0 0\n" +
        "    chara [07a516] [111111] -model crate -pos 2000 0 0\n}\n",
        NoMarkers(),
        (map, _, _) =>
        {
            var control = CreateViewport(new Vector3(1000, 100, 0));
            map.SelectItems([Object(map, 0), Object(map, 1000)]);

            // The gizmo is between them.
            Drag(1000);
            Assert.Equal("Undo move 2 items (Ctrl+Z)", map.UndoToolTip);
            Assert.Equal([500, 1500, 2000], Places());

            // Another object is selected and moved alone.
            Drag(2000);
            Assert.IsType<PlacementEntity>(map.SelectedEntity);
            Assert.Equal([500, 1500, 2500], Places());
            return Task.CompletedTask;

            // The pointer is only exact to a few millimetres.
            int[] Places() => Objects(map).Select(crate => (int)MathF.Round(crate.PositionX / 100) * 100).ToArray();

            void Drag(float x)
            {
                map.PointerPressed(PointAt(control, new Vector3(x, 100, 0)), control);
                Assert.Equal(MapDragAxis.None, map.ActiveHandle);
                map.PointerMoved(PointAt(control, new Vector3(x + 250, 100, 0)), control, isShiftHeld: false);
                map.PointerReleased(PointAt(control, new Vector3(x + 500, 100, 0)), control, isShiftHeld: false);
            }
        });

    [Fact]
    public void A_marker_that_is_selected_with_the_objects_on_it_moves_once() => Run(
        "main {\n    chara [07a516] [111111] -model crate -eft [aaaaaa]\n" +
        "    chara [07a516] [222222] -model crate -eft [aaaaaa]\n" +
        "    chara [07a516] [333333] -model crate -pos 1000 0 0\n}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 2, new Vector3(0.25f, 0, 0))),
        (map, gcx, collision) =>
        {
            var script = gcx.CopyDocument();
            map.EffectsVisible = true;
            var marker = collision.Effects.Single();
            map.SelectItems([marker, .. Objects(map)]);
            var control = CreateViewport(new Vector3(500, 0, 0));

            DragArrow(map, control, MapDragAxis.X);

            Assert.False(map.HasNotice, map.Notice);
            var distance = Object(map, Objects(map).Max(crate => crate.PositionX)).PositionX - 1000;
            Assert.True(distance > 10);
            Assert.Equal(0.25f + distance, marker.X);
            Assert.Equal([0.25f + distance, 0.25f + distance, 1000 + distance], Objects(map).Select(crate => crate.PositionX));
            Assert.All(Objects(map), crate => Assert.Equal(crate.PositionX, crate.Models[0].Position.X));
            map.Undo();
            Assert.Equal(0.25f, marker.X);
            Assert.Equal([0.25f, 0.25f, 1000], Objects(map).Select(crate => crate.PositionX));
            Assert.Equal(script, gcx.CopyDocument());
            Assert.False(map.CanUndo);

            // What is hidden stays, and the map says so.
            map.SelectItems([marker, Object(map, 1000)]);
            map.EffectsVisible = false;
            DragArrow(map, CreateViewport(new Vector3(1000, 0, 0)), MapDragAxis.X);
            Assert.Equal(0.25f, marker.X);
            Assert.True(Objects(map).Max(crate => crate.PositionX) > 1010);
            Assert.StartsWith("1 item stayed", map.Notice);
            return Task.CompletedTask;
        });

    [Fact]
    public void Lights_move_together_with_objects() => Run(TwoCrates, NoMarkers(), async (map, gcx, _) =>
    {
        using var temp = new TempDirectory();
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Lit", "mo_st01_d.lt2"), temp.GetPath("mo_st01_d.lt2"));
        var workspace = new WorkspaceCatalog(temp.Path, Endianness.Little);
        await workspace.ScanAsync();
        await Pump(map.DiscoverLightsAsync(workspace, "mo_st01"));
        map.LightsVisible = true;
        var script = gcx.CopyDocument();
        var lights = map.Outline.Single(group => group.Layer == OutlineLayer.Lights).Children
            .OfType<LightFileOutline>().Single().Children
            .OfType<LightGroupOutline>().SelectMany(group => group.Children)
            .Cast<LightEntity>().Where(light => light.CanEditPosition).Take(2).ToArray();
        var before = lights.Select(light => light.GetPosition()!.Value).ToArray();
        map.SelectItems([.. lights, Object(map, 1)]);
        Vector3[] places = [.. before, new Vector3(1, 2, 3)];
        var middle = (places.Aggregate(Vector3.ComponentMin) + places.Aggregate(Vector3.ComponentMax)) / 2;

        DragArrow(map, CreateViewport(middle), MapDragAxis.Y);

        Assert.False(map.HasNotice, map.Notice);
        var height = Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.OfType<PlacementEntity>().Single().PositionY - 2;
        Assert.True(MathF.Abs(height) > 10);
        Assert.Equal(before.Select(place => place + new Vector3(0, height, 0)), lights.Select(light => light.GetPosition()!.Value));
        Assert.Equal("Undo move 3 items (Ctrl+Z)", map.UndoToolTip);
        map.Undo();
        Assert.Equal(before, lights.Select(light => light.GetPosition()!.Value));
        Assert.Equal(script, gcx.CopyDocument());
        Assert.False(map.CanUndo);
    });

    private static void DragArrow(MapEditorViewModel map, OpenGL3DControl control, MapDragAxis axis, bool release = true)
    {
        var arrow = map.GetGizmo(control)!.Arrows.Single(arrow => arrow.Axis == axis);
        var grab = arrow.Start + (arrow.Tip - arrow.Start) * 0.9;
        map.PointerPressed(grab, control);
        Assert.Equal(axis, map.ActiveHandle);
        var end = grab + (arrow.Tip - arrow.Start) * 0.7;
        map.PointerMoved(end, control, isShiftHeld: false);
        if (release)
        {
            map.PointerReleased(end, control, isShiftHeld: false);
        }
    }

    private static Avalonia.Point PointAt(OpenGL3DControl control, Vector3 place) => ScreenProjection.Project(
        control.Scene.Camera.GetViewMatrix() * control.Scene.Camera.GetProjectionMatrix(), control.Bounds.Size, place)!.Value;

    private const string TwoCrates =
        "main {\n    chara [07a516] [111111] -model crate -pos 1 2 3\n" +
        "    chara [07a516] [111111] -model crate -pos 4 5 6\n}\n";

    private static byte[] NoMarkers() => GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x111111);

    private static byte[] Markers(params GeoEffect[] markers) =>
        GeomFixtures.BuildWithMarkers(EndianBinaryReader.DefaultEndianness, markers);

    private static IReadOnlyList<PlacementEntity> Objects(MapEditorViewModel map) =>
        map.Outline.Single(group => group.Layer == OutlineLayer.Placements).Children.Cast<PlacementEntity>().ToArray();

    private static PlacementEntity Object(MapEditorViewModel map, float x) =>
        Objects(map).Single(entity => entity.PositionX == x);

    private static void Select(MapEditorViewModel map, PlacedModelReference placement)
    {
        map.SelectedOutlineItem = Objects(map).Single(entity => ReferenceEquals(entity.Placement, placement));
        Assert.True(map.CanDeleteSelection);
    }

    /// <summary>A viewport that looks at a point from above.</summary>
    private static OpenGL3DControl CreateViewport(Vector3 target)
    {
        var control = new OpenGL3DControl();
        control.Measure(new Avalonia.Size(1200, 800));
        control.Arrange(new Avalonia.Rect(0, 0, 1200, 800));
        control.Scene.Camera.Position = target + new Vector3(3000, 4000, 6000);
        control.Scene.Camera.Target = target;
        return control;
    }

    private static byte[] Script(string statements) => GcxFile
        .Read(new MemoryStream(Compile($"main {{\n    {statements}}}\n"))).MainScript!.Bytes;

    private static string Text(byte[] script) => GcxDecompiler.Decompile(script, "main");

    private static List<GcxPlacementSite> FindSites(byte[] script)
    {
        var sites = new List<GcxPlacementSite>();
        GcxDecompiler.Decompile(script, "main", isMgs3: false, sites);
        return sites.Where(site => site.IsModelPlacement).ToList();
    }
}

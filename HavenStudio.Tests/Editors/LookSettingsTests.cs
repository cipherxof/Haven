using Avalonia.Media;
using HavenStudio.Editors;
using HavenStudio.Editors.Lighting;
using HavenStudio.Extensions;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using HavenStudio.Views;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;

namespace HavenStudio.Tests.Editors;

/// <summary>Editing the sun, sky and fog of a stage, and undoing it.</summary>
public sealed class LookSettingsTests
{
    private static readonly byte[] Geometry = GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x10);

    [Fact]
    public void An_edit_changes_only_its_numbers_in_every_equal_command_of_the_look() => Run(
        Stage(day: "1209 995 705", night: "107 120 84"), Geometry, (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();

        Sun(map, "Color").Green = 800;

        Assert.Equal(Compile(Stage(day: "1209 800 705", night: "107 120 84")), gcx.CopyDocument());
        Assert.True(gcx.IsDirty);
        Assert.Equal(0.8f, StageLookParser.Parse(map.SelectedLook!.Commands, null).Sun.Color.Y);
        Assert.Equal("change sun color", map.UndoDescription);

        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.Equal(995, Sun(map, "Color").Green);
        Assert.False(map.CanUndo);
        map.Redo();
        Assert.Equal(800, Sun(map, "Color").Green);
        return Task.CompletedTask;
    });

    [Fact]
    public void The_selected_look_is_the_one_that_changes() => Run(
        Stage(day: "1209 995 705", night: "107 120 84"), Geometry, (map, gcx, _) =>
    {
        map.SelectedLook = map.Looks[1];
        Assert.Equal(107, Sun(map, "Color").Red);

        Sun(map, "Color").Red = 300;

        Assert.Equal(Compile(Stage(day: "1209 995 705", night: "300 120 84")), gcx.CopyDocument());
        Assert.Equal(map.Looks[1], map.SelectedLook);
        return Task.CompletedTask;
    });

    [Fact]
    public void A_look_that_is_never_used_does_not_change_the_one_that_is()
    {
        const string script = """
            proc 1 {
                command [71e7d6] \
                    -color 100 200 {0}
            }

            main {
                command [71e7d6] \
                    -color 100 200 {1}
            }
            """;
        Run(Fill("300", "300"), Geometry, (map, gcx, _) =>
        {
            Sun(map, "Color").Blue = 400;
            Assert.Equal(Compile(Fill("300", "400")), gcx.CopyDocument());
            map.Undo();

            map.SelectedLook = map.Looks[1];
            Sun(map, "Color").Blue = 500;
            Assert.Equal(Compile(Fill("500", "300")), gcx.CopyDocument());
            return Task.CompletedTask;
        });

        string Fill(string unused, string used) => script.Replace("{0}", unused).Replace("{1}", used);
    }

    [Fact]
    public void Dragging_changes_the_script_once_when_it_ends() => Run(
        Stage(day: "500 250 100", night: "0 0 0"), Geometry, (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        var color = Sun(map, "Color");

        color.PreviewPicked(Color.FromRgb(255, 0, 0));
        color.PreviewPicked(Color.FromRgb(0, 255, 51));
        color.Strength.Preview(200);
        Assert.Equal((0, 2000, 400), (color.Red, color.Green, color.Blue));
        Assert.Equal(before, gcx.CopyDocument());
        color.Commit();

        Assert.Equal(Compile(Stage(day: "0 2000 400", night: "0 0 0")), gcx.CopyDocument());
        // The picker does not jump to another color with the same numbers.
        Assert.Equal((Color.FromRgb(0, 255, 51), 200), (color.Picked, color.Strength.Value));
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.CanUndo);
        return Task.CompletedTask;
    });

    [Fact]
    public void Closing_the_picker_keeps_the_picked_color() => Run(
        Stage(day: "500 250 100", night: "0 0 0"), Geometry, (map, gcx, _) =>
    {
        var picker = new LookColorPicker { DataContext = Sun(map, "Color") };
        Assert.Equal(Color.FromRgb(128, 64, 26), picker.Picker.Color);

        picker.Picker.Color = Color.FromRgb(0, 255, 51);
        // A flyout takes the setting away from its content before it closes.
        picker.DataContext = null;
        Sun(map, "Color").Commit();

        Assert.Equal(Compile(Stage(day: "0 1000 200", night: "0 0 0")), gcx.CopyDocument());
        return Task.CompletedTask;
    });

    [Fact]
    public void Directions_are_angles_that_mean_the_same_for_both_lights() => Run("""
        main {
            command [71e7d6] \
                -dir 241 -939 -241 \
                -hemispherelight_rot 70 135
        }
        """, Geometry, (map, gcx, _) =>
    {
        // n005a. The light from all around has the direction of the sun there.
        var sun = Setting<LookDirection>(map, "Sun", "Direction");
        var around = Setting<LookDirection>(map, "Light around objects", "Direction");
        Assert.Equal((70, 135), (around.Height.Value, around.Around.Value));
        Assert.Equal(around.Height.Value, sun.Height.Value, 0.5);
        Assert.Equal(around.Around.Value, sun.Around.Value, 0.5);

        sun.Around.Value = 90;
        sun.Height.Value = 90;
        sun.Height.Value = 30;
        around.Height.Value = 45;

        Assert.Equal(
            Compile("""
                main {
                    command [71e7d6] \
                        -dir 866 -500 0 \
                        -hemispherelight_rot 45 135
                }
                """),
            gcx.CopyDocument());
        return Task.CompletedTask;
    });

    [Fact]
    public void A_missing_value_is_what_the_game_uses_and_an_edit_adds_it() => Run("""
        main {
            command [71e7d6] \
                -color 400 381 327
            command [dde914] \
                -near 0
        }
        """, Geometry, (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        Assert.Equal((400, 381, 327), (Sun(map, "On objects").Red, Sun(map, "On objects").Green, Sun(map, "On objects").Blue));
        var most = Setting<LookNumber>(map, "Fog", "Most");
        Assert.Equal(1000, most.Value);

        Sun(map, "On objects").Red = 500;
        most.Value = 700;

        Assert.Equal(
            Compile("""
                main {
                    command [71e7d6] \
                        -color 400 381 327 \
                        -chara_color 500 381 327
                    command [dde914] \
                        -near 0 \
                        -limit 0 700
                }
                """),
            gcx.CopyDocument());
        map.Undo();
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        return Task.CompletedTask;
    });

    [Fact]
    public void A_missing_direction_can_be_added_too() => Run("""
        main {
            command [71e7d6] \
                -color 400 381 327
        }
        """, Geometry, (map, gcx, _) =>
    {
        Setting<LookDirection>(map, "Sun", "Direction").Height.Value = 0;

        Assert.Empty(map.ManipulationStatus);
        Assert.Equal(
            Compile("""
                main {
                    command [71e7d6] \
                        -color 400 381 327 \
                        -dir 0 0 1000
                }
                """),
            gcx.CopyDocument());
        return Task.CompletedTask;
    });

    [Fact]
    public void Objects_of_the_same_script_can_still_be_moved_and_everything_undone() => Run("""
        main {
            command [71e7d6] \
                -color 10 20 30
            chara [07a516] [222222] \
                -model crate \
                -pos 1 2 3
        }
        """, Geometry, (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        var crate = Assert.Single(map.Outline.Single(group => group.Layer == OutlineLayer.Placements).Children.OfType<PlacementEntity>());

        Assert.True(crate.TryUpdatePosition(new Vector3(1000, 2, 3)));
        // Longer numbers, so that the object behind them moves in the script.
        Sun(map, "Color").Red = 100000;
        Assert.True(crate.TryUpdatePosition(new Vector3(5, 6, 7)));

        Assert.Equal(new Vector3(5, 6, 7), Assert.Single(gcx.Placements).Position);
        Assert.Equal(100000, Sun(map, "Color").Red);
        map.Undo();
        map.Undo();
        map.Undo();
        Assert.Empty(map.ManipulationStatus);
        Assert.Equal(before, gcx.CopyDocument());
        return Task.CompletedTask;
    });

    [Fact]
    public void Only_what_the_script_sets_is_listed_and_only_plain_numbers_can_change() => Run("""
        proc 1 {
            command [dde914] \
                -near $arg1 \
                -far 5000
        }

        main {
            @proc1 100
        }
        """, Geometry, (map, gcx, _) =>
    {
        var lights = map.Outline.Single(group => group.Layer == OutlineLayer.Lights);
        Assert.Same(map.LookSettings, Assert.Single(lights.Children));
        Assert.Equal(["Fog"], map.LookSettings.Sections.Where(section => section.IsAvailable).Select(section => section.Title));

        var near = Setting<LookNumber>(map, "Fog", "Starts at");
        Assert.Equal((100, false), (near.Value, near.CanEdit));
        near.Value = 200;
        Assert.False(gcx.IsDirty);
        Assert.True(Setting<LookNumber>(map, "Fog", "Full at").CanEdit);
        return Task.CompletedTask;
    });

    [Fact]
    public void A_stage_without_a_look_has_no_settings() => Run("main {\n    chara 5\n}\n", Geometry, (map, _, _) =>
    {
        Assert.False(map.LookSettings.IsAvailable);
        Assert.Empty(map.Outline.Single(group => group.Layer == OutlineLayer.Lights).Children);
        map.SelectLookSettings();
        Assert.False(map.HasSelection);
        return Task.CompletedTask;
    });

    [Fact]
    public void Settings_stay_selected_while_they_change() => Run(
        Stage(day: "1 2 3", night: "4 5 6"), Geometry, (map, _, _) =>
    {
        map.SelectLookSettings();

        Sun(map, "Color").Red = 9;

        Assert.Same(map.LookSettings, map.SelectedEntity);
        Assert.Same(map.LookSettings, map.InspectorItem);
        Assert.False(map.CanDeleteSelection);
        return Task.CompletedTask;
    });

    /// <summary>Like n001a, whose look for the day is set up by two procs, and has an event with another fog.</summary>
    private static string Stage(string day, string night) => $$"""
        proc 1 {
            command [71e7d6] \
                -dir -211 -865 453 \
                -color {{day}} \
                -hemispherelight_frontcolor 374 400 300 600
        }

        proc 2 {
            command [71e7d6] \
                -dir -211 -865 453 \
                -color {{day}} \
                -hemispherelight_frontcolor 374 400 300 600
            command [71e7d6] \
                -dir -211 -865 453 \
                -color 1 1 1
        }

        proc 3 {
            command [71e7d6] \
                -dir -298 -906 -298 \
                -color {{night}}
        }

        main {
            if ({
                command [5e8ea5]
            } & 32) {
                @proc3
            } else {
                @proc1
                @proc2
            }
        }
        """;

    private static LookColor Sun(MapEditorViewModel map, string label) => Setting<LookColor>(map, "Sun", label);

    private static T Setting<T>(MapEditorViewModel map, string section, string label) where T : LookSetting =>
        map.LookSettings.Sections.Single(item => item.Title == section).Settings.OfType<T>().Single(item => item.Label == label);
}

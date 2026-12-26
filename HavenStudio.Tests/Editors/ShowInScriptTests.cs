using HavenStudio.Editors;
using HavenStudio.Formats.Geo;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;

namespace HavenStudio.Tests.Editors;

/// <summary>Finding what is selected on the map in the text of the script.</summary>
public sealed class ShowInScriptTests
{
    private const string Script = """
        proc 1 {
            if ($arg1 == 1) {
                chara [07a516] [222222] -model crate -pos 2 0 0
            }
            chara [07a516] [111111] -model crate -pos 1 0 0
            [082bc9] [542b2d] -argc 1 -repeat 2 -data 3 4 -exec {
                chara [07a516] [333333] -model crate -pos $arg1 0 0
            }
            chara [07a516] [444444] -model crate -pos 5 0 0
        }
        proc 2 {
            chara [07a516] [555555] -model crate -pos 1 0 0
            chara [07a516] [666666] -model crate -prop_pos [aaaaaa]
        }
        main {
            @proc1 1
            @proc2
        }

        """;

    [Fact]
    public void Every_object_is_found_at_its_own_command() => MapFixture.Run(Script, OneGroup(), async (map, gcx, _) =>
    {
        var found = new List<string>();
        foreach (var placement in gcx.Placements)
        {
            map.SelectedOutlineItem = Objects(map).Single(entity => entity.Placement == placement);
            Assert.True(map.CanShowInScript);
            var place = Assert.NotNull(await Pump(map.FindSelectedInScriptAsync()));
            found.Add(NameAt(gcx, place.Offset));
        }
        Assert.Equal(["111111", "222222", "333333", "444444", "555555", "666666"], found.Distinct().Order());
    });

    [Fact]
    public void An_object_is_still_found_after_commands_before_it_have_changed() => MapFixture.Run(
        Script, OneGroup(), async (map, gcx, _) =>
    {
        var last = Objects(map).Single(entity => entity.Placement.Binding!.ScriptName == "proc1" && entity.PositionX == 5);
        map.SelectedOutlineItem = Objects(map).First(entity => entity.PositionX == 1);
        await Pump(map.DuplicateSelectedAsync());
        map.SelectedOutlineItem = last;

        var place = Assert.NotNull(await Pump(map.FindSelectedInScriptAsync()));

        Assert.Equal("444444", NameAt(gcx, place.Offset));
    });

    [Fact]
    public void While_the_text_has_edits_the_proc_of_the_object_is_shown() => MapFixture.Run(
        Script, OneGroup(), async (map, gcx, _) =>
    {
        await Pump(gcx.Text.RefreshAsync());
        gcx.Text.Script.Insert(gcx.Text.Script.Text.IndexOf("chara", StringComparison.Ordinal), "chara 1\n");
        map.SelectedOutlineItem = Objects(map).Single(entity => entity.PositionX == 5);

        var place = Assert.NotNull(await Pump(map.FindSelectedInScriptAsync()));

        Assert.StartsWith("proc 1", gcx.Text.Script.Text[place.Offset..]);
    });

    [Fact]
    public void A_marker_is_found_where_the_script_uses_its_group() => MapFixture.Run(
        Script, OneGroup(GeomFixtures.Marker(0xCCCCCC, 2, Vector3.Zero)), async (map, gcx, collision) =>
    {
        collision.SelectedEffect = collision.Effects[0].Children[0];
        var place = Assert.NotNull(await Pump(map.FindSelectedInScriptAsync()));
        Assert.StartsWith("[aaaaaa]", gcx.Text.Script.Text[place.Offset..]);
        Assert.Single(gcx.Text.Results);
        Assert.False(map.HasNotice, map.Notice);

        collision.SelectedEffect = collision.Effects[1];
        Assert.Null(await Pump(map.FindSelectedInScriptAsync()));
        Assert.Contains("does not use this marker", map.Notice);
    });

    [Fact]
    public void A_camera_is_found_at_the_list_of_cameras() => MapFixture.Run(
        "main {\n    chara [07a516] [111111] -model crate -pos 1 2 3\n" +
        "    chara [c2c7a0] [777777] -points -37687 3334 -2922 -30241 1530 -5226 160\n}\n",
        NoMarkers(), async (map, gcx, _) =>
    {
        map.SelectedOutlineItem = Objects(map).Single();
        await Pump(map.DuplicateSelectedAsync());
        map.SelectedOutlineItem = map.Outline.Single(group => group.Layer == OutlineLayer.Cameras).Children[0];

        var place = Assert.NotNull(await Pump(map.FindSelectedInScriptAsync()));

        Assert.Equal("777777", NameAt(gcx, place.Offset));
    });

    /// <summary>The second value of the command that starts here.</summary>
    private static string NameAt(GcxEditorViewModel gcx, int offset)
    {
        var text = gcx.Text.Script.Text[offset..];
        Assert.StartsWith("chara ", text);
        return text.Split(' ')[2].Trim('[', ']');
    }

    private static byte[] OneGroup(params GeoEffect[] others) => Markers(
        [GeomFixtures.Marker(0xAAAAAA, 0, Vector3.Zero, GeomFixtures.Marker(0xBBBBB1, 2, Vector3.Zero)), .. others]);

    private static IEnumerable<PlacementEntity> Objects(MapEditorViewModel map) =>
        map.Outline.Single(group => group.Layer == OutlineLayer.Placements).Children.Cast<PlacementEntity>();
}

using System.Text.RegularExpressions;
using HavenStudio.Editors;
using HavenStudio.Editors.MapChanges;
using HavenStudio.Editors.Navigation;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Lit;
using HavenStudio.Formats.Mdn;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.Mcp;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Editors;

public sealed class MapChangesTests
{
    private const string Cameras = "command [c2c7a0] -points 0 0 0 0 0 8000 200 5000 0 0 5000 0 8000 200";

    static MapChangesTests() => SettingsStore.Current.IsTemporary = true;

    [Fact]
    public void Things_that_kept_their_order_are_the_same_ones()
    {
        // One between two that did not change can only be the one that was there.
        Assert.Equal(["a@5>a@900"], Match("a@1 a@5 a@9", "a@1 a@900 a@9"));
        Assert.Equal(["a@5>-"], Match("a@1 a@5 a@9", "a@1 a@9"));
        Assert.Equal(["->a@5"], Match("a@1 a@9", "a@1 a@5 a@9"));
        // Two that changed next to each other are clear as long as each is nearest to its own place.
        Assert.Equal(["a@100>a@120", "a@500>a@510"], Match("a@1 a@100 a@500", "a@1 a@120 a@510"));
        // Names never change.
        Assert.Equal(["a@1>-", "->b@1"], Match("a@1", "b@1"));
    }

    [Fact]
    public void Things_that_cannot_be_told_apart_are_deleted_and_added()
    {
        // The first may have gone to 510, or was deleted while another one was added.
        Assert.Equal(["a@100>-", "a@500>-", "->a@510", "->a@120"], Match("a@100 a@500", "a@510 a@120"));
        Assert.Equal(["a@100>-", "a@500>-", "->a@490"], Match("a@100 a@500", "a@490"));
    }

    [Fact]
    public void Objects_are_compared_with_edits_that_are_not_saved() => Open(
        $$"""
        main {
            chara [07a516] [222221] -model crate -pos 0 0 0
            chara [07a516] [222222] -model crate -pos 1000 0 0
            chara [07a516] [222223] -model crate -pos 2000 0 0
            chara [07a516] [222224] -model crate -pos 3000 0 0 -dir 0 16384 0
            chara [07a516] [222225] -model barrel -pos 4000 0 0
            chara [07a516] [222226] -model crate -pos 5000 0 0
            {{Cameras}}
        }
        """,
        async (tools, changes, _) =>
        {
            Assert.Empty(await Compare(changes));
            Assert.Equal("Nothing is different in n001a.", changes.Summary);
            Assert.StartsWith("Compared with the files from before", changes.Source);

            await tools.Objects.EditObject(Find(tools, 1000), position: [1000, 0, 2500]);
            await tools.Objects.EditObject(Find(tools, 3000), rotation: [0, 45, 0]);
            await tools.Objects.EditObject(Find(tools, 4000), model: "crate");
            await tools.Objects.DeleteObject(Find(tools, 5000));
            await tools.Objects.PlaceObject("crate", [9000, 0, 0]);
            string[] expected =
            [
                "Object Added: crate was added",
                "Object Moved: crate was moved by 2.5 m (take back)",
                "Object Turned: crate was turned (take back)",
                "Object Changed: crate was given this model instead of barrel (take back)",
                "Object Deleted: crate was deleted"
            ];
            Assert.Equal(expected, await Compare(changes));
            Assert.Equal("5 changes in n001a.", changes.Summary);

            // Saving changes nothing in the list, because the originals are kept.
            await tools.Stage.SaveStage();
            Assert.Equal(expected, await Compare(changes));

            var map = tools.Session.Stage.Map;
            changes.Show(Entry(changes, ChangeKind.Moved));
            Assert.Equal(new Vector3(1000, 0, 2500), Assert.IsType<PlacementEntity>(map.SelectedOutlineItem).Placement.Position);
            Assert.False(changes.HasMessage);
            changes.Show(Entry(changes, ChangeKind.Deleted));
            Assert.Null(map.SelectedOutlineItem);
            Assert.Contains("where it was", changes.Message);
        },
        files: [("barrel.mdn", Barrel())]);

    [Fact]
    public void An_object_that_is_taken_back_leaves_the_script_as_it_was() => Open(
        """
        main {
            chara [07a516] [222221] -model crate -pos 0 0 0
            chara [07a516] [222222] -model crate -pos 1000 0 0
            chara [07a516] [222223] -model barrel -pos 2000 0 0
        }
        """,
        async (tools, changes, _) =>
        {
            var editors = tools.Session.Stage.Editors;
            var original = editors.GcxEditor.CopyDocument();
            await tools.Objects.EditObject(Find(tools, 1000), position: [1234567, -5, 9], rotation: [0, 45, 0], collision: "0x111111");
            await tools.Objects.EditObject(Find(tools, 2000), model: "crate");
            await tools.Stage.SaveStage();
            Assert.False(editors.GcxEditor.IsDirty);

            Assert.Equal(
                [
                    "Object Moved: crate was moved by 1233.57 m, turned and given a collision mesh (take back)",
                    "Object Changed: crate was given this model instead of barrel (take back)"
                ],
                await Compare(changes));
            var edited = editors.GcxEditor.CopyDocument();
            changes.TakeBack(Entry(changes, ChangeKind.Moved));
            Assert.Contains("is what it was before", changes.Message);
            Assert.Single(changes.Changes);
            Assert.True(editors.GcxEditor.IsDirty);
            changes.TakeBack(Entry(changes, ChangeKind.Changed));
            Assert.Empty(changes.Rows);
            Assert.Equal(original, editors.GcxEditor.CopyDocument());

            // Each of them is one step.
            editors.MapEditor.Undo();
            editors.MapEditor.Undo();
            Assert.Equal(edited, editors.GcxEditor.CopyDocument());

            await Compare(changes);
            var moved = Entry(changes, ChangeKind.Moved);
            await tools.Objects.EditObject(Find(tools, 1234567), position: [7, 7, 7]);
            changes.TakeBack(moved);
            Assert.Contains("changed again since the list", changes.Message);
            Assert.Contains(moved, changes.Changes);
            Assert.Equal([7, 7, 7], tools.Objects.ListObjects().Objects[1].Position!);
        },
        files: [("barrel.mdn", Barrel())]);

    [Fact]
    public void Other_parts_of_the_script_are_only_named() => Open(
        $$"""
        proc 1 {
            chara [07a516] [222224] -model crate -pos 7000 0 0
        }

        proc 2 {
            if ($arg1 == 1) {
                chara [07a516] [222225] -model crate -pos 8000 0 0
            }
        }

        proc 3 {
            command foreach \
                -argc 2 \
                -repeat 2 \
                -data [000011] crate [000012] crate \
                -exec {
                    chara [07a516] $arg1 -model $arg2 -pos 100 200 300
                }
        }

        proc 4 {
            command [123456] 1
        }

        main {
            {{Cameras}}
            @proc1
        }
        """,
        async (tools, changes, _) =>
        {
            Assert.Empty(await Compare(changes));
            await tools.Objects.EditObject(Find(tools, 7000), position: [700000, 0, 0]);
            // Its number needs more bytes, so the block around it gets longer.
            await tools.Objects.EditObject(Find(tools, 8000), position: [800000, 0, 0]);
            string[] moved =
            [
                "Object Moved: crate was moved by 693 m (take back)",
                "Object Moved: crate was moved by 792 m (take back)"
            ];
            Assert.Equal(moved, await Compare(changes));

            await tools.Script.EditScript("[123456] 1", "[123456] 2");
            string[] edited = [.. moved, "Script Changed: proc4 was changed"];
            Assert.Equal(edited, await Compare(changes));

            // All procedures behind a new one have another number, but their objects are the same.
            var text = (await tools.Script.ReadScript(1, 100)).Text;
            var procedures = text[text.IndexOf("proc 1", StringComparison.Ordinal)..];
            await tools.Script.EditScript(procedures, "proc 1 {\n    command [777777] 1\n}\n\n" +
                Regex.Replace(procedures, @"proc ?(\d)", match => match.Value[..^1] + (int.Parse(match.Groups[1].Value) + 1)));
            string[] renumbered =
                [.. moved, "Script Added: proc1 was added", "Script Changed: main was changed", "Script Changed: proc5 was changed"];
            Assert.Equal(renumbered, await Compare(changes));
        });

    [Fact]
    public void Objects_of_a_loop_and_cameras_are_a_part_of_their_script() => Open(
        $$"""
        proc 1 {
            command foreach \
                -argc 2 \
                -repeat 3 \
                -data [000011] spot_a [000012] spot_b [000013] spot_c \
                -exec {
                    chara [07a516] $arg1 -model crate -prop_pos $arg2
                }
        }

        main {
            {{Cameras}}
            @proc1
        }
        """,
        async (tools, changes, _) =>
        {
            var map = tools.Session.Stage.Map;
            Assert.Equal(3, tools.Objects.ListObjects().Total);
            await tools.Objects.DeleteObject(tools.Objects.ListObjects().Objects[1].Id);
            Assert.Equal(
                [
                    "Object Deleted: crate was deleted",
                    "Script Changed: proc1 was changed. That includes changes from the list above."
                ],
                await Compare(changes));
            changes.Show(Entry(changes, ChangeKind.Deleted));
            Assert.Contains("where it was", changes.Message);
            await tools.Stage.Undo();

            var script = tools.Session.Stage.Script;
            var original = script.CopyDocument();
            var camera = Assert.IsType<CameraEntity>(
                map.Outline.Single(group => group.Layer == OutlineLayer.Cameras).Children[1]);
            camera.PositionY = 1500;
            camera.TargetY = 100;
            Assert.Equal(["Camera Moved: Camera 2 was moved by 1.5 m and turned (take back)"], await Compare(changes));
            map.ClearSelection();
            changes.Show(changes.Changes[0]);
            Assert.Same(camera, map.SelectedOutlineItem);
            changes.TakeBack(changes.Changes[0]);
            Assert.Equal(original, script.CopyDocument());
        },
        GeomFixtures.BuildWithMarkers(
            Endianness.Big,
            GeomFixtures.Marker(GameFixtures.Hash("spot_a"), 2, new Vector3(1000, 0, 0)),
            GeomFixtures.Marker(GameFixtures.Hash("spot_b"), 2, new Vector3(2000, 0, 0)),
            GeomFixtures.Marker(GameFixtures.Hash("spot_c"), 2, new Vector3(3000, 0, 0))));

    [Fact]
    public void Markers_are_compared_and_taken_back() => Open(
    """
    main {
        chara [656b68] [777777] -model crate -prop_pos [222222]
        chara [656b68] [888888] -model crate -prop_pos [333333]
    }
    """,
    async (tools, changes, _) =>
    {
        var editors = tools.Session.Stage.Editors;
        var original = editors.CollisionEditor.CopyDocument();
        int[] ids = tools.Markers.ListMarkers().Markers.Select(marker => marker.Id).ToArray();
        await tools.Markers.EditMarker(ids[1], [1000, 500, 0], [0, 90, 0]);
        await tools.Markers.EditMarker(ids[2], rotation: [0, 45, 0]);
        await tools.Markers.DeleteMarker(ids[3]);
        await tools.Markers.AddMarker("0x444444", [9000, 0, 0]);
        Assert.Equal(
            [
                "Effect Added: 0x444444 was added",
                "Effect Moved: 0x111111 was moved by 0.5 m and turned (take back)",
                "Effect Turned: crate on 0x222222 was turned (take back)",
                "Effect Deleted: crate on 0x333333 was deleted"
            ],
            await Compare(changes));

        await tools.Stage.Undo(2);
        await Compare(changes);
        changes.Show(Entry(changes, ChangeKind.Moved));
        Assert.Equal(500, Assert.IsType<CollisionEffectViewModel>(editors.MapEditor.SelectedOutlineItem).Effect.Y);
        Assert.StartsWith("2 changes in", changes.Summary);
        changes.TakeBack(Entry(changes, ChangeKind.Turned));
        Assert.StartsWith("1 change in", changes.Summary);
        // The marker had no room for a rotation, so it loses that again.
        changes.TakeBack(Entry(changes, ChangeKind.Moved));
        Assert.Equal(original, editors.CollisionEditor.CopyDocument());
        editors.MapEditor.Undo();
        Assert.Equal(["Effect Moved: 0x111111 was moved by 0.5 m and turned (take back)"], await Compare(changes));
    },
    GeomFixtures.BuildWithMarkers(
        Endianness.Big,
        GeomFixtures.Marker(0x111111, 2, new Vector3(0, 0, 0)),
        GeomFixtures.Marker(0x111111, 2, new Vector3(1000, 0, 0)),
        GeomFixtures.Marker(0x222222, 4098, new Vector3(2000, 0, 0)),
        GeomFixtures.Marker(0x333333, 2, new Vector3(3000, 0, 0))));

    [Fact]
    public void A_deleted_marker_is_named_by_what_stood_on_it() => Open(
        "main {\n chara [656b68] [888888] -model crate -prop_pos [333333]\n}\n",
        async (tools, _, temp) =>
        {
            await tools.Markers.DeleteMarker(tools.Markers.ListMarkers("333333").Markers.Single().Id);
            await tools.Stage.SaveStage();
            // The editors do not know any more where the crate was.
            await tools.Stage.OpenStage(temp.GetPath("game/n001a"));
            using var changes = new MapChangesViewModel(tools.Session.Stage.Editors);
            Assert.Equal(["Effect Deleted: crate on 0x333333 was deleted"], await Compare(changes));
        },
        GeomFixtures.BuildWithMarkers(
            Endianness.Big,
            GeomFixtures.Marker(0x222222, 2, new Vector3(0, 0, 0)),
            GeomFixtures.Marker(0x333333, 2, new Vector3(3000, 0, 0))));

    [Fact]
    public void Lights_are_compared_and_taken_back() => Open("main {\n chara 1\n}\n", async (tools, changes, _) =>
    {
        var map = tools.Session.Stage.Map;
        var file = map.LightDocuments.Single().Document;
        var original = file.ToArray();
        Assert.True(map.Show(new GlobalLightTarget(file)));
        var global = Assert.IsType<LightEntity>(map.SelectedOutlineItem);
        (global.ColorR, global.AmbientG, global.DirectionX) = (1, 2, 3);
        foreach (var kind in file.Groups.Where(group => group.Lights.Count > 0).DistinctBy(group => group.Kind))
        {
            Assert.True(map.Show(new LightTarget(kind.Lights[0])));
            var light = Assert.IsType<LightEntity>(map.SelectedOutlineItem);
            (light.PositionX, light.DirectionZ, light.ColorA, light.AmbientB) = (light.PositionX + 500, 0.25f, 9, 8);
            (light.RangeValue, light.BoxRangeValue, light.LengthValue) = (11, 12, 13);
            (light.UmbraValue, light.PenumbraValue, light.ForceValue) = (0.5f, 0.4f, 0.3f);
            light.Box = (-Vector3.One, Vector3.One);
            (light.SizeX, light.TurnY, light.FadeMaxZ) = (700, 33, 44);
        }
        const string rest = "given another color, given another reach or strength and given another box (take back)";
        Assert.Equal(
            [
                "Light Moved: A point light of stage.lt3 was moved by 0.5 m, " + rest,
                "Light Moved: A spot light of stage.lt3 was moved by 0.5 m, turned, " + rest,
                "Light Moved: A line light of stage.lt3 was moved by 0.5 m, turned, " + rest,
                "Light Moved: A black point light of stage.lt3 was moved by 0.5 m, given another reach or strength and given another box (take back)",
                "Light Moved: A character light of stage.lt3 was moved by 0.5 m, turned, given another color and given another box (take back)",
                "Light Turned: The global light of stage.lt3 was turned and given another color (take back)",
                "Light Turned: A parallel light of stage.lt3 was turned, " + rest
            ],
            await Compare(changes));
        foreach (var change in changes.Changes)
        {
            changes.TakeBack(change);
        }
        Assert.Equal(original, file.ToArray());
        Assert.Empty(changes.Changes);
        for (var step = 0; step < 7; step++)
        {
            map.Undo();
        }
        Assert.Equal(7, (await Compare(changes)).Length);

        var group = file.Groups[^1];
        group.BoundsMax += Vector4.UnitX;
        group.Lights.Clear();
        group = file.Groups[0];
        group.BoundsMax += Vector4.UnitX;
        Assert.Equal(
            [
                "Light Changed: Light group 0 of stage.lt3 was given other bounds",
                "Light Changed: Light group 208 of stage.lt3 was given other bounds",
                "Light Deleted: A character light of stage.lt3 was deleted"
            ],
            (await Compare(changes)).Skip(7));
    }, files: [("stage.lt3", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Lit", "n012a.lt3")))]);

    [Fact]
    public void Lights_that_changed_together_are_told_apart() => Open("main {\n chara 1\n}\n", async (tools, changes, _) =>
    {
        var map = tools.Session.Stage.Map;
        var groups = map.LightDocuments.Single().Document.Groups;
        // They have no position, but every one has another box.
        var parallel = groups.First(group => group.Lights.OfType<LitParallelLight>().DistinctBy(light => light.BoundsMin).Count() > 1);
        foreach (var record in parallel.Lights.Take(2))
        {
            Assert.True(map.Show(new LightTarget(record)));
            Assert.IsType<LightEntity>(map.SelectedOutlineItem).ColorR ^= 1;
        }
        const string recolored = "Light Changed: A parallel light of stage.lt3 was given another color (take back)";
        var both = new[] { recolored, recolored };
        Assert.Equal(both, await Compare(changes));
        await tools.Stage.Undo(2);

        Assert.True(map.Show(new LightTarget(groups.First(group => group.Lights.FirstOrDefault() is LitPointLight).Lights[^1])));
        var point = Assert.IsType<LightEntity>(map.SelectedOutlineItem);
        point.PositionX += point.RangeValue + 5000;
        Assert.StartsWith("Light Moved: A point light", Assert.Single(await Compare(changes)));

        // Nothing is left of the old light.
        point.ColorR ^= 1;
        point.RangeValue += 1;
        var replaced = new[]
        {
            "Light Added: A point light of stage.lt3 was added", "Light Deleted: A point light of stage.lt3 was deleted"
        };
        Assert.Equal(replaced, await Compare(changes));
    }, files: [("stage.lt3", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Lit", "n012a.lt3")))]);

    [Fact]
    public void Nodes_are_compared_and_taken_back() => Open("main {\n chara 1\n}\n", async (tools, changes, _) =>
    {
        var map = tools.Session.Stage.Map;
        await tools.Navigation.EditNode(0, 1, [100, 3000, 0]);
        await tools.Navigation.LinkNodes(0, 0, 2, 777);
        Assert.Equal(
            [
                "Navigation Moved: Node 1 of zone 0 was moved by 3 m (take back)",
                "Navigation Changed: Node 0 of zone 0 was connected in another way",
                "Navigation Changed: Node 2 of zone 0 was connected in another way"
            ],
            await Compare(changes));
        changes.Show(Entry(changes, ChangeKind.Moved));
        Assert.Equal(1, Assert.IsType<NavigationOutlineItem>(map.SelectedOutlineItem).NodeIndex);

        await tools.Stage.Undo();
        await Compare(changes);
        changes.TakeBack(Entry(changes, ChangeKind.Moved));
        Assert.Equal(NavigationFixtures.Zon(), map.NavigationEditor.ZonDocument!.Snapshot());
        map.Undo();
        Assert.Equal(3000, map.NavigationEditor.ZonDocument.Document.Zones[0].Nodes[1].Position.Y);
    }, files: [("stage.zon", NavigationFixtures.Zon())], game: "arcade");

    [Fact]
    public void Collision_is_summed_up() => Open("main {\n chara 1\n}\n", async (tools, changes, temp) =>
    {
        await tools.Collision.ImportCollision(WorldToolsTests.WriteFloor(temp), "replace");
        // The grid of the game cuts a large polygon into several.
        Assert.Equal(
            [
                "Collision Changed: The ground and walls were changed: 4 polygons are new or changed, 1 polygon is gone or changed, 1 other shape is gone or changed. They have 4 polygons in 4 blocks now instead of 1 in 2."
            ],
            await Compare(changes));

        changes.Show(changes.Changes[0]);
        Assert.Contains("not at one place", changes.Message);
    });

    [Fact]
    public void A_stage_outside_the_game_needs_another_copy_to_compare_with() => Open("main {\n chara 1\n}\n", async (tools, changes, temp) =>
    {
        await changes.CompareAsync();
        Assert.True(changes.NeedsFolder);
        Assert.False(changes.HasSource);
        Assert.Contains("Choose another copy of this stage", changes.Summary);

        await changes.CompareWithAsync(Directory.CreateDirectory(temp.GetPath("empty")).FullName);
        Assert.Contains("is not the folder of a stage", changes.Summary);

        // The script of a copy can have another name.
        var other = temp.GetPath("other");
        MapFixture.WriteStage(other, "main {\n chara 1\n chara [07a516] [222221] -model crate -pos 0 0 9000\n}\n",
            GeomFixtures.Build(Endianness.Big, 0x111111, 0x222222));
        File.Move(Path.Combine(other, "scenerio.gcx"), Path.Combine(other, "n001a.gcx"));
        File.WriteAllText(Path.Combine(other, "old.txt"), "old");
        File.WriteAllText(Path.Combine(other, "notes.txt"), "old");
        await changes.CompareWithAsync(other);
        Assert.Equal(
            [
                "Object Deleted: crate was deleted",
                "Collision Deleted: The collision mesh 0x222222 was deleted",
                "File Changed: notes.txt was changed and has 5 bytes instead of 3",
                "File Deleted: old.txt was deleted"
            ],
            await Compare(changes));
        Assert.Equal($"Compared with {other}", changes.Source);
        Assert.False(changes.CanUseOriginals);
    }, files: [("notes.txt", "newer"u8.ToArray())], isInGame: false);

    [Fact]
    public void Files_are_compared_with_their_originals() => Open("main {\n chara 1\n}\n", async (tools, changes, temp) =>
    {
        var source = temp.GetPath("source");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "list.txn"), GameFixtures.TextureList("list", "metal", "wood"));
        File.WriteAllBytes(Path.Combine(source, "barrel.mdn"), Barrel());
        await tools.Files.WriteFiles(Path.Combine(source, "list.txn"), "list.txn");
        await tools.Files.WriteFiles(Path.Combine(source, "list.txn"), "cache.qar::list.txn");
        await tools.Files.WriteFiles(Path.Combine(source, "barrel.mdn"), "barrel.mdn");
        await tools.Files.DeleteFiles(["old.txn"]);
        string[] expected =
        [
            "File Added: barrel.mdn was added",
            "File Changed: list.txn was changed and has 256 bytes instead of 128",
            "File Changed: list.txn in cache.qar was changed and has 256 bytes instead of 128",
            "File Changed: data.cnf was changed and has 74 bytes instead of 71",
            "File Deleted: old.txn was deleted"
        ];
        Assert.Equal(expected, await Compare(changes));
        await tools.Stage.SaveStage();
        Assert.Equal(expected, await Compare(changes));

        // Haven keeps the new file before its second change, but it is not one of the original files.
        File.WriteAllBytes(Path.Combine(source, "barrel.mdn"), GameFixtures.Model("list", "metal"));
        await tools.Files.WriteFiles(Path.Combine(source, "barrel.mdn"), "barrel.mdn");
        await tools.Stage.SaveStage();
        Assert.Equal(expected, await Compare(changes));
    },
    files:
    [
        ("data.cnf", ".resident\nscenerio.gcx\nstage.geom\ncrate.mdn\nlist.txn\nold.txn\ncache.qar\n"u8.ToArray()),
        ("list.txn", GameFixtures.TextureList("list", "wood")),
        ("old.txn", GameFixtures.TextureList("old", "wood")),
        ("cache.qar", GameFixtures.Qar(("list.txn", GameFixtures.TextureList("list", "wood")), ("same.txn", GameFixtures.TextureList("same", "wood"))))
    ]);

    [Fact]
    public void The_list_is_about_the_stage_that_is_open_now() => Open("main {\n chara 1\n}\n", async (tools, changes, temp) =>
    {
        var editors = tools.Session.Stage.Editors;
        var other = temp.GetPath("game/n002a");
        MapFixture.WriteStage(other, "main {\n chara 1\n}\n", GeomFixtures.Build(Endianness.Big, 0x111111));
        await tools.Objects.PlaceObject("crate", [1, 2, 3]);
        Assert.Single(await Compare(changes));
        await changes.CompareWithAsync(other);
        Assert.True(changes.CanUseOriginals);

        await tools.Stage.SaveStage();
        var running = changes.CompareAsync();
        Assert.True(changes.IsRunning);
        await editors.LoadFromFolderAsync(other);
        await running;
        Assert.False(changes.IsRunning);
        Assert.Empty(changes.Rows);
        Assert.StartsWith("Another stage was opened.", changes.Summary);
        // The folder was a copy of the other stage.
        Assert.StartsWith("Compared with the files from before", changes.Source);
        Assert.Empty(await Compare(changes));
    });

    private static byte[] Barrel()
    {
        using var file = new MemoryStream();
        MdnFile.Write(file, GameFixtures.Square(0x78), Endianness.Big);
        return file.ToArray();
    }

    private static string[] Match(string before, string now)
    {
        var changes = ListMatcher.FindChanges(
            Read(before), Read(now), item => item.Name, item => item.Place, item => new Vector3(item.Place, 0, 0));
        return changes.Select(change => $"{Write(change.Before)}>{Write(change.Now)}").ToArray();

        static Thing[] Read(string list) => list.Split(' ')
            .Select(item => item.Split('@'))
            .Select(parts => new Thing(parts[0], int.Parse(parts[1])))
            .ToArray();
        static string Write(Thing? item) => item == null ? "-" : $"{item.Name}@{item.Place}";
    }

    private static int Find(AgentTools tools, int x) =>
        tools.Objects.ListObjects().Objects.Single(item => item.Position?[0] == x).Id;

    private static MapChange Entry(MapChangesViewModel changes, ChangeKind kind) =>
        changes.Changes.Single(change => change.Kind == kind);

    private static async Task<string[]> Compare(MapChangesViewModel changes)
    {
        await changes.CompareAsync();
        Assert.Empty(changes.Skipped);
        return changes.Changes
            .Select(change => $"{change.Thing} {change.Kind}: {change.Name} {change.Text}{(change.CanTakeBack ? " (take back)" : string.Empty)}")
            .ToArray();
    }

    /// <summary>Opens a stage in the folder of a game, where the originals of changed files are kept.</summary>
    private static void Open(
        string script,
        Func<AgentTools, MapChangesViewModel, TempDirectory, Task> test,
        byte[]? geometry = null,
        (string Name, byte[] Data)[]? files = null,
        string game = "mgo2",
        bool isInGame = true)
    {
        using var temp = new TempDirectory();
        var folder = temp.GetPath("game/n001a");
        var endianness = game == "arcade" ? Endianness.Little : Endianness.Big;
        MapFixture.WriteStage(folder, script, geometry ?? GeomFixtures.Build(endianness, 0x111111));
        foreach (var (name, data) in files ?? [])
        {
            File.WriteAllBytes(Path.Combine(folder, name), data);
        }
        AgentTools.Run(folder, async tools =>
        {
            using var changes = new MapChangesViewModel(tools.Session.Stage.Editors);
            await test(tools, changes, temp);
        }, root: isInGame ? temp.GetPath("game") : null, game: game);
    }

    private sealed record Thing(string Name, int Place);
}

using HavenStudio.Editors;
using HavenStudio.Editors.Lighting;
using HavenStudio.Extensions;
using HavenStudio.Formats.Lit;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;

namespace HavenStudio.Tests.Editors;

/// <summary>Loading the light settings of another stage.</summary>
public sealed class LookImportTests
{
    private const string Sky = "\n    command [ce2d24] \\\n        -adjust_color 600 600 400\n";

    private static readonly byte[] Geometry = GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x10);

    [Fact]
    public void All_values_of_the_other_map_are_one_step() => RunImport(
        Look("1 2 3", fog: "10 20 30", filter: "100 100 100"),
        Look("7 8 9", fog: "40 50 60", filter: "70 86 96"), async (map, gcx, import, stage) =>
    {
        var before = gcx.CopyDocument();
        await import.ChooseAsync(stage);
        Assert.Equal(
            ["Sun", "Light around objects", "Fog", "Color filter"],
            import.Parts.Where(part => part.IsAvailable).Select(part => part.Title));
        Assert.Empty(import.Message);

        import.Load();

        Assert.Equal(Compile(Look("7 8 9", fog: "40 50 60", filter: "70 86 96")), gcx.CopyDocument());
        Assert.True(gcx.IsDirty);
        Assert.Equal("load light settings of Other", map.UndoDescription);
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.CanUndo);
        map.Redo();

        // Once more has nothing to do.
        import.Load();
        Assert.Equal("This map already has the light settings of Other.", map.ManipulationStatus);
        map.Undo();
        Assert.False(map.CanUndo);
    });

    [Fact]
    public void Only_the_chosen_parts_are_loaded() => RunImport(
        Look("1 2 3", fog: "10 20 30", filter: "100 100 100"),
        Look("7 8 9", fog: "40 50 60", filter: "70 86 96"), async (_, gcx, import, stage) =>
    {
        await import.ChooseAsync(stage);
        foreach (var part in import.Parts)
        {
            part.IsChosen = part.Title is "Fog" or "Color filter";
        }

        import.Load();

        Assert.Equal(Compile(Look("1 2 3", fog: "40 50 60", filter: "70 86 96")), gcx.CopyDocument());
        import.Parts.Single(part => part.Title == "Fog").IsChosen = false;
        Assert.True(import.CanLoad);
        import.Parts.Single(part => part.Title == "Color filter").IsChosen = false;
        Assert.False(import.CanLoad);
    });

    [Fact]
    public void One_look_of_the_other_map_goes_into_the_shown_look() => RunImport(
        TwoLooks("1 1 1", "2 2 2"), TwoLooks("3 3 3", "4 4 4"), async (map, gcx, import, stage) =>
    {
        map.SelectedLook = map.Looks[1];
        await import.ChooseAsync(stage);
        Assert.True(import.HasLooks);

        import.SelectedLook = import.Looks[1];
        import.Load();
        Assert.Equal(Compile(TwoLooks("1 1 1", "4 4 4")), gcx.CopyDocument());

        // The list of looks clears its selection when it gets others.
        import.SelectedLook = null;
        Assert.Equal(import.Looks[1], import.SelectedLook);
        import.SelectedLook = import.Looks[0];
        import.Load();
        Assert.Equal(Compile(TwoLooks("1 1 1", "3 3 3")), gcx.CopyDocument());
    });

    [Fact]
    public void A_map_without_a_sky_lends_and_takes_the_rest()
    {
        var indoors = Look("1 2 3", fog: "10 20 30", filter: "100 100 100");
        var outdoors = Look("7 8 9", fog: "40 50 60", filter: "70 86 96");
        RunImport(indoors, outdoors, async (_, gcx, import, stage) =>
        {
            await import.ChooseAsync(stage);
            Assert.Empty(import.Message);
            import.Load();
            Assert.Equal(Compile(outdoors), gcx.CopyDocument());
        });
        RunImport(indoors, WithSky(outdoors), async (_, gcx, import, stage) =>
        {
            await import.ChooseAsync(stage);
            Assert.Equal("The script of this map does not set these, so they cannot be loaded: sky color.", import.Message);
            import.Load();
            Assert.Equal(Compile(outdoors), gcx.CopyDocument());
        });
        RunImport(WithSky(indoors), outdoors, async (_, gcx, import, stage) =>
        {
            await import.ChooseAsync(stage);
            Assert.Equal("Other does not set these, so this map keeps its own: sky color.", import.Message);
            import.Load();
            Assert.Equal(Compile(WithSky(outdoors)), gcx.CopyDocument());
        });
    }

    [Fact]
    public void A_value_that_followed_another_one_is_written_when_it_would_change_with_it() => RunImport(
        // Without chara_color, objects get the color of the stage. Both maps light them the same before the change.
        "main {\n    command [71e7d6] \\\n        -color 400 400 400\n}\n",
        "main {\n    command [71e7d6] \\\n        -color 900 900 900 \\\n        -chara_color 400 400 400\n}\n",
        async (_, gcx, import, stage) =>
    {
        await import.ChooseAsync(stage);
        import.Load();
        Assert.Equal(
            Compile("main {\n    command [71e7d6] \\\n        -color 900 900 900 \\\n        -chara_color 400 400 400\n}\n"),
            gcx.CopyDocument());
    });

    [Fact]
    public void A_sun_that_is_only_in_the_light_file_of_the_other_map_is_loaded_too() => RunImport(
        "main {\n    command [71e7d6] \\\n        -color 1 2 3\n}\n",
        "main {\n    command [71e7d6] \\\n        -l 1\n}\n",
        async (_, gcx, import, stage) =>
    {
        File.WriteAllBytes(Path.Combine(stage.Folder!, "damaged.lt3"), [1, 2, 3]);
        await import.ChooseAsync(stage);
        Assert.False(import.CanLoad);
        Assert.StartsWith("The sun of this stage is in its light file", import.Message);

        File.WriteAllBytes(Path.Combine(stage.Folder!, "a_sky.lt3"), Lights(new LitColor(9, 9, 9, 1)));
        File.WriteAllBytes(Path.Combine(stage.Folder!, "sun.lt3"), Lights(new LitColor(255, 0, 51, 2)));

        await import.ChooseAsync(stage);
        import.Load();

        Assert.Equal(
            Compile("main {\n    command [71e7d6] \\\n        -color 2000 0 400 \\\n        -dir 0 0 1000\n}\n"), gcx.CopyDocument());

        static byte[] Lights(LitColor sun)
        {
            using var stream = new MemoryStream();
            new LitFile { Color = sun, Direction = Vector4.UnitZ, Ambient = new LitColor(0, 0, 0, 0) }.Write(stream);
            return stream.ToArray();
        }
    });

    [Fact]
    public void The_open_map_lends_its_other_look_with_edits_that_are_not_saved() => RunImport(
        TwoLooks("1 1 1", "2 2 2"), TwoLooks("3 3 3", "4 4 4"), async (map, gcx, import, stage) =>
    {
        map.LookSettings.Sections[0].Settings.OfType<LookColor>().First().Red = 5;
        map.SelectedLook = map.Looks[1];

        await import.ChooseAsync(stage with { IsOpen = true });
        import.Load();

        Assert.Equal(Compile(TwoLooks("5 1 1", "5 1 1")), gcx.CopyDocument());
    });

    [Fact]
    public void A_stage_that_was_read_too_late_is_not_shown() => Run(
        Look("1 2 3", fog: "10 20 30", filter: "100 100 100"), Geometry, async (map, _, _) =>
    {
        var reads = new Dictionary<string, TaskCompletionSource<LookSource>>();
        using var library = new GameLibrary(Path.GetTempPath(), Path.GetTempPath());
        using var import = new LookImportViewModel(
            map, new StageSelectorViewModel(library, () => GameType.MetalGearOnline2, () => null, () => []),
            (folder, _) => (reads[folder] = new TaskCompletionSource<LookSource>()).Task);

        var first = import.ChooseAsync(new StageRow("First", Folder: "first"));
        var second = import.ChooseAsync(new StageRow("Second", Folder: "second"));
        Assert.Equal(("Second", false), (import.StageTitle, import.CanLoad));
        reads["first"].SetResult(new LookSource(map.Looks, null));
        await Pump(first);
        Assert.Equal(("Second", false), (import.StageTitle, import.CanLoad));
        reads["second"].SetResult(new LookSource(map.Looks, null));
        await Pump(second);
        Assert.Equal(("Second", true), (import.StageTitle, import.CanLoad));

        var third = import.ChooseAsync(new StageRow("Third", Folder: "third"));
        import.Clear();
        reads["third"].SetException(new IOException("Gone"));
        await Pump(third);
        Assert.False(import.HasStage || import.HasMessage || import.CanLoad);
    });

    [Fact]
    public void A_stage_that_cannot_be_read_says_why() => RunImport(
        Look("1 2 3", fog: "10 20 30", filter: "100 100 100"), "main {\n    chara 5\n}\n", async (_, gcx, import, stage) =>
    {
        await import.ChooseAsync(stage);
        Assert.False(import.CanLoad);
        Assert.StartsWith("Other does not set these", import.Message);

        File.WriteAllBytes(Path.Combine(stage.Folder!, "scenerio.gcx"), [1, 2, 3]);
        await import.ChooseAsync(stage);
        Assert.False(import.CanLoad);
        Assert.True(import.HasMessage);

        File.Delete(Path.Combine(stage.Folder!, "scenerio.gcx"));
        await import.ChooseAsync(stage);
        Assert.Equal("This stage has no script, so it has no light settings.", import.Message);
        import.Load();
        Assert.False(gcx.IsDirty);
    });

    private static void RunImport(
        string mine,
        string other,
        Func<MapEditorViewModel, GcxEditorViewModel, LookImportViewModel, StageRow, Task> test) =>
        Run(mine, Geometry, async (map, gcx, _) =>
        {
            using var temp = new TempDirectory();
            var folder = temp.GetPath("stage/other");
            WriteStage(folder, other, Geometry);
            using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
            using var import = new LookImportViewModel(
                map,
                new StageSelectorViewModel(library, () => GameType.MetalGearOnline2, () => null, () => []),
                async (path, token) =>
                {
                    var stage = new WorkspaceCatalog(path, EndianBinaryReader.DefaultEndianness);
                    await stage.ScanAsync(token);
                    return LookSource.Read(stage, token);
                });
            await test(map, gcx, import, new StageRow("Other", Folder: folder));
        });

    private static string Look(string sun, string fog, string filter) => $$"""
        main {
            command [71e7d6] \
                -dir -211 -865 453 \
                -color {{sun}}
            command [dde914] \
                -near 0 \
                -far 5000 \
                -rgb {{fog}}
            command [98cbce] \
                -scale {{filter}} \
                -mono 5
        }
        """;

    private static string WithSky(string look) => look[..look.LastIndexOf('}')] + Sky.TrimStart('\n') + "}\n";

    private static string TwoLooks(string day, string night) => $$"""
        main {
            if ({
                command [5e8ea5]
            } & 32) {
                command [71e7d6] \
                    -color {{night}}
            } else {
                command [71e7d6] \
                    -color {{day}}
            }
        }
        """;
}

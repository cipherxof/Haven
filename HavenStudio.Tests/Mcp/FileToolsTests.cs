using System.Text;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Mcp.Tools;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.AgentTools;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Mcp;

public sealed class FileToolsTests
{
    private const string Manifest = "cache.dar\r\ncache.dlz\r\nstage.geom\r\n";

    static FileToolsTests() => SettingsStore.Current.IsTemporary = true;

    [Fact]
    public void Exported_files_come_back_without_a_change() => Run(async (tools, temp) =>
    {
        var before = ReadAll(tools.Folder);
        var output = temp.GetPath("out");
        var exported = await tools.Files.ExportFiles(["*"], output, unpack: true);

        Assert.Equal("one", File.ReadAllText(Path.Combine(output, "cache.dar", "a.txt")));
        Assert.True(File.Exists(Path.Combine(output, "cache.dld")));
        Assert.False(File.Exists(Path.Combine(output, "cache.dlz")));
        var written = await tools.Files.WriteFiles(output);
        Assert.Equal((0, exported.Total), (written.Total, written.Unchanged!.Value));
        Assert.Empty(tools.Stage.GetStage().Unsaved);
        Assert.Equal(before, ReadAll(tools.Folder));

        await Fails(() => tools.Files.ExportFiles(["data.cnf"], output), "exists already");
        await Fails(() => tools.Files.ExportFiles(["data.cnf"], Path.Combine(tools.Folder, "out")), "which the game reads");
    });

    [Fact]
    public void Files_are_changed_added_and_deleted_and_all_of_it_can_be_undone() => Run(async (tools, temp) =>
    {
        var before = ReadAll(tools.Folder);
        var source = temp.GetPath("in");
        Write(source, "cache.dar/a.txt", "changed");
        Write(source, "cache.dar/new.txt", "new");
        Write(source, "extra.dlz", File.ReadAllBytes(Path.Combine(tools.Folder, "cache.dlz")));

        var written = await tools.Files.WriteFiles(source);
        Assert.Equal(
            [("cache.dar::a.txt", "changed"), ("cache.dar::new.txt", "added"), ("extra.dlz", "added"), ("data.cnf", "changed")],
            written.Files.Select(file => (file.Path, file.Change)));
        Assert.Equal(["cache.dar::a.txt", "cache.dar::b.txt", "cache.dar::new.txt"], tools.Files.ListFiles(".txt").Files.Select(file => file.Path).Order());
        Assert.Equal(before, ReadAll(tools.Folder));

        Assert.Equal(["cache.dar::b.txt"], (await tools.Files.DeleteFiles(["cache.dar::b*"])).Files.Select(file => file.Path));
        await tools.Stage.SaveStage();
        Assert.Equal(Manifest.Replace("cache.dlz\r\n", "cache.dlz\r\nextra.dlz\r\n"), File.ReadAllText(Path.Combine(tools.Folder, "data.cnf")));
        await tools.Stage.OpenStage(tools.Folder, "mgs4");
        Assert.Equal(["cache.dar::a.txt", "cache.dar::new.txt"], tools.Files.ListFiles(".txt").Files.Select(file => file.Path).Order());

        // The line of a deleted file goes with it.
        await tools.Files.DeleteFiles(["extra.dlz"]);
        Assert.Equal(Manifest, Encoding.Latin1.GetString(tools.Session.Stage.Files.ReadAllBytes(FindPath(tools, "data.cnf"))));
        await tools.Stage.Undo();
        Assert.Contains(tools.Files.ListFiles("extra").Files, file => file.Path == "extra.dlz");
        Assert.Empty(tools.Stage.GetStage().Unsaved);
    });

    [Fact]
    public void Files_get_their_saved_or_first_contents_back()
    {
        using var temp = new TempDirectory();
        var game = temp.GetPath("game");
        var folder = WriteStage(temp, "game/stage/n001a");
        AgentTools.Run(folder, root: game, game: "mgs4", test: async tools =>
        {
            Assert.True(tools.Stage.GetStage().OriginalsKept);
            var source = temp.GetPath("in/a.txt");
            foreach (var text in new[] { "two", "three" })
            {
                File.WriteAllText(source, text);
                await tools.Files.WriteFiles(source);
                if (text == "two")
                {
                    await tools.Stage.SaveStage();
                }
            }
            Assert.Equal("three", ReadText(tools, "cache.dar::a.txt"));

            await tools.Files.RestoreFiles(["cache.dar::a.txt"]);
            Assert.Equal("two", ReadText(tools, "cache.dar::a.txt"));
            Assert.Empty(tools.Stage.GetStage().Unsaved);
            Assert.True(tools.Files.ListFiles("cache.dar").Files.Single(file => file.Path == "cache.dar").Original);

            await Fails(() => tools.Files.RestoreFiles(["cache.dar::a.txt"], original: true), "whole archives");
            await Fails(() => tools.Files.RestoreFiles(["stage.geom"], original: true), "no original");
            await tools.Files.RestoreFiles(["cache.dar"], original: true);
            Assert.Equal("one", ReadText(tools, "cache.dar::a.txt"));
        });
    }

    [Fact]
    public void Files_that_would_break_the_stage_are_refused() => Run(async (tools, temp) =>
    {
        var text = temp.GetPath("in/note.txt");
        File.WriteAllText(text, "hello");

        await Fails(() => tools.Files.WriteFiles(text), "no file note.txt yet");
        await Fails(() => tools.Files.WriteFiles(text, "scenerio.gcx"), "cannot be read");
        await Fails(() => tools.Files.WriteFiles(text, "cache.dar"), "is an archive");
        var textures = temp.GetPath("in/cache.dld");
        File.WriteAllText(textures, "hello");
        await Fails(() => tools.Files.WriteFiles(textures), "is not a .dld file");
        await Fails(() => tools.Files.WriteFiles(text, "../note.txt"), "not a file in the folder");
        await Fails(() => tools.Files.WriteFiles(text, "none.dar::note.txt"), "no archive none.dar");
        await Fails(() => tools.Files.DeleteFiles(["stage.geom"]), "is open");
        await Fails(() => tools.Files.DeleteFiles(["*"]), "is open");
        await Fails(() => tools.Files.DeleteFiles(["none.txt"]), "no file none.txt");
        Assert.Empty(tools.Stage.GetStage().Unsaved);

        // The game probably has no use for this, but it does not break Haven.
        Assert.Contains("cannot be read", Assert.Single((await tools.Files.WriteFiles(text, "cache.dar::a.mdn")).Warnings!));
    });

    [Fact]
    public void The_open_script_is_only_replaced_when_no_edit_is_lost() => Run(async (tools, temp) =>
    {
        var script = temp.GetPath("in/scenerio.gcx");
        File.WriteAllBytes(script, MapFixture.Compile("main {\n    chara 2\n}\n"));
        await tools.Objects.PlaceObject("crate", [1, 2, 3]);
        await Fails(() => tools.Files.WriteFiles(script), "would be lost");
        Assert.Single(tools.Objects.ListObjects().Objects);

        await tools.Stage.Undo();
        await tools.Stage.SaveStage();
        Assert.Contains("cannot be undone", (await tools.Files.WriteFiles(script)).Notice);
        Assert.Equal("main", tools.Stage.GetStage().Procedures);
        Assert.Equal(["scenerio.gcx"], (await tools.Stage.SaveStage()).Saved);
        Assert.Equal(File.ReadAllBytes(script), File.ReadAllBytes(Path.Combine(tools.Folder, "scenerio.gcx")));
    });

    [Fact]
    public void A_folder_becomes_a_new_archive() => Run(async (tools, temp) =>
    {
        Write(temp.GetPath("in"), "x.txt", "inside");
        var written = await tools.Files.WriteFiles(temp.GetPath("in"), "extra.dar");
        Assert.Equal(["extra.dar", "data.cnf"], written.Files.Select(file => file.Path));
        Assert.Equal("inside", ReadText(tools, "extra.dar::x.txt"));
    });

    [Fact]
    public void Textures_are_exported_replaced_added_and_deleted() => Run(async (tools, temp) =>
    {
        Assert.Equal([Hash("brick"), Hash("sand")], (await tools.Textures.ListTextures()).Textures.Select(texture => Arguments.ReadHash(texture.Hash)));
        var output = temp.GetPath("out");
        Assert.Equal(2, (await tools.Textures.ExportTextures(output, list: "cache.dar::stage.txn")).Textures);
        Assert.Equal(1, DdsFile.Read(Path.Combine(output, $"{Hash("brick"):X8}.dds")).MainData[0]);

        // The same pictures leave the files as they are.
        Assert.Contains("nothing was changed", Assert.Single((await tools.Textures.ImportTextures(output)).Warnings!, warning => warning.Contains("already")));
        Assert.Empty(tools.Stage.GetStage().Unsaved);

        var source = temp.GetPath("in");
        WriteDds(source, $"{Hash("brick"):X8}.dds", 60);
        await tools.Textures.ImportTextures(source);
        Assert.Equal([60, 2], ReadFills(tools));

        await Fails(() => tools.Textures.ImportTextures(WriteDds(temp.GetPath("new"), "grass.dds", 70)), "no texture grass");
        await Fails(() => tools.Textures.ImportTextures(WriteDds(temp.GetPath("new"), "0x123456.dds", 70)), "must not start with 0x");
        var added = await tools.Textures.ImportTextures(temp.GetPath("new/grass.dds"), "cache.dar::stage.txn");
        Assert.Equal("added", Assert.Single(added.Textures).Change);
        Assert.Equal([60, 2, 70], ReadFills(tools));

        await tools.Textures.DeleteTexture("brick");
        Assert.Equal([2, 70], ReadFills(tools));
        await Fails(() => tools.Textures.DeleteTexture("brick"), "no texture brick");

        await tools.Stage.Undo(3);
        Assert.Equal([1, 2], ReadFills(tools));
        Assert.Empty(tools.Stage.GetStage().Unsaved);
    });

    private static void Run(Func<AgentTools, TempDirectory, Task> test)
    {
        using var temp = new TempDirectory();
        AgentTools.Run(WriteStage(temp, "n001a"), tools => test(tools, temp), game: "mgs4");
    }

    private static string WriteStage(TempDirectory temp, string folder)
    {
        _ = SettingsStore.Current;
        var path = temp.GetPath(folder);
        MapFixture.WriteStage(path, "proc 1 {\n    chara 1\n}\nmain {\n    @proc1\n}\n", GeomFixtures.Build(Endianness.Big, 0x111111));
        return GameFixtures.WriteStage(
            temp,
            folder,
            ("cache.dar", Dar(("a.txt", "one"u8.ToArray()), ("b.txt", "other"u8.ToArray()), ("stage.txn", TextureList("stage", "brick", "sand")))),
            ("cache.dlz", TextureData(".dlz", ("stage", 0, DldPriority.Main, 1), ("stage", 1, DldPriority.Main, 2))),
            ("data.cnf", Encoding.Latin1.GetBytes(Manifest)));
    }

    private static WorkspacePath FindPath(AgentTools tools, string name) =>
        tools.Session.Stage.Files.Snapshot!.Files.Single(file => StagePath.Write(tools.Session.Stage, file.Path) == name).Path;

    private static string ReadText(AgentTools tools, string name) =>
        Encoding.UTF8.GetString(tools.Session.Stage.Files.ReadAllBytes(FindPath(tools, name)));

    private static int[] ReadFills(AgentTools tools)
    {
        var service = new TxnTextureEditorService(FindPath(tools, "cache.dar::stage.txn"), tools.Session.Stage.Files);
        return service.Entries
            .Select(entry => (int)service.Containers.Single().Dld.Textures.First(texture => texture.EntryNumber == entry.Index).Data[0])
            .ToArray();
    }

    private static string WriteDds(string folder, string name, byte fill)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        DdsFile.Create(path, 4, 4, "DXT1", 1, Enumerable.Repeat(fill, 8).ToArray());
        return path;
    }

    private static void Write(string folder, string name, string text) => Write(folder, name, Encoding.UTF8.GetBytes(text));

    private static void Write(string folder, string name, byte[] data)
    {
        var path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
    }

    private static SortedDictionary<string, string> ReadAll(string folder) => new(Directory
        .GetFiles(folder, "*", SearchOption.AllDirectories)
        .ToDictionary(file => Path.GetRelativePath(folder, file), file => Convert.ToHexString(File.ReadAllBytes(file))));
}

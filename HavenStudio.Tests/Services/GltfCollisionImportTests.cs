using HavenStudio.Editors;
using HavenStudio.Editors.Collision;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.Formats;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Services;

/// <summary>Collision from glTF files, and importing the same file again.</summary>
public sealed class GltfCollisionImportTests
{
    static GltfCollisionImportTests() => SettingsStore.Current.IsTemporary = true;

    [Theory]
    [InlineData(Endianness.Big)]
    [InlineData(Endianness.Little)]
    public async Task Every_kind_of_import_changes_the_geom_and_only_new_collision_the_volumes(Endianness byteOrder)
    {
        using var temp = new TempDirectory();
        var data = GeomFixtures.Build(byteOrder, 0x111111);
        var folder = GameFixtures.WriteStage(temp, "n001a",
            ("n001a.geom", data),
            ("cache.dar", GameFixtures.Dar(("n001a.vlm", StageVolumesTests.Volumes(byteOrder, 8)))));
        var stage = new WorkspaceCatalog(folder, byteOrder);
        await stage.ScanAsync();
        var path = WorkspacePath.Physical(Path.Combine(folder, "n001a.geom"));
        var exported = temp.GetPath("exported.gltf");
        using (var output = File.Create(exported))
        {
            GeomMeshExchange.ExportGltf(GeomFixtures.Load(data, byteOrder), output);
        }

        var moved = GltfCollisionImport.Prepare(stage, path, data, exported, CollisionImportKind.Positions);
        var reshaped = GltfCollisionImport.Prepare(stage, path, data, exported, CollisionImportKind.Mesh);
        var replaced = GltfCollisionImport.Prepare(stage, path, data, WriteFloor(temp), CollisionImportKind.Everything);

        Assert.Equal(path, Assert.Single(moved.Changes).Path);
        Assert.Equal(path, Assert.Single(reshaped.Changes).Path);
        Assert.Equal([path, WorkspacePath.ArchiveEntry(Path.Combine(folder, "cache.dar"), "n001a.vlm")],
            replaced.Changes.Select(change => change.Path));
        Assert.Contains("2 triangles", replaced.Text);
        Assert.Contains("n001a.vlm", replaced.Notice);
        Assert.Single(GeomFixtures.Load(replaced.Changes[0].Data!, byteOrder).GeomGroups);
        // Nothing is written yet.
        Assert.Equal(data, stage.ReadAllBytes(path));
    }

    [Fact]
    public void The_last_file_is_known_for_each_stage_and_its_changes_are_noticed() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var first = WriteStage(temp, "n001a");
        var second = WriteStage(temp, "n002a");
        var file = WriteFloor(temp);
        var editor = new CollisionEditorViewModel(new SceneHost());
        using var reimport = new CollisionReimport(editor);
        await Open(first);
        Assert.False(reimport.HasSource);

        reimport.Remember(first, CollisionSource.Of(file, CollisionImportKind.Mesh));
        await reimport.CheckAsync();
        Assert.Equal(("Reimport floor.gltf", false), (reimport.Title, reimport.IsChanged));

        await Open(second);
        Assert.False(reimport.HasSource);
        await Open(first);
        Assert.Equal((file, CollisionImportKind.Mesh), (reimport.Source!.File, reimport.Source.Kind));

        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        await reimport.CheckAsync();
        Assert.Equal("Reimport floor.gltf (changed)", reimport.Title);

        reimport.Remember(first, CollisionSource.Of(file, CollisionImportKind.Mesh));
        await reimport.CheckAsync();
        Assert.False(reimport.IsChanged);

        File.Delete(file);
        await reimport.CheckAsync();
        Assert.Equal(("Reimport floor.gltf (not found)", false), (reimport.Title, reimport.IsChanged));

        // An import can end after another stage was opened.
        await Open(second);
        reimport.Remember(first, CollisionSource.Of(WriteFloor(temp), CollisionImportKind.Mesh));
        Assert.False(reimport.HasSource);

        async Task Open(WorkspacePath path)
        {
            editor.SetWorkspace(await GameFixtures.OpenAsync(Path.GetDirectoryName(path.PhysicalPath)!));
            await MapFixture.Pump(editor.LoadFromWorkspacePathAsync(path));
            Assert.Equal(path, editor.GeomWorkspacePath);
        }
    });

    [Fact]
    public void The_time_of_a_file_survives_the_settings_file()
    {
        using var temp = new TempDirectory();
        var source = CollisionSource.Of(WriteFloor(temp), CollisionImportKind.Everything);

        Assert.Equal(source, System.Text.Json.JsonSerializer.Deserialize<CollisionSource>(
            System.Text.Json.JsonSerializer.Serialize(source)));
    }

    private static WorkspacePath WriteStage(TempDirectory temp, string name) => WorkspacePath.Physical(Path.Combine(
        GameFixtures.WriteStage(temp, name, ($"{name}.geom", GeomFixtures.Build(Endianness.Big, 0x111111))), $"{name}.geom"));

    private static string WriteFloor(TempDirectory temp)
    {
        var path = temp.GetPath("floor.gltf");
        using var gltf = CollisionCompilerTests.BuildGltf(new CollisionCompilerTests.Mesh(
            "floor", "attr_0x34", [(0, 0, 0), (0, 0, 5000), (5000, 0, 5000), (5000, 0, 0)], [0, 1, 2, 0, 2, 3]));
        File.WriteAllBytes(path, gltf.ToArray());
        return path;
    }
}

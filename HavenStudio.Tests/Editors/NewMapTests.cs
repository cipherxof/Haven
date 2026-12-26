using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Lit;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;

namespace HavenStudio.Tests.Editors;

/// <summary>Making a map from a stage, without what the user does not want of it.</summary>
public sealed class NewMapTests
{
    /// <summary>
    /// Two objects that can be removed, one whose model comes from the call of a proc, the sky, and a command that uses
    /// a marker but places nothing.
    /// </summary>
    private const string Script = """
        proc 1 {
            chara [07a516] [444444] -model $arg1 -eft [a00004]
        }

        main {
            chara [07a516] [111111] -model crate -eft [a00001]
            [082bc9] [542b2d] -argc 2 -repeat 1 -data crate [a00002] -exec {
                chara [07a516] [222222] -model $arg1 -eft $arg2
            }
            @proc1 crate
            chara [ce2d24] [333333] -model night_sky -pos 0 100 0
            chara [123456] [555555] -spawn [a00003]
        }
        """;

    static NewMapTests() => SettingsStore.Current.IsTemporary = true;

    [Theory]
    [InlineData(Endianness.Big)]
    [InlineData(Endianness.Little)]
    public void Only_what_the_user_chose_is_left_out(Endianness byteOrder)
    {
        using var temp = new TempDirectory();
        var stage = WriteStage(temp, byteOrder);
        var before = Read(stage);

        var result = Create(temp, stage, byteOrder, removesObjects: true, removesEffects: true, removesLights: true, removesNavigation: true);

        Assert.Equal(before, Read(stage));
        Assert.Equal(temp.GetPath("maps/my_map"), result.Folder);
        Assert.Equal(
            "Removed: 2 objects, 3 effects, 1 light, the navigation of bots.\n\n" +
            "1 object stayed, because of how the script places it. Delete what you do not need in Scripting.",
            result.Text);
        var after = Read(result.Folder);
        Assert.Equal(["crate.mdn", "data.cnf", "scenerio.gcx", "stage.geom", "stage.lt3"], after.Keys);
        Assert.Equal(before["crate.mdn"], after["crate.mdn"]);
        Assert.Equal("stage.geom\nscenerio.gcx\n", System.Text.Encoding.ASCII.GetString(after["data.cnf"]));

        var geometry = GeomFixtures.Load(after["stage.geom"], byteOrder);
        // The markers of the object that stayed, of the spawn, and one that the script never names.
        Assert.Equal([0xA00003, 0xA00004, 0xA00005], geometry.GeoEffects.Select(effect => effect.Name));
        using var script = new MemoryStream(after["scenerio.gcx"]);
        var placed = new GcxModelReferenceScanner().Scan(GcxFile.Read(script), geometry, isMgs3: false).PlacedModels;
        Assert.Equal(2, placed.Count);
        Assert.Single(placed, placement => placement.EffectHash == 0xA00004);
        Assert.Single(placed, placement => placement.ModelHash == GameFixtures.Hash("night_sky"));

        using var lights = new MemoryStream(after["stage.lt3"]);
        var light = LitFile.Read(lights);
        Assert.Empty(light.Groups);
        Assert.Equal(new LitColor(200, 180, 160, 128), light.Color);
    }

    [Fact]
    public void A_map_without_changes_has_the_files_of_the_stage()
    {
        using var temp = new TempDirectory();
        var stage = WriteStage(temp, Endianness.Big);

        var result = Create(temp, stage, Endianness.Big, removesObjects: false, removesEffects: false, removesLights: false, removesNavigation: false);

        Assert.Empty(result.Text);
        Assert.Equal(Read(stage), Read(result.Folder));
    }

    [Fact]
    public void A_stage_that_cannot_be_read_gives_no_map()
    {
        using var temp = new TempDirectory();
        var stage = WriteStage(temp, Endianness.Big);
        File.WriteAllBytes(Path.Combine(stage, "stage.geom"), new byte[20]);

        Assert.Throws<InvalidDataException>(() => Create(
            temp, stage, Endianness.Big, removesObjects: true, removesEffects: true, removesLights: false, removesNavigation: false));

        Assert.Empty(Directory.GetFileSystemEntries(temp.GetPath("maps")));
    }

    private static NewMapResult Create(
        TempDirectory temp,
        string stage,
        Endianness byteOrder,
        bool removesObjects,
        bool removesEffects,
        bool removesLights,
        bool removesNavigation)
    {
        NewMapResult? result = null;
        SingleThreadPump.Run(async () => result = await Pump(NewMap.CreateAsync(
            new NewMapOptions(
                stage, temp.GetPath("maps"), "my_map", removesObjects, removesEffects, removesLights, removesNavigation),
            byteOrder)));
        return result!;
    }

    private static string WriteStage(TempDirectory temp, Endianness byteOrder)
    {
        Directory.CreateDirectory(temp.GetPath("maps"));
        var stage = temp.GetPath("stage/n001a");
        MapFixture.WriteStage(stage, Script, GeomFixtures.BuildWithMarkers(
            byteOrder,
            GeomFixtures.Marker(0xA00001, 2, new Vector3(1, 0, 0), GeomFixtures.Marker(0xA00006, 2, new Vector3(6, 0, 0))),
            GeomFixtures.Marker(0xA00002, 2, new Vector3(2, 0, 0)),
            GeomFixtures.Marker(0xA00003, 2, new Vector3(3, 0, 0)),
            GeomFixtures.Marker(0xA00004, 2, new Vector3(4, 0, 0)),
            GeomFixtures.Marker(0xA00005, 2, new Vector3(5, 0, 0))));
        File.WriteAllBytes(Path.Combine(stage, "stage.lt3"), Lights(byteOrder));
        File.WriteAllBytes(Path.Combine(stage, "stage.zon"), NavigationFixtures.Zon(byteOrder));
        File.WriteAllBytes(Path.Combine(stage, "stage.nv2"), NavigationFixtures.Nv2(byteOrder));
        File.WriteAllText(Path.Combine(stage, "data.cnf"), "stage.geom\nstage.zon\nstage.nv2\nscenerio.gcx\n");
        return stage;
    }

    private static byte[] Lights(Endianness byteOrder)
    {
        var file = new LitFile
        {
            Variant = LitVariant.Prefixed,
            BigEndian = byteOrder == Endianness.Big,
            Prefix = new byte[16],
            Direction = new Vector4(0, -1, 0, 0),
            Color = new LitColor(200, 180, 160, 128)
        };
        var group = new LitGroup { Type = 1 };
        group.Lights.Add(new LitPointLight { Range = 25, VariantExtra = new byte[16] });
        file.Groups.Add(group);
        return file.ToArray();
    }

    private static SortedDictionary<string, byte[]> Read(string folder) => new(
        Directory.GetFiles(folder).ToDictionary(path => Path.GetFileName(path), File.ReadAllBytes), StringComparer.Ordinal);
}

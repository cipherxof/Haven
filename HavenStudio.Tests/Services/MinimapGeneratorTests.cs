using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Txn;
using HavenStudio.Navigation;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using HavenStudio.Utils;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Services;

public sealed class MinimapGeneratorTests
{
    /// <summary>The picture has this many pixels in each direction, and a pixel is <see cref="Pixel"/> wide.</summary>
    private const int Size = 32;
    private const float Pixel = 400;
    private const ulong Player = GeoCollisionAttributes.Player;

    private static readonly MinimapPlane Plane = new(1 / (Size * Pixel), 0, 1 / (Size * Pixel), 0);
    private static readonly MinimapRange Everything = new(-100000, 100000);

    [Fact]
    public void Ground_is_faint_and_has_an_outline_that_is_stronger_on_the_main_floor()
    {
        var ground = Find([.. Floor(8, 8, 24, 24, 0)], At(10, 10, 0));

        var main = Paint(ground, isMain: true);
        Assert.Equal([0, 0, 255, 255, 26, 26], Row(main, 16)[4..10]);
        Assert.Equal([26, 26, 255, 255, 0, 0], Row(main, 16)[22..28]);
        var other = Paint(ground, isMain: false);
        Assert.Equal([0, 0, 0, 255, 26, 26], Row(other, 16)[4..10]);
    }

    [Fact]
    public void Walls_are_lines_and_low_things_have_a_weaker_one()
    {
        var ground = Find(
            [
                .. Floor(4, 4, 28, 28, 0),
                .. Wall(16, 4, 16, 20, 0, 3000),
                .. Box(8, 22, 12, 26, 1000),
                .. Box(20, 22, 24, 26, 4000)
            ],
            At(6, 6, 0));

        var picture = Paint(ground);
        Assert.Equal(1, Row(picture, 10)[13..20].Count(alpha => alpha == 255));
        // A player can look over the first box, but not over the second.
        Assert.Contains((byte)84, Row(picture, 24)[6..14]);
        Assert.DoesNotContain((byte)255, Row(picture, 24)[6..14]);
        Assert.Contains((byte)255, Row(picture, 24)[18..26]);
        Assert.Equal(0, Row(picture, 24)[22]);
    }

    [Fact]
    public void Things_that_do_not_stop_players_are_not_drawn()
    {
        var ground = Find([.. Floor(4, 4, 28, 28, 0), .. Wall(16, 4, 16, 28, 0, 3000, GeoCollisionAttributes.Bullet)], At(6, 6, 0));

        Assert.All(Row(Paint(ground), 16)[6..26], alpha => Assert.Equal(26, alpha));
    }

    [Fact]
    public void Roofs_are_found_but_do_not_belong_to_the_map()
    {
        var spawns = Enumerable.Range(0, 120).Select(index => At(6 + index % 12, 6 + index / 12, 0));
        var ground = Find([.. Floor(4, 4, 28, 28, 0), .. Floor(4, 4, 28, 28, 9000)], [.. spawns, At(9, 9, 9000)]);

        Assert.Equal(2, ground.Areas.Count);
        // One marker on a flat roof is an accident.
        Assert.Equal(0, Assert.Single(ground.Areas, area => area.IsPlayable).Lowest, 100f);
    }

    [Fact]
    public void Floors_above_each_other_are_separated_where_nobody_walks()
    {
        var ground = Find(
            [
                .. Floor(4, 4, 28, 28, 0),
                .. Floor(4, 4, 16, 28, 4000),
                .. Slope(16, 12, 28, 16, 4000, 0, Player | GeoCollisionAttributes.Stairway)
            ],
            At(6, 6, 0), At(6, 6, 4000));
        var areas = ground.Areas.Where(area => area.IsPlayable).ToArray();

        var floors = MinimapFloors.Suggest(ground, areas, 2);

        Assert.Equal(2, floors.Count);
        Assert.Equal(floors[0].To, floors[1].From);
        Assert.InRange(floors[0].To, 250, 4000);
        var upper = Paint(ground, floors[1]);
        Assert.Equal(65, Row(upper, 22)[10]);
        Assert.Equal(0, Row(upper, 22)[24]);
        Assert.Equal(26, Row(Paint(ground, floors[0]), 22)[24]);
        // A map with one floor leaves the other pictures empty.
        var three = MinimapFloors.Suggest(Find([.. Floor(4, 4, 28, 28, 0)], At(6, 6, 0)), areas, 3);
        Assert.Equal(3, three.Count);
    }

    [Fact]
    public void Stairs_are_hatched_across_the_way_up()
    {
        var ground = Find([.. Slope(4, 10, 28, 20, 0, 6000, Player | GeoCollisionAttributes.Stairway)], At(6, 15, 500));

        var picture = Paint(ground);

        // Every third pixel along the way, and the same in every row.
        Assert.Equal(Row(picture, 13)[8..24].Select(alpha => alpha == 255), Row(picture, 16)[8..24].Select(alpha => alpha == 255));
        Assert.Equal([9, 12, 15, 18, 21], Enumerable.Range(8, 16).Where(x => Row(picture, 14)[x] == 255));
    }

    [Theory]
    [InlineData("map_n005a_1F_alp", 1)]
    [InlineData("map_n005a_B1F_alp", -1)]
    [InlineData("map_n013a_2F2_alp", 2)]
    [InlineData("map_n014a_alp", 1)]
    public void The_name_of_a_picture_says_the_floor(string name, int storey) => Assert.Equal(storey, MinimapFloors.GetStorey(name));

    [Fact]
    public void Pictures_keep_their_exact_strengths_as_a_texture()
    {
        var alpha = new byte[Size * Size];
        for (var pixel = 0; pixel < alpha.Length; pixel++)
        {
            alpha[pixel] = (pixel / 5 % 4) switch { 0 => 0, 1 => 26, 2 => 65, _ => 255 };
        }

        var texture = Dxt5Encoder.EncodeWhite(Size, Size, alpha);

        var rgba = DxtDecoder.DecodeToRgba(Size, Size, "DXT5", texture.MainData);
        Assert.Equal(alpha, Enumerable.Range(0, alpha.Length).Select(pixel => rgba[pixel * 4 + 3]));
        Assert.All(Enumerable.Range(0, alpha.Length), pixel => Assert.Equal(255, rgba[pixel * 4]));
        // 16, 8, 4, 2 and 1 pixels, of which the last three need a whole block.
        Assert.Equal((6, (16 + 4 + 1 + 1 + 1) * 16), (texture.MipMapCount, texture.MipData.Length));
    }

    [Fact]
    public void The_scale_of_an_unknown_map_describes_the_same_place()
    {
        var plane = MinimapSpawns.GetPlane([], new MinimapProjection(0.078, 0.080, 5500, -1200, 8192, 8192));

        var projection = MinimapProjection.From(plane, 1);

        Assert.Equal(new MinimapProjection(0.078, 0.080, 5500, -1200, 8192, 8192), projection);
    }

    [Fact]
    public void A_map_with_the_pictures_of_another_one_gets_a_scale_of_its_own() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "n999a", ("online_map.txn", WriteList("n006a")), ("cache.dld", WriteTextures())));
        var away = new Vector3(500000, 0, -300000);
        var collision = Floor(4, 4, 28, 28, 0).Select(triangle => triangle with
        {
            X0 = triangle.X0 + away.X, X1 = triangle.X1 + away.X, X2 = triangle.X2 + away.X,
            Z0 = triangle.Z0 + away.Z, Z1 = triangle.Z1 + away.Z, Z2 = triangle.Z2 + away.Z
        }).ToArray();
        GeoEffect[] effects =
        [
            GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_01"), 2, away),
            GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_02"), 2, away + new Vector3(Size * Pixel, 0, Size * Pixel)),
            GeomFixtures.Marker(Hash("START"), 2, away, GeomFixtures.Marker(1, 2, away + At(6, 6, 0)))
        ];
        using var generator = new MinimapGeneratorViewModel(stage, collision, effects, _ => Task.CompletedTask);

        await generator.LoadAsync();

        Assert.False(generator.IsScaleKnown);
        Assert.Equal(-500000 - Size * Pixel / 2, generator.OffsetX, 1.0);
        Assert.False(generator.HasMessage);
        Assert.True(generator.CanApply);
    });

    [Fact]
    public void The_generator_replaces_the_pictures_of_the_stage() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        DictionaryFile.Lookup[Hash("map_test_1F_alp")] = "map_test_1F_alp";
        DictionaryFile.Lookup[Hash("map_test_2F_alp")] = "map_test_2F_alp";
        var stage = await OpenAsync(WriteStage(temp, "n999a",
            ("online_map.txn", WriteList("test")),
            ("cache.dld", WriteTextures()),
            ("other.dld", TextureData(".dld", ("wall", 0, DldPriority.Main, 1)))));
        var before = stage.ReadAllBytes(PathOf(stage, "cache.dld"));
        NavTriangle[] collision = [.. Floor(4, 4, 28, 28, 0), .. Floor(4, 4, 12, 28, 4000), .. Floor(16, 4, 28, 16, 9000)];
        GeoEffect[] effects =
        [
            GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_01"), 2, Vector3.Zero),
            GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_02"), 2, new Vector3(Size * Pixel, 0, Size * Pixel)),
            GeomFixtures.Marker(Hash("START"), 2, Vector3.Zero, [.. Enumerable.Range(0, 5).SelectMany(index => new[]
            {
                GeomFixtures.Marker(1, 2, At(6 + index, 6, 0)), GeomFixtures.Marker(2, 2, At(6 + index, 8, 4000))
            })])
        ];
        IReadOnlyList<WorkspaceChange> applied = [];
        using var generator = new MinimapGeneratorViewModel(stage, collision, effects, changes =>
        {
            applied = changes;
            stage.Edit(changes);
            return Task.CompletedTask;
        });

        await generator.LoadAsync();
        await generator.Work;

        Assert.False(generator.IsScaleKnown);
        Assert.Equal([1, 2], generator.Floors.Select(floor => floor.Storey));
        Assert.Equal(generator.Floors[0].To, generator.Floors[1].From);
        Assert.NotNull(generator.Picture);

        // A roof can be added with a click, and left out again.
        generator.SelectedFloor = generator.Floors[1];
        generator.Floors[1].To = 9500;
        await generator.Work;
        var plain = generator.Picture!.Rgba;
        generator.ToggleArea(22.5 / Size, 9.5 / Size);
        await generator.Work;
        Assert.NotEqual(plain, generator.Picture!.Rgba);
        generator.ToggleArea(22.5 / Size, 9.5 / Size);
        await generator.Work;
        Assert.Equal(plain, generator.Picture!.Rgba);

        generator.Floors[0].IsWritten = false;
        await generator.ApplyAsync();

        Assert.DoesNotContain(applied, change => change.Path.FileName == "other.dld");
        var written = MinimapService.Load(stage);
        Assert.All(Alpha(written, "1F"), alpha => Assert.Equal(7, alpha));
        Assert.Equal(65, Alpha(written, "2F")[16 * Size + 8]);
        Assert.Equal(0, Alpha(written, "2F")[16 * Size + 20]);
        stage.Edit([new WorkspaceChange(PathOf(stage, "cache.dld"), before)]);
        Assert.All(Alpha(MinimapService.Load(stage), "2F"), alpha => Assert.Equal(7, alpha));
    });

    [Fact]
    public void A_stage_without_a_minimap_says_so() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "n999a", ("a.txt", [1])));
        using var generator = new MinimapGeneratorViewModel(stage, [], [], _ => Task.CompletedTask);

        await generator.LoadAsync();

        Assert.False(generator.IsBusy || generator.CanApply);
        Assert.Contains("online_map.txn", generator.Message);
    });

    private static byte[] Alpha(IReadOnlyList<MinimapService.MinimapTexture> pictures, string floor) => pictures
        .Single(picture => picture.Label.Contains(floor)).Rgba
        .Where((_, index) => index % 4 == 3)
        .ToArray();

    private static WorkspacePath PathOf(WorkspaceCatalog stage, string name) =>
        stage.Snapshot!.Files.Single(file => file.Name == name).Path;

    private static byte[] WriteList(string stage)
    {
        var list = new TxnFile();
        foreach (var name in new[] { $"map_{stage}_1F_alp", $"map_{stage}_2F_alp" })
        {
            var info = new TxnInfo(Hash(name), Hash("online_map"), Size, Size, 0, 0, 0, 1, 1, 0, 0);
            list.Images.Add(new TxnImage(Size, Size, 11, 1, 0, 0));
            list.ImageInfo.Add(info);
            list.IndexLookup[info] = list.Images.Count - 1;
        }
        using var stream = new MemoryStream();
        list.Save(stream, Endianness.Big);
        return stream.ToArray();
    }

    private static byte[] WriteTextures()
    {
        var data = new DldFile();
        var texture = Dxt5Encoder.EncodeWhite(Size, Size, Enumerable.Repeat((byte)7, Size * Size).ToArray());
        foreach (var image in new uint[] { 0, 1 })
        {
            data.Textures.Add(new DldTexture(
                2, DldPriority.Main, Hash("online_map"), 0, (uint)texture.MainData.Length, 1, image, texture.MainData));
        }
        using var stream = new MemoryStream();
        data.Save(stream, Endianness.Big);
        return stream.ToArray();
    }

    private static MinimapGround Find(NavTriangle[] collision, params Vector3[] spawns) =>
        MinimapGround.Find(collision, spawns, Plane, Size, Size);

    private static byte[] Paint(MinimapGround ground, bool isMain = true) => Paint(ground, Everything, isMain);

    private static byte[] Paint(MinimapGround ground, MinimapRange range, bool isMain = true) =>
        MinimapPainter.Paint(ground, ground.Areas.Where(area => area.IsPlayable), range, 0, isMain);

    private static byte[] Row(byte[] picture, int row) => picture[(row * Size)..((row + 1) * Size)];

    /// <summary>A place in pixels of the picture.</summary>
    private static Vector3 At(float x, float z, float height) => new((x + 0.5f) * Pixel, height, (z + 0.5f) * Pixel);

    private static NavTriangle[] Floor(float left, float top, float right, float bottom, float height, ulong attribute = Player) =>
        Slope(left, top, right, bottom, height, height, attribute);

    private static NavTriangle[] Slope(
        float left, float top, float right, float bottom, float from, float to, ulong attribute) => Quad(
        new Vector3(left * Pixel, from, top * Pixel), new Vector3(right * Pixel, to, top * Pixel),
        new Vector3(right * Pixel, to, bottom * Pixel), new Vector3(left * Pixel, from, bottom * Pixel), attribute);

    private static NavTriangle[] Wall(
        float x0, float z0, float x1, float z1, float from, float to, ulong attribute = Player) => Quad(
        new Vector3(x0 * Pixel, from, z0 * Pixel), new Vector3(x1 * Pixel, from, z1 * Pixel),
        new Vector3(x1 * Pixel, to, z1 * Pixel), new Vector3(x0 * Pixel, to, z0 * Pixel), attribute);

    private static NavTriangle[] Box(float left, float top, float right, float bottom, float height) =>
    [
        .. Floor(left, top, right, bottom, height), .. Wall(left, top, right, top, 0, height), .. Wall(right, top, right, bottom, 0, height),
        .. Wall(right, bottom, left, bottom, 0, height), .. Wall(left, bottom, left, top, 0, height)
    ];

    private static NavTriangle[] Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, ulong attribute) =>
    [
        new(a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z, attribute), new(a.X, a.Y, a.Z, c.X, c.Y, c.Z, d.X, d.Y, d.Z, attribute)
    ];
}

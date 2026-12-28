using HavenStudio.Formats.Mdn;
using HavenStudio.Rendering;

namespace HavenStudio.Tests.Rendering;

public sealed class ModelPictureTests
{
    private const int Size = 64;

    [Fact]
    public void A_model_is_drawn_with_its_texture_on_a_transparent_background()
    {
        // One red DXT1 block.
        var red = new ResolvedTexture(4, 4, 9, [0x00, 0xF8, 0x00, 0xF8, 0, 0, 0, 0]);
        var picture = ModelPicture.Create(Square(), new Dictionary<uint, ResolvedTexture> { [0x77] = red })!;
        Assert.Equal(2, picture.TriangleCount);

        var pixels = picture.Draw(0, Size, Size, samples: 2);

        var (blue, green, redness, alpha) = Pixel(pixels, Size / 2, Size / 2);
        Assert.Equal(255, alpha);
        Assert.True(redness > 100);
        Assert.Equal((0, 0), (blue, green));
        Assert.Equal((0, 0, 0, 0), Pixel(pixels, 0, 0));
    }

    [Fact]
    public void Turning_a_model_changes_the_picture_and_missing_textures_are_gray()
    {
        var picture = ModelPicture.Create(Square(), new Dictionary<uint, ResolvedTexture>())!;
        var front = Coverage(picture.Draw(0, Size, Size));
        var side = Coverage(picture.Draw(MathF.PI / 2, Size, Size));

        Assert.True(front > 1000, $"{front} pixels");
        Assert.True(side < front / 10, $"{side} pixels");
        var (blue, _, red, _) = Pixel(picture.Draw(0, Size, Size), Size / 2, Size / 2);
        Assert.InRange(red, blue - 12, blue + 12);
    }

    [Fact]
    public void Of_several_objects_far_apart_the_largest_is_shown()
    {
        var model = Square();
        var positions = model.VertexBuffers[0].GetElementByType(MdnVertexBuffer.TypePositions).GetFloatData();
        positions.AddRange([90_000, 0, 0, 90_100, 0, 0, 90_100, 100, 0]);
        model.FaceBuffers[0].Indices.AddRange([4, 5, 6]);
        model.Faces[0].Count = 9;
        model.VertexIndices[0].VertexCount = 7;

        var picture = ModelPicture.Create(model, new Dictionary<uint, ResolvedTexture>())!;

        Assert.Equal(2, picture.TriangleCount);
        Assert.True(Coverage(picture.Draw(0, Size, Size)) > 1000);
        // The size and polygons are those of everything that the model puts on the map.
        Assert.Equal(3, picture.Facts.Polygons);
        Assert.InRange(picture.Facts.Size.X, 90_000, 90_200);
    }

    [Theory]
    [InlineData(1000, 1500, 1000, 60, "1 × 1.5 × 1 m", "60")]
    [InlineData(500, 375, 0, 12, "50 × 38 × 0 cm", "12")]
    [InlineData(120_400, 9_960, 21_000, 56_961, "120 × 10 × 21 m", "57k")]
    public void The_size_and_polygons_of_a_model_are_short_and_survive_being_stored(
        float width, float height, float depth, int polygons, string size, string count)
    {
        var facts = new ModelFacts(new OpenTK.Mathematics.Vector3(width, height, depth), polygons);

        Assert.Equal((size, count), (facts.SizeText, facts.PolygonsText));
        Assert.Equal(facts, ModelFacts.Parse(facts.Serialize()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1 2 3")]
    [InlineData("1 2 x 4")]
    [InlineData("1 2 3 -4")]
    public void A_damaged_size_is_not_used(string text) => Assert.Null(ModelFacts.Parse(text));

    [Fact]
    public void A_document_without_a_mesh_has_no_picture() =>
        Assert.Null(ModelPicture.Create(new Mdn(), new Dictionary<uint, ResolvedTexture>()));

    /// <param name="coordinates">The set that this kind of cloth uses for its pattern.</param>
    [Theory]
    [InlineData(0x1013, MdnVertexBuffer.TypeTextureCoords3)]
    [InlineData(0x1014, MdnVertexBuffer.TypeTextureCoords2)]
    public void Clothes_have_the_pattern_of_their_color_where_the_mask_lets_it_through(int flag, int coordinates)
    {
        var (white, black) = (Blocks(0xFFFF), Blocks(0x0000));
        // Only the left half of the pattern is red.
        var pattern = Blocks(0xF800, 0x001F);
        var model = Square();
        for (var type = MdnVertexBuffer.TypeTextureCoords0; type <= MdnVertexBuffer.TypeTextureCoords3; type++)
        {
            AddCoordinates(model, type, type == coordinates ? 0.25f : 0.75f);
        }
        model.Textures.AddRange([new MdnTexture { NameHash = 0x88 }, new MdnTexture { NameHash = 0x99 }]);
        model.Materials[0] = new MdnMaterial
        {
            Flag = flag, DiffuseIndex = 0, UnknownR = BitConverter.HalfToInt16Bits((Half)1),
            SpecularIndex = 1, FilterIndex = flag == 0x1014 ? 2 : 1, AmbientIndex = 2
        };

        Assert.True(IsRed(mask: white));
        Assert.False(IsRed(mask: black));

        bool IsRed(ResolvedTexture mask)
        {
            var textures = new Dictionary<uint, ResolvedTexture> { [0x77] = white, [0x88] = pattern, [0x99] = mask };
            var (blue, green, redness, _) = Pixel(ModelPicture.Create(model, textures)!.Draw(0, Size, Size), Size / 2, Size / 2);
            Assert.True(redness > 100);
            return blue < 20 && green < 20;
        }
    }

    [Fact]
    public void Small_textures_are_smooth()
    {
        var model = Square();
        AddCoordinates(model, MdnVertexBuffer.TypeTextureCoords0, 0, 1);
        var picture = ModelPicture.Create(model, new Dictionary<uint, ResolvedTexture> { [0x77] = Blocks(0x0000, 0xFFFF) })!;

        var pixels = picture.Draw(0, Size, Size);

        var shades = Enumerable.Range(0, Size).Select(x => Pixel(pixels, x, Size / 2)).Where(pixel => pixel.Alpha == 255)
            .Select(pixel => pixel.Red).Distinct().Count();
        Assert.True(shades > 5, $"{shades} shades");
    }

    [Fact]
    public void The_bright_part_of_a_dark_model_does_not_turn_white()
    {
        const ushort dark = 0x1082, bright = 0x9CF3;
        var model = Square();
        AddCoordinates(model, MdnVertexBuffer.TypeTextureCoords0, 0, 1);
        var texture = Blocks(dark, dark, dark, dark, dark, dark, dark, bright);

        var pixels = ModelPicture.Create(model, new Dictionary<uint, ResolvedTexture> { [0x77] = texture })!.Draw(0, Size, Size);

        var brightest = Enumerable.Range(0, Size).Max(x => Pixel(pixels, x, Size / 2).Red);
        Assert.InRange(brightest, 150, 240);
    }

    [Fact]
    public void Large_pictures_have_no_gaps()
    {
        // These are drawn in parts.
        const int large = 500;
        var pixels = ModelPicture.Create(Square(), new Dictionary<uint, ResolvedTexture>())!.Draw(0, large, large);

        var rows = Enumerable.Range(0, large)
            .Select(y => string.Concat(Enumerable.Range(0, large).Select(x => pixels[(y * large + x) * 4 + 3] == 0 ? ' ' : '#')).Trim())
            .SkipWhile(row => row.Length == 0).Reverse().SkipWhile(row => row.Length == 0).ToArray();

        Assert.True(rows.Length > 300, $"{rows.Length} rows");
        Assert.All(rows, row => Assert.Equal(new string('#', rows[0].Length), row));
    }

    /// <summary>Lets every vertex use the same place of a texture, or spreads it over the square.</summary>
    private static void AddCoordinates(Mdn model, int type, float left, float? right = null)
    {
        var element = model.VertexBuffers[0].GetElementByType(type);
        element.Format = MdnVertexBuffer.FormatFloat;
        element.GetFloatData().AddRange([left, 0.5f, right ?? left, 0.5f, right ?? left, 0.5f, left, 0.5f]);
        model.VertexBuffers[0].Elements.Add(element);
    }

    /// <summary>A DXT1 texture of blocks beside each other, with one color each.</summary>
    private static ResolvedTexture Blocks(params ushort[] colors) => new(
        (ushort)(4 * colors.Length), 4, 9,
        colors.SelectMany(color => new byte[] { (byte)color, (byte)(color >> 8), (byte)color, (byte)(color >> 8), 0, 0, 0, 0 }).ToArray());

    private static int Coverage(byte[] pixels) => pixels.Where((_, index) => index % 4 == 3).Count(alpha => alpha > 0);

    private static (int Blue, int Green, int Red, int Alpha) Pixel(byte[] pixels, int x, int y)
    {
        var start = (y * Size + x) * 4;
        return (pixels[start], pixels[start + 1], pixels[start + 2], pixels[start + 3]);
    }

    private static Mdn Square() =>
        TestSupport.GameFixtures.Square(textureHash: 0x77);
}

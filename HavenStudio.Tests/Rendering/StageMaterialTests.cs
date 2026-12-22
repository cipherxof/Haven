using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using HavenStudio.Formats.Mdn;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

public sealed class StageMaterialTests
{
    private const ushort Dxt1 = 9;
    private const ushort Dxt5 = 11;

    [Fact]
    public void Surface_with_a_layer_and_a_reflection_finds_its_textures_in_the_order_of_the_game()
    {
        var material = Build(0x110003, cubeAt: 4);

        Assert.Equal(StageShader.Surface, material.Shader);
        Assert.True(material.IsOpaque);
        Assert.Equal(StageLayerMode.Cover, material.Layer);
        AssertTexture(material, StageTextureSlot.Base, 0, coordinates: 0);
        AssertTexture(material, StageTextureSlot.Normal, 1, coordinates: 1);
        AssertTexture(material, StageTextureSlot.Specular, 2, coordinates: 2);
        AssertTexture(material, StageTextureSlot.Layer, 3, coordinates: 3);
        AssertTexture(material, StageTextureSlot.Reflection, 4, coordinates: 0);
        Assert.Null(material[StageTextureSlot.DetailNormal]);
        Assert.Equal(new Vector4(5, 6, 7, 8), material.SpecularColor);
    }

    [Fact]
    public void Surface_without_a_reflection_keeps_the_small_normal_map_in_its_second_value()
    {
        var material = Build(0x12000C);

        Assert.False(material.IsOpaque);
        Assert.Equal(StageLayerMode.Multiply, material.Layer);
        AssertTexture(material, StageTextureSlot.Layer, 2, coordinates: 2);
        AssertTexture(material, StageTextureSlot.DetailNormal, 3, coordinates: 1);
        Assert.Equal(new Vector4(1, 2, 3, 4), material.Color);
        Assert.Equal(new Vector4(5, 6, 7, 8), material.Detail);
        Assert.Equal(Vector4.Zero, material.SpecularColor);
    }

    [Fact]
    public void Surface_with_two_layers_has_its_reflection_before_its_specular_map()
    {
        var material = Build(0x11000D, cubeAt: 4);

        AssertTexture(material, StageTextureSlot.Layer, 2, coordinates: 2);
        AssertTexture(material, StageTextureSlot.SecondLayer, 3, coordinates: 3);
        AssertTexture(material, StageTextureSlot.Reflection, 4, coordinates: 0);
        AssertTexture(material, StageTextureSlot.Specular, 5, coordinates: 0);
    }

    [Fact]
    public void Faces_of_type_zero_are_not_drawn() => Assert.Equal(StageShader.Hidden, Build(0).Shader);

    [Theory]
    [InlineData(0x110002, 3, 4)]
    [InlineData(0x11000A, 5, 4)]
    public void Place_of_the_small_normal_map_depends_on_the_type(int type, int detail, int cube)
    {
        var material = Build(type, cubeAt: cube);

        AssertTexture(material, StageTextureSlot.DetailNormal, detail, coordinates: 1);
        AssertTexture(material, StageTextureSlot.Reflection, cube, coordinates: 0);
        Assert.Equal(new Vector4(9, 10, 11, 12), material.Detail);
    }

    [Theory]
    [InlineData(0x100030, StageShader.Plain)]
    [InlineData(0x100010, StageShader.Stain)]
    [InlineData(0x100064, StageShader.Sky)]
    [InlineData(0xE1, StageShader.Lamp)]
    [InlineData(0x1, StageShader.Object)]
    [InlineData(0x1000001, StageShader.Object)]
    public void Type_of_a_material_chooses_the_shader(int type, StageShader expected)
    {
        Assert.Equal(expected, Build(type).Shader);
    }

    [Theory]
    [InlineData(0x61)]
    [InlineData(0x1052)]
    [InlineData(0x1061)]
    public void Shine_of_car_paint_is_not_taken_for_its_color(int type)
    {
        var material = Build(type);

        Assert.Equal(StageShader.Object, material.Shader);
        Assert.Equal(Vector4.One, material.Color);
        Assert.Equal(new Vector4(1, 2, 3, 4), Build(0x1001).Color);
    }

    [Fact]
    public void Models_get_the_material_of_their_group()
    {
        var materials = new[] { new StageMaterial(), new StageMaterial { IsOpaque = true } };
        var models = new[] { new Model3D { MaterialIndex = 1 }, new Model3D { MaterialIndex = -1 } };

        StageMaterialBuilder.Apply(materials, models);

        Assert.Same(materials[1], models[0].StageMaterial);
        Assert.Null(models[1].StageMaterial);
    }

    [Fact]
    public void Sizes_of_a_texture_can_be_spread_over_several_records()
    {
        // 16 x 8 has 8 blocks. The next sizes have 2, then always one.
        ReadOnlyMemory<byte>[] records = [new byte[64], new byte[16 + 8 + 8 + 8]];

        var sizes = StageTextureBuilder.SplitSizes(16, 8, Dxt1, records, out var width, out var height);

        Assert.Equal((16, 8), (width, height));
        Assert.Equal([64, 16, 8, 8, 8], sizes.Select(size => size.Length));
    }

    [Fact]
    public void Texture_without_its_largest_size_starts_with_the_next_one()
    {
        ReadOnlyMemory<byte>[] records = [new byte[64 + 16 + 16 + 16]];

        var sizes = StageTextureBuilder.SplitSizes(16, 16, Dxt5, records, out var width, out var height);

        Assert.Equal((8, 8), (width, height));
        Assert.Equal([64, 16, 16, 16], sizes.Select(size => size.Length));
    }

    [Fact]
    public void Texture_with_an_unknown_format_has_no_sizes()
    {
        Assert.Empty(StageTextureBuilder.SplitSizes(16, 16, 1, [new byte[4096]], out _, out _));
    }

    private static StageMaterial Build(int type, int cubeAt = -1)
    {
        var document = new Mdn();
        for (var index = 0; index < 8; index++)
        {
            document.Textures.Add(new MdnTexture { NameHash = 100 + index });
        }
        document.Materials.Add(new MdnMaterial
        {
            Flag = type,
            TextureCount = 8,
            NormalIndex = 1,
            SpecularIndex = 2,
            FilterIndex = 3,
            AmbientIndex = 4,
            SpecGradientIndex = 5,
            WrinkleIndex = 6,
            UnknownIndex = 7,
            DiffuseR = Half(1),
            DiffuseG = Half(2),
            DiffuseB = Half(3),
            DiffuseA = Half(4),
            SpecularR = Half(5),
            SpecularG = Half(6),
            SpecularB = Half(7),
            SpecularA = Half(8),
            UnknownR = Half(9),
            UnknownG = Half(10),
            UnknownB = Half(11),
            UnknownA = Half(12)
        });
        return StageMaterialBuilder.Build(document, hash => Texture((int)hash - 100, isCube: hash - 100 == cubeAt))[0];

        static short Half(float value) => BitConverter.HalfToInt16Bits((System.Half)value);
    }

    /// <summary>The width says which texture it is.</summary>
    private static StageTexture Texture(int index, bool isCube) => new()
    {
        Width = index + 1,
        Height = 1,
        FourCc = Dxt1,
        Faces = Enumerable.Repeat(new ReadOnlyMemory<byte>[] { new byte[8] }, isCube ? 6 : 1).ToArray()
    };

    private static void AssertTexture(StageMaterial material, StageTextureSlot slot, int index, int coordinates)
    {
        var use = material[slot];
        Assert.NotNull(use);
        Assert.Equal(index + 1, use.Texture.Width);
        Assert.Equal(coordinates, use.CoordinateSet);
    }
}

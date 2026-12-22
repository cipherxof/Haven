using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using HavenStudio.Formats.Mdn;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>
/// Reads the materials of a model as the game does. The type of a material says which shader it uses, and what its
/// textures and values are.
/// </summary>
public static class StageMaterialBuilder
{
    private const int TypeMask = 0xFFFFFF;

    public static IReadOnlyList<StageMaterial> Build(Mdn document, Func<uint, StageTexture?> findTexture)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(findTexture);
        return document.Materials.Select(material => Build(document, material, findTexture)).ToArray();
    }

    public static void Apply(IReadOnlyList<StageMaterial> materials, IEnumerable<Model3D> models)
    {
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(models);
        foreach (var model in models)
        {
            model.StageMaterial = model.MaterialIndex >= 0 && model.MaterialIndex < materials.Count
                ? materials[model.MaterialIndex]
                : null;
        }
    }

    private static StageMaterial Build(Mdn document, MdnMaterial source, Func<uint, StageTexture?> findTexture)
    {
        var values = new[]
        {
            ReadValues(source.DiffuseR, source.DiffuseG, source.DiffuseB, source.DiffuseA),
            ReadValues(source.SpecularR, source.SpecularG, source.SpecularB, source.SpecularA),
            ReadValues(source.UnknownR, source.UnknownG, source.UnknownB, source.UnknownA)
        };
        var layout = GetLayout(source.Flag & TypeMask);
        var material = new StageMaterial
        {
            Shader = layout.Shader,
            IsOpaque = layout.IsOpaque,
            Layer = layout.Layer,
            ReflectsThroughLayer = layout.ReflectsThroughLayer,
            Color = layout.HasColor ? values[0] : Vector4.One,
            SpecularColor = layout.SpecularValue < 0 ? Vector4.Zero : values[layout.SpecularValue],
            AmbientColor = layout.AmbientValue < 0 ? Vector4.One : values[layout.AmbientValue],
            Detail = layout.DetailValue < 0 ? Vector4.Zero : values[layout.DetailValue],
            Glow = layout.HasGlow ? values[1].X : 0
        };
        for (var index = 0; index < layout.Textures.Length && index < source.TextureCount; index++)
        {
            var (slot, coordinates) = layout.Textures[index];
            var texture = GetTextureIndex(source, index);
            if (texture >= 0 && texture < document.Textures.Count &&
                findTexture(unchecked((uint)document.Textures[texture].NameHash)) is { } found &&
                found.IsCube == (slot == StageTextureSlot.Reflection))
            {
                material[slot] = new StageTextureUse(found, coordinates);
            }
        }
        return material;
    }

    private static int GetTextureIndex(MdnMaterial material, int index) => index switch
    {
        0 => material.DiffuseIndex,
        1 => material.NormalIndex,
        2 => material.SpecularIndex,
        3 => material.FilterIndex,
        4 => material.AmbientIndex,
        5 => material.SpecGradientIndex,
        6 => material.WrinkleIndex,
        _ => material.UnknownIndex
    };

    private static Vector4 ReadValues(short x, short y, short z, short w) => new(Read(x), Read(y), Read(z), Read(w));

    private static float Read(short value) => (float)BitConverter.Int16BitsToHalf(value);

    private static Layout GetLayout(int type) => type switch
    {
        0 => new(StageShader.Hidden),
        0x100030 or 0x100031 => new(StageShader.Plain)
        {
            IsOpaque = type == 0x100030,
            Layer = type == 0x100031 ? StageLayerMode.Cover : StageLayerMode.None,
            Textures = [(StageTextureSlot.Base, 0), (StageTextureSlot.Layer, 1)]
        },
        0x100010 => new(StageShader.Stain) { HasGlow = true, Textures = [(StageTextureSlot.Base, 0)] },
        0x100060 or 0x100064 or 0x100067 => new(StageShader.Sky)
        {
            HasGlow = true,
            Layer = StageLayerMode.Cover,
            Textures = [(StageTextureSlot.Base, 0), (StageTextureSlot.Layer, 1), (StageTextureSlot.SecondLayer, 2)]
        },
        0xE1 => new(StageShader.Lamp) { HasGlow = true, Textures = [(StageTextureSlot.Base, 0)] },
        0x100050 => new(StageShader.Object)
        {
            AmbientValue = 1,
            SpecularValue = 2,
            Textures = [(StageTextureSlot.Base, 0), (StageTextureSlot.Normal, 0), (StageTextureSlot.Reflection, 0)]
        },
        // The paint of cars and other varnish. The first value says how it shines and is no color.
        (>= 0x50 and < 0x70) or (>= 0x1050 and < 0x1070) => new(StageShader.Object)
        {
            HasColor = false,
            Textures = [(StageTextureSlot.Base, 0), (StageTextureSlot.Normal, 0), (StageTextureSlot.Specular, 0)]
        },
        0xE0 or 0x10E0 => new(StageShader.Object) { AmbientValue = 1, Textures = [(StageTextureSlot.Base, 0)] },
        >= 0x100000 and < 0x140000 => GetSurface(type),
        _ => new(StageShader.Object)
        {
            SpecularValue = 1,
            Textures = [(StageTextureSlot.Base, 0), (StageTextureSlot.Normal, 0), (StageTextureSlot.Specular, 0)]
        }
    };

    private static Layout GetSurface(int type)
    {
        var family = type >> 16;
        var kind = type & 0xFFFF;
        var hasSpecular = family is 0x10 or 0x11;
        var layer = kind switch
        {
            0x003 or 0x00A or 0x00D or 0x101 => StageLayerMode.Cover,
            0x004 => StageLayerMode.Add,
            0x005 or 0x00C or 0x103 => StageLayerMode.Multiply,
            _ => StageLayerMode.None
        };
        var hasDetail = kind is 0x002 or 0x00A or 0x00C or 0x101 or 0x103;
        List<(StageTextureSlot, int)> textures = [(StageTextureSlot.Base, 0), (StageTextureSlot.Normal, 1)];
        if (hasSpecular && kind == 0x00D)
        {
            textures.AddRange(
            [
                (StageTextureSlot.Layer, 2),
                (StageTextureSlot.SecondLayer, 3),
                (StageTextureSlot.Reflection, 0),
                (StageTextureSlot.Specular, 0)
            ]);
        }
        else if (hasSpecular)
        {
            textures.Add((StageTextureSlot.Specular, 2));
            if (layer != StageLayerMode.None)
            {
                textures.Add((StageTextureSlot.Layer, 3));
            }
            if (kind == 0x002)
            {
                textures.Add((StageTextureSlot.DetailNormal, 1));
            }
            textures.Add((StageTextureSlot.Reflection, 0));
            if (hasDetail && kind != 0x002)
            {
                textures.Add((StageTextureSlot.DetailNormal, 1));
            }
        }
        else
        {
            if (layer != StageLayerMode.None)
            {
                textures.Add((StageTextureSlot.Layer, 2));
            }
            if (kind == 0x00D)
            {
                textures.Add((StageTextureSlot.SecondLayer, 3));
            }
            if (hasDetail)
            {
                textures.Add((StageTextureSlot.DetailNormal, 1));
            }
        }

        return new Layout(StageShader.Surface)
        {
            IsOpaque = family is 0x11 or 0x13,
            Layer = layer,
            ReflectsThroughLayer = kind is 0x101 or 0x103,
            SpecularValue = hasSpecular ? 1 : -1,
            DetailValue = !hasDetail ? -1 : hasSpecular ? 2 : 1,
            Textures = textures.ToArray()
        };
    }

    /// <summary>What a type of material has, with the texture coordinates that every texture uses.</summary>
    private sealed record Layout(StageShader Shader)
    {
        public bool IsOpaque { get; init; }
        public bool HasColor { get; init; } = true;
        public StageLayerMode Layer { get; init; }
        public bool ReflectsThroughLayer { get; init; }
        public int AmbientValue { get; init; } = -1;
        public int SpecularValue { get; init; } = -1;
        public int DetailValue { get; init; } = -1;
        public bool HasGlow { get; init; }
        public (StageTextureSlot Slot, int Coordinates)[] Textures { get; init; } = [];
    }
}

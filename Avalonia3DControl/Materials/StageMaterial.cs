using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace Avalonia3DControl.Materials
{
    /// <summary>Which of the game's shaders a material uses.</summary>
    public enum StageShader
    {
        /// <summary>Stage surfaces: baked light with a normal map, and the sun.</summary>
        Surface,

        /// <summary>Surfaces without a normal map, such as leaves.</summary>
        Plain,

        /// <summary>Stains and shadows on surfaces, which have only the color of their vertices.</summary>
        Stain,

        Sky,
        Lamp,

        /// <summary>Everything that the game lights like a character: objects and window glass.</summary>
        Object,

        /// <summary>Faces that are not drawn. They can still throw a shadow.</summary>
        Hidden
    }

    /// <summary>How the second picture of a surface lies on the first.</summary>
    public enum StageLayerMode
    {
        None,
        Cover,
        Add,
        Multiply
    }

    /// <summary>Where a shader reads a texture.</summary>
    public enum StageTextureSlot
    {
        Base,
        Normal,
        Specular,
        Layer,
        SecondLayer,
        DetailNormal,
        Reflection
    }

    /// <summary>A texture as it is in the files of a stage. Materials share it.</summary>
    public sealed class StageTexture
    {
        public required int Width { get; init; }
        public required int Height { get; init; }

        /// <summary>9 is DXT1, 10 is DXT3 and 11 is DXT5.</summary>
        public required ushort FourCc { get; init; }

        /// <summary>One picture, or the six sides of a cube. Each has its sizes, the largest first.</summary>
        public required IReadOnlyList<ReadOnlyMemory<byte>[]> Faces { get; init; }

        public bool IsCube => Faces.Count == 6;
        public bool Repeats { get; init; } = true;

        /// <summary>The part of the picture that belongs to the texture: scale, then offset.</summary>
        public Vector4 Area { get; init; } = new(1, 1, 0, 0);
    }

    public sealed record StageTextureUse(StageTexture Texture, int CoordinateSet);

    public sealed class StageMaterial
    {
        public static readonly int SlotCount = Enum.GetValues<StageTextureSlot>().Length;

        public StageShader Shader { get; init; }

        /// <summary>The surface has no holes, whatever the alpha of its texture is.</summary>
        public bool IsOpaque { get; init; }

        public StageLayerMode Layer { get; init; }

        /// <summary>The layer does not cover the reflection.</summary>
        public bool ReflectsThroughLayer { get; init; }

        public Vector4 Color { get; init; } = Vector4.One;
        public Vector4 SpecularColor { get; init; }

        /// <summary>What the light from all around is multiplied with, for objects.</summary>
        public Vector4 AmbientColor { get; init; } = Vector4.One;

        /// <summary>How often the small normal map repeats, and how strong it is.</summary>
        public Vector4 Detail { get; init; }

        /// <summary>Brightness as a power for lamps and stains. For the sky, how much of the fog it has.</summary>
        public float Glow { get; init; }

        /// <summary>One entry per <see cref="StageTextureSlot"/>.</summary>
        public StageTextureUse?[] Textures { get; } = new StageTextureUse?[SlotCount];

        public StageTextureUse? this[StageTextureSlot slot]
        {
            get => Textures[(int)slot];
            set => Textures[(int)slot] = value;
        }
    }
}

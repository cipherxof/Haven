using OpenTK.Mathematics;

namespace Avalonia3DControl.Rendering
{
    /// <summary>What a picture of a stage shows. All but the first are for finding mistakes.</summary>
    public enum StageView
    {
        Game,

        /// <summary>The textures with their layers, without any light.</summary>
        Textures,

        /// <summary>Where the surfaces point, with their normal maps.</summary>
        Normals,

        /// <summary>The colors that are painted on the vertices of the models.</summary>
        VertexColors,

        /// <summary>The light of the game on surfaces without textures.</summary>
        Light
    }

    /// <summary>The light, the fog and the picture settings with which the game draws a stage.</summary>
    public sealed record StageLook
    {
        public StageView View { get; init; }

        /// <summary>The picture has light, so its brightness is adapted as in the game.</summary>
        public bool HasLight => View is StageView.Game or StageView.Light;

        public StageSun Sun { get; init; } = new();
        public StageHemisphere Hemisphere { get; init; } = new();
        public StageFog? Fog { get; init; }
        public StageExposure Exposure { get; init; } = new();
        public StageBloom Bloom { get; init; } = new();
        public StageGlare Glare { get; init; } = new();
        public StageColorFilter ColorFilter { get; init; } = new();
        public StageSky Sky { get; init; } = new();
    }

    public sealed record StageSky
    {
        /// <summary>Multiplies the colors of the sky.</summary>
        public Vector3 Color { get; init; } = Vector3.One;

        /// <summary>How much of the fog the sky has, or null for what its material says.</summary>
        public float? FogCover { get; init; }
    }

    public sealed record StageSun
    {
        /// <summary>Where the sunlight goes.</summary>
        public Vector3 Direction { get; init; } = -Vector3.UnitY;

        public Vector3 Color { get; init; } = Vector3.One;

        /// <summary>The color of the sun on objects and characters.</summary>
        public Vector3 ObjectColor { get; init; } = Vector3.One;

        /// <summary>How far from the camera there are shadows.</summary>
        public float ShadowDistance { get; init; } = 50000;
    }

    /// <summary>The light from all around on objects.</summary>
    public sealed record StageHemisphere
    {
        /// <summary>Where the light of <see cref="FrontColor"/> goes.</summary>
        public Vector3 Direction { get; init; } = -Vector3.UnitY;

        /// <summary>The light on a side that faces it. The sides between front and back get a mix of both colors.</summary>
        public Vector3 FrontColor { get; init; } = new(0.5f);

        /// <summary>The light on the opposite side.</summary>
        public Vector3 BackColor { get; init; } = new(0.5f);

        /// <summary>The light on a surface, as the shader of the game mixes it.</summary>
        public Vector3 GetLight(Vector3 normal) =>
            Vector3.Lerp(BackColor, FrontColor, 0.5f - 0.5f * Vector3.Dot(normal, Direction));
    }

    /// <param name="Near">The distance at which the fog would start without its limits.</param>
    /// <param name="Far">The distance at which it would cover everything.</param>
    public sealed record StageFog(float Near, float Far, Vector3 Color, float LeastCover, float MostCover);

    /// <summary>How the picture gets brighter in the dark. Values with Stops are powers of two.</summary>
    public sealed record StageExposure
    {
        public float MostStops { get; init; } = 4;
        public float LeastStops { get; init; } = -0.5f;
        public float Key { get; init; } = 0.5f;
        public float OffsetStops { get; init; }

        /// <summary>The middle brightness is at most this part of the largest one.</summary>
        public float UpperMiddle { get; init; } = 1;

        public float LowerMiddle { get; init; }

        /// <summary>A middle that does not depend on the picture, as a part of the largest brightness.</summary>
        public float FixedMiddle { get; init; } = 0.5f;

        /// <summary>How much of <see cref="FixedMiddle"/> counts, from 0 to 1.</summary>
        public float FixedMiddleShare { get; init; }
    }

    /// <summary>The glow around everything that is brighter than the threshold.</summary>
    public sealed record StageBloom
    {
        public float Threshold { get; init; } = 1;
        public float Limit { get; init; } = 200;
        public float Scale { get; init; } = 1;

        /// <summary>The size of a wide glow, or null for a glow in several sizes.</summary>
        public float? Width { get; init; }
    }

    /// <summary>A colored glow around the brightest places.</summary>
    public sealed record StageGlare
    {
        public Vector3 Color { get; init; }
        public float Strength { get; init; } = 1;
        public float Threshold { get; init; } = 1;
        public float Full { get; init; } = 1;
    }

    /// <summary>The last change to the colors of the picture.</summary>
    public sealed record StageColorFilter
    {
        /// <summary>How much of the color goes, from 0 to 1.</summary>
        public float Gray { get; init; }

        public Vector3 Scale { get; init; } = Vector3.One;
        public float Brightness { get; init; }
        public float Contrast { get; init; }
        public Vector3 Darkest { get; init; }
        public Vector3 Brightest { get; init; } = Vector3.One;
    }
}

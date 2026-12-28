using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Mdn;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>
/// Draws a model without the graphics card, so previews can be made in the background and in any number.
/// </summary>
public sealed class ModelPicture
{
    /// <summary>The model is shown from the front right and slightly from above.</summary>
    public const float DefaultYaw = 0.62f;
    private const float Pitch = 0.36f;
    private const float Fill = 0.92f;
    private const float Ambient = 0.46f;
    private const float Diffuse = 0.74f;
    private const float TargetBrightness = 118;
    private const float StrongestExposure = 3f;
    /// <summary>The part of a model that has to be empty for its two sides to count as separate objects.</summary>
    private const float WidestGap = 0.3f;
    private const int LargestTexture = 512;
    /// <summary>The part of a model that counts as bright, and how bright it may get.</summary>
    private const float BrightShare = 0.05f;
    private const float BrightestShown = 215;
    /// <summary>Pictures with fewer rows are drawn at once, because several of them are drawn at the same time.</summary>
    private const int SmallestShared = 300;
    private const uint Untextured = 0xFFB4B7BD;

    private static readonly Vector3 Light = Vector3.Normalize(new Vector3(-0.45f, 0.75f, 0.65f));

    private readonly IReadOnlyList<VertexSet> _vertexSets;
    private readonly IReadOnlyList<Part> _parts;
    private readonly Vector3 _center;
    private readonly float _radius;
    private readonly float _halfHeight;
    private float _exposure;

    private ModelPicture(
        IReadOnlyList<VertexSet> vertexSets, IReadOnlyList<Part> parts, Vector3 min, Vector3 max, ModelFacts facts)
    {
        Facts = facts;
        _vertexSets = vertexSets;
        _parts = parts;
        _center = (min + max) / 2;
        _halfHeight = MathF.Max((max.Y - min.Y) / 2, 0.0001f);
        _radius = MathF.Max(new Vector2(max.X - min.X, max.Z - min.Z).Length / 2, 0.0001f);
    }

    /// <summary>Of the whole model, also when only a part of it is in the picture.</summary>
    public ModelFacts Facts { get; }

    public int TriangleCount => _parts.Sum(part => part.Indices.Length / 3);

    /// <summary>Returns null for a document without a mesh.</summary>
    /// <param name="patternOffsets">
    /// Moves the pattern of materials with these names. That is how the game gives some clothes another color.
    /// </param>
    public static ModelPicture? Create(
        Mdn document,
        IReadOnlyDictionary<uint, ResolvedTexture> textures,
        IReadOnlyDictionary<uint, Vector2>? patternOffsets = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(textures);
        var sets = new Dictionary<(float[] Positions, int Coordinates), VertexSet>();
        var normals = new Dictionary<float[], Vector3[]>(ReferenceEqualityComparer.Instance);
        var pictures = new Dictionary<uint, Texture?>();
        var parts = new List<Part>();
        foreach (var model in MdnSceneBuilder.BuildModels(document))
        {
            var count = model.Positions.Length / 3;
            var indices = model.Indices.Any(index => index >= count)
                ? model.Indices.Chunk(3).Where(face => face.Length == 3 && face.All(index => index < count)).SelectMany(face => face).ToArray()
                : model.Indices;
            if (indices.Length < 3)
            {
                continue;
            }
            var material = model.MaterialIndex >= 0 && model.MaterialIndex < document.Materials.Count
                ? document.Materials[model.MaterialIndex]
                : null;
            var coordinates = GetPatternCoordinates(material);
            if (!sets.TryGetValue((model.Positions, coordinates), out var set))
            {
                if (!normals.TryGetValue(model.Positions, out var shared))
                {
                    normals[model.Positions] = shared = new Vector3[count];
                }
                sets[(model.Positions, coordinates)] = set = new VertexSet(
                    model.Positions, model.UVs, model.StageMesh?.TextureCoordinates[coordinates] ?? [], model.Colors, shared);
            }
            set.AddNormals(indices);
            parts.Add(new Part(set, indices, FindTexture(material?.DiffuseIndex), FindPattern(material), model));
        }
        if (parts.Count == 0)
        {
            return null;
        }
        var (shown, min, max) = KeepLargestObject(parts);
        // Blended layers are drawn over the solid ones, as in the scene.
        return new ModelPicture(
            sets.Values.ToArray(), shown.OrderBy(part => part.Model.BlendEnabled).ToArray(), min, max, Measure(parts));

        Pattern? FindPattern(MdnMaterial? material)
        {
            if (material == null || GetPatternTexture(material) is not (>= 0 and var row) || FindTexture(row) is not { } image ||
                FindTexture((material.Flag & 0xFFF) == 0x13 ? material.AmbientIndex : material.FilterIndex) is not { } mask)
            {
                return null;
            }
            var offset = patternOffsets != null && patternOffsets.TryGetValue((uint)material.NameHash, out var moved)
                ? moved
                : new Vector2(ToFloat(material.UnknownG), ToFloat(material.UnknownB));
            return new Pattern(image, mask, ToFloat(material.UnknownR), offset);
        }

        Texture? FindTexture(int? place)
        {
            if (place is not { } row || row < 0 || row >= document.Textures.Count)
            {
                return null;
            }
            var hash = (uint)document.Textures[row].NameHash;
            if (!pictures.TryGetValue(hash, out var picture))
            {
                pictures[hash] = picture = textures.TryGetValue(hash, out var texture) ? Texture.Decode(texture) : null;
            }
            return picture;
        }
    }

    /// <summary>The place of the texture that a color or camouflage replaces, or -1. The mask is the one after it.</summary>
    public static int GetPatternTexture(MdnMaterial material) => (material.Flag & 0xFFF) switch
    {
        0x13 => material.FilterIndex,
        0x14 => material.SpecularIndex,
        _ => -1
    };

    /// <summary>
    /// The texture coordinates of the pattern. The shader reads them from the set with the number of the texture, which is
    /// the third or the fourth.
    /// </summary>
    private static int GetPatternCoordinates(MdnMaterial? material) => (material?.Flag & 0xFFF) == 0x14 ? 2 : 3;

    private static float ToFloat(short value) => (float)BitConverter.Int16BitsToHalf(value);

    private static ModelFacts Measure(IReadOnlyList<Part> parts)
    {
        var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        foreach (var part in parts)
        {
            foreach (var index in part.Indices)
            {
                var position = part.Vertices.Position((int)index);
                min = Vector3.ComponentMin(min, position);
                max = Vector3.ComponentMax(max, position);
            }
        }
        return new ModelFacts(max - min, parts.Sum(part => part.Indices.Length / 3));
    }

    /// <summary>
    /// Some models hold several copies of an object all over a stage. Together they would be too small to see.
    /// </summary>
    private static (IReadOnlyList<Part> Parts, Vector3 Min, Vector3 Max) KeepLargestObject(IReadOnlyList<Part> parts)
    {
        var faces = new List<Face>();
        for (var part = 0; part < parts.Count; part++)
        {
            var (vertices, indices) = (parts[part].Vertices, parts[part].Indices);
            for (var index = 0; index + 2 < indices.Length; index += 3)
            {
                var (a, b, c) = (vertices.Position((int)indices[index]), vertices.Position((int)indices[index + 1]),
                    vertices.Position((int)indices[index + 2]));
                faces.Add(new Face(
                    part, index, Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)), Vector3.ComponentMax(a, Vector3.ComponentMax(b, c))));
            }
        }

        var all = faces.Count;
        for (var axis = 0; axis < 3;)
        {
            var sorted = faces.OrderBy(face => face.Min[axis]).ToList();
            var (end, gap, split) = (sorted[0].Max[axis], 0f, 0);
            for (var index = 1; index < sorted.Count; index++)
            {
                if (sorted[index].Min[axis] - end > gap)
                {
                    (gap, split) = (sorted[index].Min[axis] - end, index);
                }
                end = MathF.Max(end, sorted[index].Max[axis]);
            }
            if (gap <= (end - sorted[0].Min[axis]) * WidestGap)
            {
                axis++;
                continue;
            }
            faces = split * 2 >= sorted.Count ? sorted[..split] : sorted[split..];
            // What is left may have gaps along the axes that were fine before.
            axis = 0;
        }

        var min = faces.Aggregate(new Vector3(float.MaxValue), (value, face) => Vector3.ComponentMin(value, face.Min));
        var max = faces.Aggregate(new Vector3(float.MinValue), (value, face) => Vector3.ComponentMax(value, face.Max));
        return faces.Count == all
            ? (parts, min, max)
            : (faces.GroupBy(face => face.Part)
                .OrderBy(group => group.Key)
                .Select(group => parts[group.Key] with
                {
                    Indices = group.OrderBy(face => face.Index)
                        .SelectMany(face => parts[group.Key].Indices[face.Index..(face.Index + 3)])
                        .ToArray()
                })
                .ToArray(), min, max);
    }

    /// <summary>Draws the model turned around its vertical axis. The result is premultiplied BGRA.</summary>
    /// <param name="samples">Pixels per side that make up one pixel of the result.</param>
    public byte[] Draw(float yaw, int width, int height, int samples = 1)
    {
        var fullWidth = width * samples;
        var fullHeight = height * samples;
        var size = fullWidth * fullHeight;
        var colors = ArrayPool<uint>.Shared.Rent(size);
        var depths = ArrayPool<float>.Shared.Rent(size);
        try
        {
            colors.AsSpan(0, size).Clear();
            depths.AsSpan(0, size).Fill(float.NegativeInfinity);
            DrawParts(yaw, new Canvas(colors, depths, fullWidth, fullHeight, 0, fullHeight - 1));
            if (_exposure == 0)
            {
                _exposure = MeasureExposure(colors.AsSpan(0, size));
            }
            return Reduce(colors, width, height, samples, _exposure);
        }
        finally
        {
            ArrayPool<uint>.Shared.Return(colors);
            ArrayPool<float>.Shared.Return(depths);
        }
    }

    private void DrawParts(float yaw, Canvas canvas)
    {
        var turn = Matrix3.CreateRotationY(yaw) * Matrix3.CreateRotationX(Pitch);
        // The scale does not depend on the angle, otherwise a turning model would grow and shrink.
        var visibleHeight = _halfHeight * MathF.Cos(Pitch) + _radius * MathF.Sin(Pitch);
        var scale = Fill / 2 * MathF.Min(canvas.Width / _radius, canvas.Height / visibleHeight);
        var transformed = new Dictionary<VertexSet, Vertex[]>(ReferenceEqualityComparer.Instance);
        foreach (var set in _vertexSets)
        {
            transformed[set] = set.Transform(turn, _center, scale, canvas.Width / 2f, canvas.Height / 2f);
        }
        // Every band has the triangles in the same order, so the picture is the same as if one thread draws it.
        var bands = canvas.Height < SmallestShared ? 1 : Environment.ProcessorCount * 2;
        ForEachBand(canvas.Height, bands, (top, bottom) =>
        {
            var band = canvas with { Top = top, Bottom = bottom };
            foreach (var part in _parts)
            {
                var vertices = transformed[part.Vertices];
                for (var index = 0; index + 2 < part.Indices.Length; index += 3)
                {
                    DrawTriangle(
                        band,
                        part,
                        vertices[part.Indices[index]],
                        vertices[part.Indices[index + 1]],
                        vertices[part.Indices[index + 2]]);
                }
            }
        });
    }

    /// <param name="draw">Gets the first and the last row of a band.</param>
    private static void ForEachBand(int height, int bands, Action<int, int> draw)
    {
        if (bands <= 1)
        {
            draw(0, height - 1);
            return;
        }
        Parallel.For(0, bands, band => draw((int)((long)height * band / bands), (int)((long)height * (band + 1) / bands) - 1));
    }

    private static void DrawTriangle(Canvas canvas, Part part, in Vertex a, in Vertex b, in Vertex c)
    {
        var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (MathF.Abs(area) < 0.000001f || !float.IsFinite(area))
        {
            return;
        }
        var left = Math.Max(0, (int)MathF.Ceiling(MathF.Min(a.X, MathF.Min(b.X, c.X)) - 0.5f));
        var right = Math.Min(canvas.Width - 1, (int)MathF.Floor(MathF.Max(a.X, MathF.Max(b.X, c.X)) - 0.5f));
        var top = Math.Max(canvas.Top, (int)MathF.Ceiling(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - 0.5f));
        var bottom = Math.Min(canvas.Bottom, (int)MathF.Floor(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) - 0.5f));
        if (left > right || top > bottom)
        {
            return;
        }

        var texels = part.Texture?.GetLevel(MathF.Abs((b.U - a.U) * (c.V - a.V) - (b.V - a.V) * (c.U - a.U)) / MathF.Abs(area));
        var pattern = part.Pattern?.GetLevels(
            MathF.Abs((b.U - a.U) * (c.V - a.V) - (b.V - a.V) * (c.U - a.U)) / MathF.Abs(area),
            MathF.Abs((b.PatternU - a.PatternU) * (c.PatternV - a.PatternV) - (b.PatternV - a.PatternV) * (c.PatternU - a.PatternU)) /
            MathF.Abs(area));
        var stepB = (c.Y - a.Y) / area;
        var stepC = (a.Y - b.Y) / area;
        for (var y = top; y <= bottom; y++)
        {
            var dx = left + 0.5f - a.X;
            var dy = y + 0.5f - a.Y;
            var weightB = (dx * (c.Y - a.Y) - dy * (c.X - a.X)) / area;
            var weightC = (dy * (b.X - a.X) - dx * (b.Y - a.Y)) / area;
            var row = y * canvas.Width;
            var (first, last) = (left, right);
            SkipOutside(weightB, stepB, left, ref first, ref last);
            SkipOutside(weightC, stepC, left, ref first, ref last);
            SkipOutside(1 - weightB - weightC, -stepB - stepC, left, ref first, ref last);
            weightB += stepB * (first - left);
            weightC += stepC * (first - left);
            for (var x = first; x <= last; x++, weightB += stepB, weightC += stepC)
            {
                var weightA = 1 - weightB - weightC;
                if (weightA < 0 || weightB < 0 || weightC < 0)
                {
                    continue;
                }
                var depth = a.Depth * weightA + b.Depth * weightB + c.Depth * weightC;
                if (depth < canvas.Depths[row + x])
                {
                    continue;
                }
                var texel = texels?.Sample(
                    a.U * weightA + b.U * weightB + c.U * weightC,
                    a.V * weightA + b.V * weightB + c.V * weightC) ?? Untextured;
                if (pattern is { } layer)
                {
                    texel = layer.Apply(
                        texel,
                        a.U * weightA + b.U * weightB + c.U * weightC,
                        a.V * weightA + b.V * weightB + c.V * weightC,
                        a.PatternU * weightA + b.PatternU * weightB + c.PatternU * weightC,
                        a.PatternV * weightA + b.PatternV * weightB + c.PatternV * weightC);
                }
                var alpha = (texel >> 24) / 255f;
                if (part.Model.UseVertexAlpha)
                {
                    alpha *= a.Alpha * weightA + b.Alpha * weightB + c.Alpha * weightC;
                }
                if (alpha < part.Model.AlphaTestRef)
                {
                    continue;
                }
                var light = a.Light * weightA + b.Light * weightB + c.Light * weightC;
                ref var pixel = ref canvas.Colors[row + x];
                pixel = part.Model.BlendEnabled
                    ? Blend(pixel, texel, light, Math.Clamp(alpha, 0, 1), part.Model.BlendMode)
                    : Pack(Red(texel) * light, Green(texel) * light, Blue(texel) * light, 255);
                if (part.Model.WriteDepth)
                {
                    canvas.Depths[row + x] = depth;
                }
            }
        }
    }

    /// <summary>Most of the rectangle around a triangle is not in it. The pixels at the edge are still checked one by one.</summary>
    private static void SkipOutside(float weight, float step, int left, ref int first, ref int last)
    {
        if (step > 0 && weight < 0)
        {
            first = Math.Max(first, left + (int)MathF.Min(-weight / step, last - left + 1) - 1);
        }
        else if (step < 0)
        {
            last = Math.Min(last, left + (int)MathF.Min(MathF.Max(-weight / step, -1), last - left) + 1);
        }
    }

    private static uint Blend(uint below, uint texel, float light, float alpha, ModelBlendMode mode)
    {
        var (red, green, blue) = (Red(texel) * light, Green(texel) * light, Blue(texel) * light);
        // What is below counts as black where nothing was drawn. The alpha says how much of the card stays visible.
        return mode switch
        {
            ModelBlendMode.Additive => Pack(
                Red(below) + red * alpha, Green(below) + green * alpha, Blue(below) + blue * alpha,
                MathF.Max(below >> 24, MathF.Max(red, MathF.Max(green, blue)) * alpha)),
            ModelBlendMode.ReverseSubtract => Pack(
                Red(below) - red * alpha, Green(below) - green * alpha, Blue(below) - blue * alpha, below >> 24),
            ModelBlendMode.Multiply => Pack(
                Red(below) * red / 255, Green(below) * green / 255, Blue(below) * blue / 255, below >> 24),
            _ => Pack(
                Red(below) * (1 - alpha) + red * alpha,
                Green(below) * (1 - alpha) + green * alpha,
                Blue(below) * (1 - alpha) + blue * alpha,
                (below >> 24) * (1 - alpha) + 255 * alpha)
        };
    }

    /// <summary>Many textures of the game are dark, because the stage lights them. Previews need to be readable.</summary>
    private static float MeasureExposure(ReadOnlySpan<uint> colors)
    {
        double sum = 0;
        var count = 0;
        var pixelsOf = new int[256];
        foreach (var color in colors)
        {
            if (color >> 24 > 127)
            {
                var brightness = Red(color) * 0.3 + Green(color) * 0.59 + Blue(color) * 0.11;
                sum += brightness;
                pixelsOf[(int)brightness]++;
                count++;
            }
        }
        if (count == 0 || sum == 0)
        {
            return 1;
        }
        // The bare arms below a black shirt must not turn white.
        var bright = 255;
        for (var brighter = pixelsOf[bright]; bright > 1 && brighter < count * BrightShare; brighter += pixelsOf[bright])
        {
            bright--;
        }
        return Math.Clamp(MathF.Min(TargetBrightness * count / (float)sum, BrightestShown / bright), 1, StrongestExposure);
    }

    private static byte[] Reduce(uint[] colors, int width, int height, int samples, float exposure)
    {
        var result = new byte[width * height * 4];
        var count = samples * samples;
        ForEachBand(height, height < SmallestShared ? 1 : Environment.ProcessorCount, (top, bottom) =>
        {
            for (var y = top; y <= bottom; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    uint red = 0, green = 0, blue = 0, sum = 0;
                    for (var row = 0; row < samples; row++)
                    {
                        var start = (y * samples + row) * width * samples + x * samples;
                        for (var column = 0; column < samples; column++)
                        {
                            var color = colors[start + column];
                            red += color & 0xFF;
                            green += color >> 8 & 0xFF;
                            blue += color >> 16 & 0xFF;
                            sum += color >> 24;
                        }
                    }
                    if (sum == 0)
                    {
                        continue;
                    }
                    var alpha = (float)sum / count;
                    var target = (y * width + x) * 4;
                    // Premultiplied colours cannot be brighter than their alpha.
                    result[target] = (byte)MathF.Min(alpha, blue * exposure / count);
                    result[target + 1] = (byte)MathF.Min(alpha, green * exposure / count);
                    result[target + 2] = (byte)MathF.Min(alpha, red * exposure / count);
                    result[target + 3] = (byte)alpha;
                }
            }
        });
        return result;
    }

    private static uint Red(uint color) => color & 0xFF;
    private static uint Green(uint color) => color >> 8 & 0xFF;
    private static uint Blue(uint color) => color >> 16 & 0xFF;

    private static uint Pack(float red, float green, float blue, float alpha) =>
        (uint)Math.Clamp(red, 0, 255) | (uint)Math.Clamp(green, 0, 255) << 8 |
        (uint)Math.Clamp(blue, 0, 255) << 16 | (uint)Math.Clamp(alpha, 0, 255) << 24;

    private readonly record struct Face(int Part, int Index, Vector3 Min, Vector3 Max);

    /// <param name="Top">The first row to draw.</param>
    /// <param name="Bottom">The last row to draw.</param>
    private readonly record struct Canvas(uint[] Colors, float[] Depths, int Width, int Height, int Top, int Bottom);

    private readonly record struct Vertex(
        float X, float Y, float Depth, float U, float V, float PatternU, float PatternV, float Light, float Alpha);

    /// <param name="Model">The packet state: blending, cutouts and depth.</param>
    private sealed record Part(VertexSet Vertices, uint[] Indices, Texture? Texture, Pattern? Pattern, Model3D Model);

    /// <summary>The camouflage or color of clothes. It has texture coordinates of its own.</summary>
    /// <param name="Mask">Where the pattern covers the texture below it.</param>
    private sealed record Pattern(Texture Image, Texture Mask, float Strength, Vector2 Offset)
    {
        public PatternLevels GetLevels(float density, float patternDensity) =>
            new(Image.GetLevel(patternDensity), Mask.GetLevel(density), Strength, Offset);
    }

    private readonly record struct PatternLevels(Level Image, Level Mask, float Strength, Vector2 Offset)
    {
        /// <summary>The same as the shader of the game: base * (mask * strength * (pattern - 1) + 1).</summary>
        public uint Apply(uint texel, float u, float v, float patternU, float patternV)
        {
            var mask = Mask.Sample(u, v);
            var pattern = Image.Sample(patternU + Offset.X, patternV - Offset.Y);
            var strength = Strength / 255;
            return Pack(
                Red(texel) * (Red(mask) * strength * (Red(pattern) / 255f - 1) + 1),
                Green(texel) * (Green(mask) * strength * (Green(pattern) / 255f - 1) + 1),
                Blue(texel) * (Blue(mask) * strength * (Blue(pattern) / 255f - 1) + 1),
                texel >> 24);
        }
    }

    private sealed class VertexSet(float[] positions, float[] uvs, float[] patternUvs, float[] colors, Vector3[] normals)
    {
        private readonly int _count = positions.Length / 3;

        public Vector3 Position(int vertex) =>
            new(positions[vertex * 3], positions[vertex * 3 + 1], positions[vertex * 3 + 2]);

        public void AddNormals(uint[] indices)
        {
            for (var index = 0; index + 2 < indices.Length; index += 3)
            {
                var (a, b, c) = ((int)indices[index], (int)indices[index + 1], (int)indices[index + 2]);
                var normal = Vector3.Cross(Position(b) - Position(a), Position(c) - Position(a));
                normals[a] += normal;
                normals[b] += normal;
                normals[c] += normal;
            }
        }

        public Vertex[] Transform(Matrix3 turn, Vector3 center, float scale, float middleX, float middleY)
        {
            var hasUvs = uvs.Length >= _count * 2;
            var hasPatternUvs = patternUvs.Length >= _count * 2;
            var hasAlpha = colors.Length >= _count * 4;
            var result = new Vertex[_count];
            for (var vertex = 0; vertex < _count; vertex++)
            {
                var point = (Position(vertex) - center) * turn;
                var normal = normals[vertex] * turn;
                normal = normal.LengthSquared > 0 ? Vector3.Normalize(normal) : Vector3.UnitZ;
                // Both sides of a surface are visible, so it is lit from the side that is seen.
                normal *= normal.Z < 0 ? -1 : 1;
                result[vertex] = new Vertex(
                    middleX + point.X * scale,
                    middleY - point.Y * scale,
                    point.Z,
                    hasUvs ? uvs[vertex * 2] : 0,
                    hasUvs ? uvs[vertex * 2 + 1] : 0,
                    hasPatternUvs ? patternUvs[vertex * 2] : 0,
                    hasPatternUvs ? patternUvs[vertex * 2 + 1] : 0,
                    Ambient + Diffuse * MathF.Max(0, Vector3.Dot(normal, Light)),
                    hasAlpha ? colors[vertex * 4 + 3] : 1);
            }
            return result;
        }
    }

    /// <summary>A texture with smaller copies, of which the one closest to the size on screen is used.</summary>
    private sealed class Texture(int width, int height, int fourCc)
    {
        /// <summary>All colors of a piece share most of their textures, and decoding takes longer than drawing.</summary>
        private static readonly ConditionalWeakTable<byte[], Texture> Decoded = [];

        private readonly List<Level> _levels = [];

        public static Texture? Decode(ResolvedTexture source)
        {
            if (Decoded.TryGetValue(source.Data, out var known) && known.IsFrom(source))
            {
                return known;
            }
            var format = source.FourCC switch { 9 => "DXT1", 10 => "DXT3", 11 => "DXT5", _ => null };
            if (format == null)
            {
                return null;
            }
            var bytes = DxtDecoder.DecodeToRgba(source.Width, source.Height, format, source.Data);
            var colors = new uint[source.Width * source.Height];
            Buffer.BlockCopy(bytes, 0, colors, 0, bytes.Length);
            if (format == "DXT1")
            {
                for (var index = 0; index < colors.Length; index++)
                {
                    colors[index] |= 0xFF000000;
                }
            }
            var texture = new Texture(source.Width, source.Height, source.FourCC);
            for (var level = new Level(colors, source.Width, source.Height); ; level = level.Halve())
            {
                if (Math.Max(level.Width, level.Height) <= LargestTexture)
                {
                    texture._levels.Add(level);
                }
                if (level is { Width: 1, Height: 1 })
                {
                    Decoded.AddOrUpdate(source.Data, texture);
                    return texture;
                }
            }
        }

        private bool IsFrom(ResolvedTexture source) => (source.Width, source.Height, source.FourCC) == (width, height, fourCc);

        /// <param name="density">The part of the texture that one pixel covers.</param>
        public Level GetLevel(float density)
        {
            var texels = density * _levels[0].Width * _levels[0].Height;
            var level = texels > 1 && float.IsFinite(texels) ? (int)MathF.Round(MathF.Log2(texels) / 2) : 0;
            return _levels[Math.Min(level, _levels.Count - 1)];
        }
    }

    private sealed record Level(uint[] Colors, int Width, int Height)
    {
        /// <summary>Mixes the four nearest texels, as a graphics card does. Many textures of clothes and skin are small.</summary>
        public uint Sample(float u, float v)
        {
            // In 256ths of a texel, from the middle of the texel at the left and top.
            var x = (int)((u - MathF.Floor(u)) * Width * 256) - 128;
            var y = (int)((v - MathF.Floor(v)) * Height * 256) - 128;
            var (partX, partY) = ((uint)(x & 0xFF), (uint)(y & 0xFF));
            var left = Wrap(x >> 8, Width);
            var right = Wrap((x >> 8) + 1, Width);
            var top = Wrap(y >> 8, Height) * Width;
            var bottom = Wrap((y >> 8) + 1, Height) * Width;
            return Mix(
                Mix(Colors[top + left], Colors[top + right], partX),
                Mix(Colors[bottom + left], Colors[bottom + right], partX), partY);
        }

        private static int Wrap(int place, int size) => place < 0 ? size - 1 : place >= size ? 0 : place;

        /// <summary>Mixes all four parts of two colors, two of them at once.</summary>
        private static uint Mix(uint from, uint to, uint part)
        {
            var even = ((from & 0xFF00FF) * (256 - part) + (to & 0xFF00FF) * part) >> 8 & 0xFF00FF;
            var odd = (from >> 8 & 0xFF00FF) * (256 - part) + (to >> 8 & 0xFF00FF) * part & 0xFF00FF00;
            return even | odd;
        }

        public Level Halve()
        {
            var width = Math.Max(1, Width / 2);
            var height = Math.Max(1, Height / 2);
            var colors = new uint[width * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var (left, top) = (x * Width / width, y * Height / height);
                    var (right, bottom) = (Math.Min(left + 1, Width - 1), Math.Min(top + 1, Height - 1));
                    var (a, b) = (Colors[top * Width + left], Colors[top * Width + right]);
                    var (c, d) = (Colors[bottom * Width + left], Colors[bottom * Width + right]);
                    colors[y * width + x] = Pack(
                        (Red(a) + Red(b) + Red(c) + Red(d)) / 4f,
                        (Green(a) + Green(b) + Green(c) + Green(d)) / 4f,
                        (Blue(a) + Blue(b) + Blue(c) + Blue(d)) / 4f,
                        ((a >> 24) + (b >> 24) + (c >> 24) + (d >> 24)) / 4f);
                }
            }
            return new Level(colors, width, height);
        }
    }
}

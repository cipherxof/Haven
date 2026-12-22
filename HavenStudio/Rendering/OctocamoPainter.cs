using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using HavenStudio.Editors;
using HavenStudio.Formats.Octocamo;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>Shows on the collision what OctoCamo would copy from each polygon.</summary>
public sealed class OctocamoPainter : ICollisionPainter
{
    private const int TileSize = OctocamoPatternFile.Size;
    private const int Columns = 8;
    private static readonly Vector3 MissingColor = new(0.95f, 0.12f, 0.68f);
    private static readonly Vector3 NotSampledColor = new(0.2f, 0.22f, 0.25f);
    private static readonly Vector3 SelectionTint = new(0.1f, 1f, 0.3f);

    private readonly OctocamoStage _stage;
    private readonly IReadOnlySet<CollisionGeoPrimViewModel> _selected;
    private readonly OpenGL3DControl _viewport;
    private readonly Dictionary<uint, int> _cells = [];
    private readonly byte[]? _atlas;
    private readonly int _atlasHeight;

    /// <param name="patterns">Null to show the colour of the cloth instead of the pattern of the muscle suit.</param>
    public OctocamoPainter(
        OctocamoStage stage,
        OctocamoPatterns? patterns,
        IReadOnlySet<CollisionGeoPrimViewModel> selected,
        OpenGL3DControl viewport)
    {
        _stage = stage;
        _selected = selected;
        _viewport = viewport;
        if (patterns != null)
        {
            (_atlas, _atlasHeight) = BuildAtlas(patterns, stage.Table.UsedPatterns);
        }
    }

    public void Paint(Model3D model, IReadOnlyList<CollisionGeoPrimViewModel?> triangles)
    {
        var vertexCount = model.Positions.Length / 3;
        var colors = new float[vertexCount * 4];
        var uvs = _atlas == null ? [] : new float[vertexCount * 2];
        var drawn = model.Indices.Length / 3;
        for (var triangle = 0; triangle < drawn; triangle++)
        {
            var polygon = triangle < triangles.Count ? triangles[triangle] : null;
            var color = GetColor(polygon);
            if (polygon != null && _selected.Contains(polygon))
            {
                color = Vector3.Lerp(color, SelectionTint, 0.6f);
            }
            for (var corner = 0; corner < 3; corner++)
            {
                var vertex = (int)model.Indices[triangle * 3 + corner];
                colors[vertex * 4] = color.X;
                colors[vertex * 4 + 1] = color.Y;
                colors[vertex * 4 + 2] = color.Z;
                colors[vertex * 4 + 3] = 1;
            }
        }
        if (_atlas != null)
        {
            MapPatterns(model, triangles, uvs);
        }
        model.Colors = colors;
        model.UVs = uvs;
        model.Alpha = 1;
        model.VerticesNeedUpdate = true;
    }

    /// <summary>Gives the models the pictures that <see cref="Paint"/> points into.</summary>
    public void ApplyTexture(IReadOnlyList<Model3D> models)
    {
        if (_atlas != null)
        {
            _viewport.SetShadingMode(ShadingMode.Texture);
        }
        _viewport.SetSharedTexture(models.ToArray(), Columns * TileSize, _atlasHeight, _atlas);
    }

    private Vector3 GetColor(CollisionGeoPrimViewModel? polygon)
    {
        if (polygon == null || !OctocamoStage.CanBeSampled(polygon))
        {
            return NotSampledColor;
        }
        var (material, colour) = _stage.Resolve(polygon);
        if (_atlas != null)
        {
            // The picture has its own colours.
            return _cells.ContainsKey(_stage.Table.GetPattern(material)) ? Vector3.One : MissingColor;
        }
        return _stage.Table.TryGetColour(colour, out var rgb) ? rgb : MissingColor;
    }

    /// <summary>Lays one picture flat over each polygon, seen from the side that it faces most.</summary>
    private void MapPatterns(Model3D model, IReadOnlyList<CollisionGeoPrimViewModel?> triangles, float[] uvs)
    {
        var drawn = Math.Min(model.Indices.Length / 3, triangles.Count);
        foreach (var polygon in Enumerable.Range(0, drawn).Where(t => triangles[t] != null).GroupBy(t => triangles[t]!))
        {
            var vertices = polygon.SelectMany(t => new[] { 0, 1, 2 }.Select(c => (int)model.Indices[t * 3 + c]))
                .Distinct()
                .ToArray();
            var first = polygon.First() * 3;
            var normal = Vector3.Abs(Vector3.Cross(
                Position((int)model.Indices[first + 1]) - Position((int)model.Indices[first]),
                Position((int)model.Indices[first + 2]) - Position((int)model.Indices[first])));
            var points = vertices.Select(vertex =>
            {
                var position = Position(vertex);
                return normal.X >= normal.Y && normal.X >= normal.Z ? position.Zy
                    : normal.Y >= normal.Z ? position.Xz
                    : position.Xy;
            }).ToArray();
            var min = points.Aggregate(Vector2.ComponentMin);
            var size = points.Aggregate(Vector2.ComponentMax) - min;

            var (material, _) = _stage.Resolve(polygon.Key);
            // Cell 0 is blank, so polygons without a picture show their vertex colour.
            var cell = OctocamoStage.CanBeSampled(polygon.Key)
                ? _cells.GetValueOrDefault(_stage.Table.GetPattern(material))
                : 0;
            var left = (cell % Columns * TileSize + 0.5f) / (Columns * TileSize);
            var top = (cell / Columns * TileSize + 0.5f) / _atlasHeight;
            var width = (TileSize - 1f) / (Columns * TileSize);
            var height = (TileSize - 1f) / _atlasHeight;
            for (var index = 0; index < vertices.Length; index++)
            {
                var u = size.X > 0.001f ? (points[index].X - min.X) / size.X : 0.5f;
                var v = size.Y > 0.001f ? (points[index].Y - min.Y) / size.Y : 0.5f;
                uvs[vertices[index] * 2] = left + u * width;
                uvs[vertices[index] * 2 + 1] = top + (1 - v) * height;
            }
        }

        Vector3 Position(int vertex) => new(
            model.Positions[vertex * 3], model.Positions[vertex * 3 + 1], model.Positions[vertex * 3 + 2]);
    }

    /// <summary>One picture with all patterns of the stage in tiles. The first tile is white.</summary>
    private (byte[] Pixels, int Height) BuildAtlas(OctocamoPatterns patterns, IEnumerable<uint> used)
    {
        var shown = used.Where(hash => patterns.GetPixels(hash) != null).Order().ToArray();
        var height = (shown.Length / Columns + 1) * TileSize;
        var atlas = new byte[Columns * TileSize * height * 4];
        atlas.AsSpan().Fill(255);
        for (var index = 0; index < shown.Length; index++)
        {
            var cell = index + 1;
            _cells[shown[index]] = cell;
            var pixels = patterns.GetPixels(shown[index])!;
            for (var row = 0; row < TileSize; row++)
            {
                var target = ((cell / Columns * TileSize + row) * Columns + cell % Columns) * TileSize * 4;
                pixels.AsSpan(row * TileSize * 4, TileSize * 4).CopyTo(atlas.AsSpan(target));
            }
        }
        return (atlas, height);
    }
}

using System;
using System.Collections.Generic;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using HavenStudio.Formats.Nv2;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>A movement node or an NV2 portal that can be picked in the scene.</summary>
public readonly record struct NavigationPrimitive(bool IsNv2, int ZoneIndex, int NodeIndex, int SourceOffset);

/// <summary>
/// Builds the NV2 portal extents and portal group bounds for the Navigation layer. The movement graph is drawn over
/// the scene instead, see <see cref="NavigationGraphView"/>.
/// </summary>
public static class NavigationSceneBuilder
{
    /// <summary>Dozens of extents can lie on top of each other, which must not hide the floor.</summary>
    public const float Nv2PortalAlpha = 0.04f;
    public const float Nv2SegmentAlpha = 0.85f;
    public const float Nv2SegmentWidth = 15.0f;
    /// <summary>Most portals lie on the floor, which would cover parts of them.</summary>
    private const float Nv2Lift = 20.0f;

    // #7CC4FF
    private static readonly Vector3 Nv2PortalColor = new(0.486f, 0.769f, 1.0f);
    private static readonly Vector3 Nv2BoxColor = new(0.90f, 0.95f, 1.00f);

    private static readonly (int A, int B, int C)[] BoxFaces =
    [
        // 8 corners: 0=-x-y-z 1=+x-y-z 2=+x+y-z 3=-x+y-z 4=-x-y+z 5=+x-y+z 6=+x+y+z 7=-x+y+z
        (0, 1, 2), (0, 2, 3),   // -z
        (4, 5, 6), (4, 6, 7),   // +z
        (0, 3, 7), (0, 7, 4),   // -x
        (1, 2, 6), (1, 6, 5),   // +x
        (0, 4, 5), (0, 5, 1),   // -y
        (2, 6, 7), (2, 7, 3)    // +y
    ];

    public static List<Model3D> BuildNv2Models(Nv2File nv2, bool includeGroupBoxes,
        IDictionary<Model3D, IReadOnlyList<NavigationPrimitive>>? picking = null)
    {
        var models = new List<Model3D>(2);
        if (!nv2.SupportsPortalGeometry) return models;
        if (nv2.Bsps.Count > 0)
        {
            var picks = new List<NavigationPrimitive>();
            var portals = BuildNv2Portals(nv2, picks);
            models.Add(portals);
            if (picking != null) picking[portals] = picks;
            var segmentPicks = new List<NavigationPrimitive>();
            var segments = BuildNv2Segments(nv2, segmentPicks);
            models.Add(segments);
            if (picking != null) picking[segments] = segmentPicks;
            var linePicks = new List<NavigationPrimitive>();
            var lines = BuildNv2Lines(nv2, linePicks);
            models.Add(lines);
            if (picking != null) picking[lines] = linePicks;
        }
        if (includeGroupBoxes)
        {
            models.Add(BuildNv2GroupBoxes(nv2));
        }
        return models;
    }

    private static void AddSegmentQuad(
        List<float> positions,
        List<float> colors,
        List<uint> indices,
        Vector3 start,
        Vector3 end,
        Vector3 color)
    {
        Vector3 direction = end - start;
        float length = direction.Length;
        if (length < 0.001f)
        {
            return;
        }

        direction /= length;
        Vector3 side = Vector3.Cross(direction, Vector3.UnitY);
        if (side.LengthSquared < 1e-8f)
        {
            side = Vector3.Cross(direction, Vector3.UnitX);
        }

        side /= side.Length;
        Vector3 halfWidth = side * (Nv2SegmentWidth * 0.5f);

        int baseVertex = positions.Count / 3;
        AddVertex(positions, start - halfWidth);
        AddVertex(positions, start + halfWidth);
        AddVertex(positions, end - halfWidth);
        AddVertex(positions, end + halfWidth);
        AddVertexColors(colors, color, 4);
        indices.Add((uint)baseVertex);
        indices.Add((uint)baseVertex + 2);
        indices.Add((uint)baseVertex + 1);
        indices.Add((uint)baseVertex);
        indices.Add((uint)baseVertex + 3);
        indices.Add((uint)baseVertex + 2);
    }

    private static Model3D BuildNv2Portals(Nv2File nv2, List<NavigationPrimitive> picks)
    {
        var positions = new List<float>();
        var indices = new List<uint>();
        foreach (var portal in nv2.GeometryPortals)
        {
            if (!Nv2Geometry.TryGetQuad(portal, out var a, out var b, out var c, out var d)) continue;
            uint first = (uint)(positions.Count / 3);
            AddVertex(positions, a); AddVertex(positions, b);
            AddVertex(positions, c); AddVertex(positions, d);
            indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
            picks.Add(new(true, -1, -1, portal.SourceOffset));
            picks.Add(new(true, -1, -1, portal.SourceOffset));
        }
        return new Model3D
        {
            Name = "Nv2PortalExtents", Positions = [.. positions], Indices = [.. indices],
            VertexCount = positions.Count / 3, IndexCount = indices.Count,
            Color = Nv2PortalColor, Alpha = Nv2PortalAlpha,
            BlendEnabled = true, BlendMode = ModelBlendMode.Alpha, WriteDepth = false,
            MaterialIndex = -1
        };
    }

    private static Model3D BuildNv2Segments(Nv2File nv2, List<NavigationPrimitive> picks)
    {
        var positions = new List<float>();
        var colors = new List<float>();
        var indices = new List<uint>();
        foreach (var portal in nv2.GeometryPortals)
        {
            if (!Nv2Geometry.TryGetSegment(portal, out var a, out var b)) continue;
            int first = indices.Count;
            var color = SegmentColor(portal);
            AddSegmentQuad(positions, colors, indices, Lift(a), Lift(b), color);
            // Direction marker; its visual length is an editor glyph, not a serialized extent.
            var p = Lift(portal.Position);
            var direction = new Vector3(portal.Direction.X, 0, portal.Direction.Z);
            direction.Normalize();
            var side = new Vector3(-direction.Z, 0, direction.X);
            float length = MathF.Min(120, portal.HalfWidth * 0.25f);
            uint arrow = (uint)(positions.Count / 3);
            AddVertex(positions, p + direction * length);
            AddVertex(positions, p + side * length * 0.4f);
            AddVertex(positions, p - side * length * 0.4f);
            AddVertexColors(colors, color, 3);
            indices.AddRange([arrow, arrow + 1, arrow + 2]);
            for (int i = first; i < indices.Count; i += 3) picks.Add(new(true, -1, -1, portal.SourceOffset));
        }
        return new Model3D
        {
            Name = "Nv2Portals", Positions = [.. positions], Colors = [.. colors], Indices = [.. indices],
            VertexCount = positions.Count / 3, IndexCount = indices.Count, MaterialIndex = -1,
            Alpha = Nv2SegmentAlpha
        };
    }

    /// <summary>Lines that are one pixel wide, for when a segment is too far away to fill a pixel.</summary>
    private static Model3D BuildNv2Lines(Nv2File nv2, List<NavigationPrimitive> picks)
    {
        var positions = new List<float>();
        var colors = new List<float>();
        var indices = new List<uint>();
        foreach (var portal in nv2.GeometryPortals)
        {
            if (!Nv2Geometry.TryGetSegment(portal, out var a, out var b)) continue;
            uint first = (uint)(positions.Count / 3);
            AddVertex(positions, Lift(a));
            AddVertex(positions, Lift(b));
            AddVertexColors(colors, SegmentColor(portal), 2);
            // A triangle without an area, because filters and picking count triangles.
            indices.AddRange([first, first + 1, first + 1]);
            picks.Add(new(true, -1, -1, portal.SourceOffset));
        }
        return new Model3D
        {
            Name = "Nv2Lines", Positions = [.. positions], Colors = [.. colors], Indices = [.. indices],
            VertexCount = positions.Count / 3, IndexCount = indices.Count, MaterialIndex = -1,
            Alpha = Nv2SegmentAlpha, RenderModeOverride = RenderMode.Line
        };
    }

    private static Vector3 SegmentColor(Nv2Portal portal) =>
        (portal.Flags & 2) != 0 ? new Vector3(0.95f, 0.55f, 0.25f) : Nv2PortalColor;

    private static Vector3 Lift(Nv2Vector v) => new(v.X, v.Y + Nv2Lift, v.Z);

    private static Model3D BuildNv2GroupBoxes(Nv2File nv2)
    {
        var positions = new List<float>();
        var indices = new List<uint>();

        foreach (var group in nv2.Groups)
        {
            if (group.PortalBounds is not { } bounds) continue;
            var min = ToVector3(bounds.Min);
            var max = ToVector3(bounds.Max);
            if ((max - min).LengthSquared < 0.001f)
            {
                continue;
            }

            float[] corners =
            [
                min.X, min.Y, min.Z,
                max.X, min.Y, min.Z,
                max.X, max.Y, min.Z,
                min.X, max.Y, min.Z,
                min.X, min.Y, max.Z,
                max.X, min.Y, max.Z,
                max.X, max.Y, max.Z,
                min.X, max.Y, max.Z
            ];

            int baseVertex = positions.Count / 3;
            positions.AddRange(corners);
            foreach ((int a, int b, int c) in BoxFaces)
            {
                indices.Add((uint)(baseVertex + a));
                indices.Add((uint)(baseVertex + b));
                indices.Add((uint)(baseVertex + c));
            }
        }

        return new Model3D
        {
            Name = "Nv2GroupBoxes",
            Positions = [.. positions],
            Indices = [.. indices],
            VertexCount = positions.Count / 3,
            IndexCount = indices.Count,
            Color = Nv2BoxColor,
            RenderModeOverride = RenderMode.Line,
            MaterialIndex = -1
        };
    }

    public static Nv2Bounds? BoundsForModels(IEnumerable<Model3D> models)
    {
        Vector3? min = null;
        Vector3 max = default;
        foreach (var model in models)
        {
            var matrix = model.GetModelMatrix();
            void Include(int vertex)
            {
                int offset = vertex * 3;
                if (offset < 0 || offset + 2 >= model.Positions.Length) return;
                var p = Vector3.TransformPosition(new Vector3(model.Positions[offset], model.Positions[offset + 1], model.Positions[offset + 2]), matrix);
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) return;
                if (min is not { } m) { min = max = p; return; }
                min = Vector3.ComponentMin(m, p); max = Vector3.ComponentMax(max, p);
            }
            if (model.Indices.Length > 0) foreach (uint index in model.Indices) Include(checked((int)index));
            else for (int i = 0; i < model.Positions.Length / 3; i++) Include(i);
        }
        return min is { } minimum ? new Nv2Bounds(new(minimum.X, minimum.Y, minimum.Z), new(max.X, max.Y, max.Z)) : null;
    }

    public static Model3D BuildSelectedPortals(IEnumerable<Nv2Portal> portals)
    {
        var positions = new List<float>();
        var indices = new List<uint>();
        foreach (var portal in portals)
        {
            if (!Nv2Geometry.TryGetQuad(portal, out var a, out var b, out var c, out var d)) continue;
            uint first = (uint)(positions.Count / 3);
            AddVertex(positions, a); AddVertex(positions, b); AddVertex(positions, c); AddVertex(positions, d);
            indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }
        return new Model3D
        {
            Name = "SelectedNavigationPortals", Positions = [.. positions], Indices = [.. indices],
            VertexCount = positions.Count / 3, IndexCount = indices.Count,
            Color = new Vector3(1, 0.85f, 0.15f), MaterialIndex = -1, RenderModeOverride = RenderMode.Line
        };
    }

    private static Vector3 ToVector3(Nv2Vector v) => new(v.X, v.Y, v.Z);

    private static void AddVertex(List<float> positions, Nv2Vector v)
    {
        positions.Add(v.X);
        positions.Add(v.Y);
        positions.Add(v.Z);
    }

    private static void AddVertex(List<float> positions, Vector3 v)
    {
        positions.Add(v.X);
        positions.Add(v.Y);
        positions.Add(v.Z);
    }

    private static void AddVertexColors(List<float> colors, Vector3 color, int count)
    {
        for (int i = 0; i < count; i++)
        {
            colors.Add(color.X);
            colors.Add(color.Y);
            colors.Add(color.Z);
            colors.Add(1.0f);
        }
    }
}

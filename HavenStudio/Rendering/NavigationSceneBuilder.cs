using System;
using System.Collections.Generic;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>
/// Builds the ZON movement graph (node markers + link quads) and the NV2
/// portal extents and portal group bounds into Navigation-layer
/// Model3D batches.
/// </summary>
public readonly record struct NavigationPrimitive(bool IsNv2, int ZoneIndex, int NodeIndex, int SourceOffset);

public static class NavigationSceneBuilder
{
    public const float Nv2PortalAlpha = 0.3f;
    public const float ZonNodeRadius = 100.0f;
    public const float ZonLinkWidth = 15.0f;
    public const float RouteWidth = 45.0f;

    private const float ZonDimmedFactor = 0.3f;

    private static readonly Vector3 Nv2PortalColor = new(0.45f, 0.72f, 0.95f);
    private static readonly Vector3 Nv2BoxColor = new(0.90f, 0.95f, 1.00f);

    // Octahedron faces for vertex order +X,-X,+Y,-Y,+Z,-Z (A=0,B=1,C=2,D=3,E=4,F=5).
    // Back-face culling is disabled in the renderer, so winding is informational only.
    private static readonly (int A, int B, int C)[] OctahedronFaces =
    [
        (0, 2, 4), (2, 1, 4), (1, 3, 4), (3, 0, 4),   // upper half around +Z
        (0, 3, 5), (3, 1, 5), (1, 2, 5), (2, 0, 5)    // lower half around -Z
    ];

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

    public static List<Model3D> BuildZonModels(ZonFile zon, int? selectedZoneIndex,
        IDictionary<Model3D, IReadOnlyList<NavigationPrimitive>>? picking = null)
    {
        var models = new List<Model3D>(2);
        var nodePicks = new List<NavigationPrimitive>();
        var linkPicks = new List<NavigationPrimitive>();
        var nodes = BuildZonNodeMarkers(zon, selectedZoneIndex, nodePicks);
        var links = BuildZonLinkModel(zon, selectedZoneIndex, linkPicks);
        models.Add(nodes); models.Add(links);
        if (picking != null) { picking[nodes] = nodePicks; picking[links] = linkPicks; }
        return models;
    }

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
        }
        if (includeGroupBoxes)
        {
            models.Add(BuildNv2GroupBoxes(nv2));
        }
        return models;
    }

    private static Model3D BuildZonNodeMarkers(ZonFile zon, int? selectedZoneIndex, List<NavigationPrimitive> picks)
    {
        var positions = new List<float>();
        var colors = new List<float>();
        var indices = new List<uint>();

        for (int zoneIndex = 0; zoneIndex < zon.Zones.Count; zoneIndex++)
        {
            var zone = zon.Zones[zoneIndex];
            var color = ZoneColor(zoneIndex, isFullZone(zoneIndex, selectedZoneIndex));
            for (int nodeIndex = 0; nodeIndex < zone.Nodes.Count; nodeIndex++)
            {
                var node = zone.Nodes[nodeIndex];
                if (!Finite(node.Position)) continue;
                int baseVertex = positions.Count / 3;
                float x = node.Position.X;
                float y = node.Position.Y;
                float z = node.Position.Z;
                float r = ZonNodeRadius;
                positions.Add(x + r); positions.Add(y); positions.Add(z);
                positions.Add(x - r); positions.Add(y); positions.Add(z);
                positions.Add(x); positions.Add(y + r); positions.Add(z);
                positions.Add(x); positions.Add(y - r); positions.Add(z);
                positions.Add(x); positions.Add(y); positions.Add(z + r);
                positions.Add(x); positions.Add(y); positions.Add(z - r);
                AddVertexColors(colors, color, 6);
                foreach ((int a, int b, int c) in OctahedronFaces)
                {
                    picks.Add(new(false, zoneIndex, nodeIndex, checked((int)zone.NodeOffset + nodeIndex * 0x84)));
                    indices.Add((uint)(baseVertex + a));
                    indices.Add((uint)(baseVertex + b));
                    indices.Add((uint)(baseVertex + c));
                }
            }
        }

        return new Model3D
        {
            Name = "ZonNodes",
            Positions = [.. positions],
            Colors = [.. colors],
            Indices = [.. indices],
            VertexCount = positions.Count / 3,
            IndexCount = indices.Count,
            MaterialIndex = -1
        };
    }

    private static Model3D BuildZonLinkModel(ZonFile zon, int? selectedZoneIndex, List<NavigationPrimitive> picks)
    {
        var positions = new List<float>();
        var colors = new List<float>();
        var indices = new List<uint>();

        for (int zoneIndex = 0; zoneIndex < zon.Zones.Count; zoneIndex++)
        {
            var zone = zon.Zones[zoneIndex];
            var color = ZoneColor(zoneIndex, isFullZone(zoneIndex, selectedZoneIndex));

            var lookup = new Dictionary<int, ZonVector>(zone.Nodes.Count);
            foreach (var node in zone.Nodes)
            {
                lookup[node.NodeId] = node.Position;
            }

            for (int nodeIndex = 0; nodeIndex < zone.Nodes.Count; nodeIndex++)
            {
                var node = zone.Nodes[nodeIndex];
                for (int linkIndex = 0; linkIndex < Math.Min(node.LinkCount, node.Links.Count); linkIndex++)
                {
                    var link = node.Links[linkIndex];
                    if (!lookup.TryGetValue((short)link.LinkId, out var target))
                    {
                        continue;
                    }

                    int first = indices.Count;
                    AddLinkQuad(positions, colors, indices, node.Position, target, color);
                    for (int i = first; i < indices.Count; i += 3)
                        picks.Add(new(false, zoneIndex, nodeIndex, checked((int)zone.NodeOffset + nodeIndex * 0x84)));
                }
            }
        }

        return new Model3D
        {
            Name = "ZonLinks",
            Positions = [.. positions],
            Colors = [.. colors],
            Indices = [.. indices],
            VertexCount = positions.Count / 3,
            IndexCount = indices.Count,
            MaterialIndex = -1
        };
    }

    private static void AddLinkQuad(
        List<float> positions,
        List<float> colors,
        List<uint> indices,
        ZonVector a,
        ZonVector b,
        Vector3 color,
        float width = ZonLinkWidth)
    {
        if (!Finite(a) || !Finite(b)) return;
        Vector3 start = new(a.X, a.Y, a.Z);
        Vector3 end = new(b.X, b.Y, b.Z);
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
        Vector3 halfWidth = side * (width * 0.5f);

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
            var color = (portal.Flags & 2) != 0 ? new Vector3(0.95f, 0.55f, 0.25f) : Nv2PortalColor;
            AddLinkQuad(positions, colors, indices, new(a.X, a.Y, a.Z), new(b.X, b.Y, b.Z), color);
            // Direction marker; its visual length is an editor glyph, not a serialized extent.
            var p = ToVector3(portal.Position);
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
            VertexCount = positions.Count / 3, IndexCount = indices.Count, MaterialIndex = -1
        };
    }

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

    public static Model3D BuildSelectedNode(ZonNode node)
    {
        float r = ZonNodeRadius * 1.15f;
        var indices = new List<uint>();
        foreach (var (a, b, c) in OctahedronFaces) indices.AddRange([(uint)a, (uint)b, (uint)c]);
        return new Model3D
        {
            Name = "SelectedNavigationNode", Positions = [r,0,0, -r,0,0, 0,r,0, 0,-r,0, 0,0,r, 0,0,-r],
            Indices = [.. indices], VertexCount = 6, IndexCount = indices.Count,
            Position = new Vector3(node.Position.X, node.Position.Y, node.Position.Z),
            Color = new Vector3(1, 0.85f, 0.15f), MaterialIndex = -1, RenderModeOverride = RenderMode.Line
        };
    }

    /// <summary>A bright path through the given nodes, drawn over the movement links.</summary>
    public static Model3D BuildRoute(IReadOnlyList<ZonNode> nodes)
    {
        var positions = new List<float>();
        var colors = new List<float>();
        var indices = new List<uint>();
        for (int i = 1; i < nodes.Count; i++)
            AddLinkQuad(positions, colors, indices, nodes[i - 1].Position, nodes[i].Position, Vector3.One, RouteWidth);
        return new Model3D
        {
            Name = "NavigationRoute", Positions = [.. positions], Colors = [.. colors], Indices = [.. indices],
            VertexCount = positions.Count / 3, IndexCount = indices.Count, MaterialIndex = -1,
            Position = new Vector3(0, ZonLinkWidth * 0.5f, 0)
        };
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

    private static bool Finite(ZonVector p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);

    private static bool isFullZone(int zoneIndex, int? selectedZoneIndex)
    {
        return selectedZoneIndex is null || selectedZoneIndex == zoneIndex;
    }

    private static Vector3 ZoneColor(int zoneIndex, bool full)
    {
        float hue = (zoneIndex * 0.61803398875f) % 1f;
        HslToRgb(hue, 0.65f, 0.55f, out float r, out float g, out float b);
        if (!full)
        {
            r *= ZonDimmedFactor;
            g *= ZonDimmedFactor;
            b *= ZonDimmedFactor;
        }

        return new Vector3(r, g, b);
    }

    private static void HslToRgb(float h, float s, float l, out float r, out float g, out float b)
    {
        if (s == 0f)
        {
            r = g = b = l;
            return;
        }

        float q = l < 0.5f ? l * (1 + s) : l + s - l * s;
        float p = 2f * l - q;
        r = HueToRgb(p, q, h + 1f / 3f);
        g = HueToRgb(p, q, h);
        b = HueToRgb(p, q, h - 1f / 3f);
    }

    private static float HueToRgb(float p, float q, float t)
    {
        if (t < 0f)
        {
            t += 1f;
        }

        if (t > 1f)
        {
            t -= 1f;
        }

        if (t < 1f / 6f)
        {
            return p + (q - p) * 6f * t;
        }

        if (t < 1f / 2f)
        {
            return q;
        }

        if (t < 2f / 3f)
        {
            return p + (q - p) * (2f / 3f - t) * 6f;
        }

        return p;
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

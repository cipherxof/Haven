using System;
using System.Collections.Generic;
using System.IO;

namespace HavenStudio.Formats.Nv2;

/// <summary>Queries verified against PC RVAs 472EC0, 4732D0 and 4745D0. No cell surfaces are inferred.</summary>
public static class Nv2Geometry
{
    public const float PlaneTolerance = 0.01f;

    public static bool IsFinite(Nv2Vector value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    public static bool TryGetSegment(Nv2Portal portal, out Nv2Vector a, out Nv2Vector b)
    {
        a = b = default;
        if (!IsFinite(portal.Position) || !IsFinite(portal.Direction) ||
            !float.IsFinite(portal.HalfWidth) || portal.HalfWidth <= 0 ||
            portal.Direction.X * portal.Direction.X + portal.Direction.Z * portal.Direction.Z < 1e-12f)
            return false;
        var p = portal.Position;
        float dx = portal.HalfWidth * portal.Direction.Z;
        float dz = portal.HalfWidth * portal.Direction.X;
        a = new(p.X - dx, p.Y, p.Z + dz);
        b = new(p.X + dx, p.Y, p.Z - dz);
        return IsFinite(a) && IsFinite(b);
    }

    public static bool TryGetQuad(Nv2Portal portal, out Nv2Vector a, out Nv2Vector b,
        out Nv2Vector c, out Nv2Vector d)
    {
        c = d = default;
        if (!TryGetSegment(portal, out a, out b) || !float.IsFinite(portal.Height)) return false;
        float bottom = (portal.Flags & (1u << 19)) != 0 ? -1000 :
            (portal.Flags & (1u << 18)) != 0 ? -750 : 0;
        // These bits bypass lateral limits in the consumer; a finite quad would be misleading.
        if ((portal.Flags & 0x08008000) != 0 || portal.Height <= bottom) return false;
        c = new(b.X, b.Y + portal.Height, b.Z);
        d = new(a.X, a.Y + portal.Height, a.Z);
        a = new(a.X, a.Y + bottom, a.Z);
        b = new(b.X, b.Y + bottom, b.Z);
        return IsFinite(a) && IsFinite(b) && IsFinite(c) && IsFinite(d);
    }

    public static Nv2Bounds? PortalBounds(IEnumerable<Nv2Portal> portals)
    {
        Nv2Vector? min = null;
        Nv2Vector max = default;
        void Include(Nv2Vector p)
        {
            if (min is not { } m) { min = max = p; return; }
            min = new(MathF.Min(m.X, p.X), MathF.Min(m.Y, p.Y), MathF.Min(m.Z, p.Z));
            max = new(MathF.Max(max.X, p.X), MathF.Max(max.Y, p.Y), MathF.Max(max.Z, p.Z));
        }
        foreach (var portal in portals)
        {
            if (TryGetQuad(portal, out var a, out var b, out var c, out var d))
            { Include(a); Include(b); Include(c); Include(d); }
            else if (TryGetSegment(portal, out a, out b)) { Include(a); Include(b); }
        }
        return min is { } minimum ? new Nv2Bounds(minimum, max) : null;
    }

    public static int? FindCell(Nv2BspView bsp, Nv2Vector position)
    {
        if (bsp.ChildType != 2) throw new NotSupportedException($"BSP child type {bsp.ChildType} has no verified spatial query.");
        if (!IsFinite(position)) throw new ArgumentException("Position must be finite.", nameof(position));
        if (bsp.Nodes.Count == 0) return null;
        // An explicit traversal stack also makes malformed cycles bounded without recursive stack overflow.
        var pending = new Stack<int>();
        var visited = new HashSet<int>();
        pending.Push(0);
        while (pending.TryPop(out int index))
        {
            if (index < 0 || index >= bsp.Nodes.Count)
                throw new InvalidDataException($"BSP branch index {index} is outside its plane table.");
            if (!visited.Add(index)) throw new InvalidDataException($"BSP contains a repeated branch at {index}.");
            var node = bsp.Nodes[index];
            if (node.LeafId >= 0)
            {
                if (node.LeafId >= bsp.Cells.Count) throw new InvalidDataException($"BSP leaf {node.LeafId} has no block.");
                // Position lookup rejects disabled cells after the first leaf is selected.
                return (bsp.Cells[node.LeafId].Flags & 0x100) == 0 ? node.LeafId : null;
            }
            if (!IsFinite(node.Normal) || !float.IsFinite(node.Distance))
                throw new InvalidDataException($"BSP plane at 0x{node.SourceOffset:X} is not finite.");
            float distance = node.Normal.Y * position.Y + node.Normal.X * position.X +
                node.Normal.Z * position.Z - node.Distance;
            if (distance <= PlaneTolerance) pending.Push(node.NegativeChild);
            if (distance >= -PlaneTolerance) pending.Push(node.PositiveChild);
        }
        return null;
    }
}

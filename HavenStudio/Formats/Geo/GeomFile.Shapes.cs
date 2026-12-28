using System;
using System.Collections.Generic;
using System.Linq;

namespace HavenStudio.Formats.Geo;

/// <summary>What the static collision has for single objects, see <see cref="GeomMeshExchange.ChangeShapes"/>.</summary>
public partial class GeomFile
{
    /// <summary>How many materials and colours the lists of a group had before shapes brought others.</summary>
    private readonly Dictionary<GeoGroup, (int Materials, int Colours)> _ownSurfaces = [];

    /// <summary>The blocks that only have the shape of an object.</summary>
    internal Dictionary<GeoBlock, GeoShapePart> ShapeBlocks { get; } = [];

    /// <param name="number">What a polygon of the group stores for its surface.</param>
    internal GeoSurface GetSurface(GeoGroup group, ushort number)
    {
        var (material, colour) = GeoSurface.Unpack(number);
        return GroupMaterialData.TryGetValue(group, out var lists) &&
            material < lists.Materials.Count - 1 && colour < lists.Colors.Count - 1
                ? new GeoSurface(lists.Materials[material], lists.Colors[colour])
                : GeoSurface.Default;
    }

    /// <summary>
    /// Gives the polygons of the shapes in a group the numbers of their surfaces. The lists of the group get the surfaces
    /// that they do not have yet, and lose those of shapes that are gone. When a list is full, a polygon gets its first
    /// entry, which only changes how it sounds.
    /// </summary>
    internal void NumberShapeSurfaces(GeoGroup group)
    {
        if (!GroupMaterialData.TryGetValue(group, out var lists) || !lists.IsValid ||
            lists.Materials.Count == 0 || lists.Colors.Count == 0)
        {
            return;
        }
        if (!_ownSurfaces.TryGetValue(group, out var own))
        {
            _ownSurfaces[group] = own = (lists.Materials.Count, lists.Colors.Count);
        }
        // The last entry marks the end.
        lists.Materials.RemoveRange(own.Materials - 1, lists.Materials.Count - own.Materials);
        lists.Colors.RemoveRange(own.Colours - 1, lists.Colors.Count - own.Colours);
        foreach (var block in GeomGroupBlocks[group])
        {
            if (!ShapeBlocks.TryGetValue(block, out var shape))
            {
                continue;
            }
            foreach (var (polygon, surface) in BlockFaceData[block].SelectMany(record => record.Poly ?? []).Zip(shape.Surfaces))
            {
                polygon.Attribute = (ushort)(polygon.Attribute & ~GeoSurface.PlaceMask |
                    GeoSurface.Pack(Use(lists.Materials, surface.Material), Use(lists.Colors, surface.Colour)));
            }
        }
        lists.Measure();

        static int Use(List<uint> list, uint name)
        {
            var index = list.IndexOf(name);
            if (index < 0 && list.Count <= GeoSurface.MaximumPerList)
            {
                index = list.Count - 1;
                list.Insert(index, name);
            }
            return Math.Max(index, 0);
        }
    }
}

/// <param name="Name">The name of the shape that the block belongs to.</param>
/// <param name="Surfaces">One for every polygon of the block.</param>
internal sealed record GeoShapePart(uint Name, IReadOnlyList<GeoSurface> Surfaces);

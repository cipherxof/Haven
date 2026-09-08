using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;

namespace HavenStudio.Rendering;

/// <summary>Filters cached batches by source identity/base height, retaining primitive maps for picking.</summary>
public sealed record NavigationSceneFilter(float? MinimumY = null, float? MaximumY = null,
    int? ZoneIndex = null, IReadOnlySet<int>? PortalOffsets = null)
{
    public bool IsActive => MinimumY != null || MaximumY != null || ZoneIndex != null || PortalOffsets != null;

    public (IReadOnlyList<Model3D> Models, IReadOnlyDictionary<Model3D, IReadOnlyList<NavigationPrimitive>> Picking) Apply(
        IReadOnlyList<Model3D> models, IReadOnlyDictionary<Model3D, IReadOnlyList<NavigationPrimitive>> picking,
        ZonFile? zon, Nv2File? nv2)
    {
        if (!IsActive) return (models, picking);
        var portals = nv2?.Portals.GroupBy(p => p.SourceOffset).ToDictionary(g => g.Key, g => g.First());
        bool Include(NavigationPrimitive primitive)
        {
            float y;
            if (primitive.IsNv2)
            {
                if (PortalOffsets != null && !PortalOffsets.Contains(primitive.SourceOffset)) return false;
                if (portals == null || !portals.TryGetValue(primitive.SourceOffset, out var portal)) return false;
                y = portal.Position.Y;
            }
            else
            {
                if (ZoneIndex is { } selected && selected != primitive.ZoneIndex) return false;
                if (zon == null) return false;
                y = zon.Zones[primitive.ZoneIndex].Nodes[primitive.NodeIndex].Position.Y;
            }
            return float.IsFinite(y) && (MinimumY == null || y >= MinimumY) && (MaximumY == null || y <= MaximumY);
        }
        var result = new List<Model3D>();
        var maps = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        foreach (var model in models)
        {
            if (!picking.TryGetValue(model, out var entities)) continue; // unfiltered group boxes do not describe a height slice
            // A ZON-only isolation must not rebuild NV2 batches, and vice versa.
            if (MinimumY == null && MaximumY == null && entities.Count > 0 &&
                (entities[0].IsNv2 ? PortalOffsets == null : ZoneIndex == null))
            { result.Add(model); maps[model] = entities; continue; }
            var selected = new List<NavigationPrimitive>();
            var indices = new List<uint>();
            for (int triangle = 0; triangle < entities.Count; triangle++)
            {
                if (!Include(entities[triangle])) continue;
                selected.Add(entities[triangle]);
                int offset = triangle * 3;
                indices.AddRange([model.Indices[offset], model.Indices[offset + 1], model.Indices[offset + 2]]);
            }
            if (selected.Count == 0) continue;
            if (selected.Count == entities.Count) { result.Add(model); maps[model] = entities; continue; }
            var subset = new Model3D
            {
                Name = model.Name, Positions = model.Positions, Colors = model.Colors, Indices = [.. indices],
                VertexCount = model.VertexCount, IndexCount = indices.Count, MaterialIndex = model.MaterialIndex,
                Color = model.Color, Alpha = model.Alpha, BlendEnabled = model.BlendEnabled,
                BlendMode = model.BlendMode, WriteDepth = model.WriteDepth, RenderModeOverride = model.RenderModeOverride
            };
            result.Add(subset); maps[subset] = selected;
        }
        return (result, maps);
    }
}

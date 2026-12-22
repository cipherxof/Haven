using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Nv2;

namespace HavenStudio.Rendering;

/// <summary>Filters cached batches by source identity/base height, retaining primitive maps for picking.</summary>
public sealed record NavigationSceneFilter(float? MinimumY = null, float? MaximumY = null,
    int? ZoneIndex = null, IReadOnlySet<int>? PortalOffsets = null)
{
    public bool IsActive => MinimumY != null || MaximumY != null || ZoneIndex != null || PortalOffsets != null;

    public bool IncludesNode(int zoneIndex, float y) => (ZoneIndex == null || ZoneIndex == zoneIndex) && IncludesHeight(y);

    private bool IncludesHeight(float y) =>
        float.IsFinite(y) && (MinimumY == null || y >= MinimumY) && (MaximumY == null || y <= MaximumY);

    public (IReadOnlyList<Model3D> Models, IReadOnlyDictionary<Model3D, IReadOnlyList<NavigationPrimitive>> Picking) Apply(
        IReadOnlyList<Model3D> models, IReadOnlyDictionary<Model3D, IReadOnlyList<NavigationPrimitive>> picking,
        Nv2File? nv2)
    {
        if (!IsActive) return (models, picking);
        var portals = nv2?.Portals.GroupBy(p => p.SourceOffset).ToDictionary(g => g.Key, g => g.First());
        bool Include(NavigationPrimitive primitive) =>
            (PortalOffsets == null || PortalOffsets.Contains(primitive.SourceOffset)) &&
            portals != null && portals.TryGetValue(primitive.SourceOffset, out var portal) &&
            IncludesHeight(portal.Position.Y);
        var result = new List<Model3D>();
        var maps = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        foreach (var model in models)
        {
            if (!picking.TryGetValue(model, out var entities)) continue; // unfiltered group boxes do not describe a height slice
            // Showing one movement zone must not rebuild the portals.
            if (MinimumY == null && MaximumY == null && PortalOffsets == null)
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

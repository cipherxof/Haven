using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Rendering;

public sealed class NavigationFilterTests
{
    [Fact]
    public void Height_filter_preserves_picking_and_focus_uses_only_referenced_vertices()
    {
        var zon = ZonFile.Read(new MemoryStream(NavigationFixtures.Zon()));
        var picks = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        var models = NavigationSceneBuilder.BuildZonModels(zon, null, picks);
        var filtered = new NavigationSceneFilter(MinimumY: 400).Apply(models, picks, zon, null);
        Assert.All(filtered.Picking.Values.SelectMany(p => p), p => Assert.Equal(2, p.NodeIndex));
        var nodes = filtered.Models.Single(m => m.Name == "ZonNodes");
        Assert.Same(models[0].Positions, nodes.Positions); // cached vertices, filtered indices
        var bounds = NavigationSceneBuilder.BoundsForModels([nodes]);
        Assert.Equal(400, bounds!.Value.Min.Y);
        Assert.Equal(600, bounds.Value.Max.Y);
        Assert.Null(NavigationSceneBuilder.BoundsForModels([new Model3D()]));
    }

    [Fact]
    public void Changing_zon_selection_retains_height_filtered_nv2_model_instances()
    {
        var file = Nv2File.Read(new MemoryStream(NavigationFixtures.Nv2()));
        var picks = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        var models = NavigationSceneBuilder.BuildNv2Models(file, true, picks);
        var cache = new NavigationSceneCache();
        var filter = new NavigationSceneFilter(MinimumY: -1, MaximumY: 1, PortalOffsets: new HashSet<int> { file.Portals.First().SourceOffset });
        var first = cache.GetNv2(file, models, picks, filter);
        var second = cache.GetNv2(file, models, picks, filter with { ZoneIndex = 3 });
        Assert.Same(first.Models, second.Models);
        Assert.Same(first.Picking, second.Picking);
    }

    [Fact]
    public void Zone_isolation_retains_nv2_cached_model_identity_and_portal_isolation_keeps_source_mapping()
    {
        var zon = ZonFile.Read(new MemoryStream(NavigationFixtures.Zon()));
        var nv2 = Nv2File.Read(new MemoryStream(NavigationFixtures.Nv2()));
        var picks = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        var models = NavigationSceneBuilder.BuildZonModels(zon, null, picks);
        var nv2Models = NavigationSceneBuilder.BuildNv2Models(nv2, false, picks);
        models.AddRange(nv2Models);
        var filtered = new NavigationSceneFilter(ZoneIndex: 0).Apply(models, picks, zon, nv2);
        Assert.All(nv2Models, m => Assert.Contains(m, filtered.Models));
        int sourceOffset = nv2.Portals.First().SourceOffset;
        filtered = new NavigationSceneFilter(PortalOffsets: new HashSet<int> { sourceOffset }).Apply(models, picks, zon, nv2);
        Assert.All(filtered.Picking.Values.SelectMany(p => p).Where(p => p.IsNv2), p => Assert.Equal(sourceOffset, p.SourceOffset));
    }
}

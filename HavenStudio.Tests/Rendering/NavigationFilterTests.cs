using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Nv2;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Rendering;

public sealed class NavigationFilterTests
{
    [Fact]
    public void Height_filter_keeps_vertices_and_focus_uses_only_the_shown_ones()
    {
        var nv2 = Nv2File.Read(new MemoryStream(NavigationFixtures.Nv2()));
        var picks = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        var models = NavigationSceneBuilder.BuildNv2Models(nv2, true, picks);
        Assert.Empty(new NavigationSceneFilter(MinimumY: 400).Apply(models, picks, nv2).Models);

        var portal = nv2.Portals.First();
        var filter = new NavigationSceneFilter(-1, 1, PortalOffsets: new HashSet<int> { portal.SourceOffset });
        var filtered = filter.Apply(models, picks, nv2);
        Assert.NotEmpty(filtered.Models);
        Assert.All(filtered.Models, model =>
        {
            var source = models.Single(other => other.Name == model.Name);
            Assert.Same(source.Positions, model.Positions);
            Assert.True(model.IndexCount < source.IndexCount);
            Assert.Equal(source.Alpha, model.Alpha);
        });
        var all = NavigationSceneBuilder.BoundsForModels(models)!.Value;
        var shown = NavigationSceneBuilder.BoundsForModels(filtered.Models)!.Value;
        Assert.True(shown.Max.X - shown.Min.X <= all.Max.X - all.Min.X);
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
    public void Isolating_a_portal_keeps_its_record_and_isolating_a_zone_keeps_all_portals()
    {
        var nv2 = Nv2File.Read(new MemoryStream(NavigationFixtures.Nv2()));
        var picks = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        var models = NavigationSceneBuilder.BuildNv2Models(nv2, false, picks);
        var filtered = new NavigationSceneFilter(ZoneIndex: 0).Apply(models, picks, nv2);
        Assert.Equal(models, filtered.Models);
        int sourceOffset = nv2.Portals.First().SourceOffset;
        filtered = new NavigationSceneFilter(PortalOffsets: new HashSet<int> { sourceOffset }).Apply(models, picks, nv2);
        Assert.NotEmpty(filtered.Picking);
        Assert.All(filtered.Picking.Values.SelectMany(p => p), p => Assert.Equal(sourceOffset, p.SourceOffset));
    }
}

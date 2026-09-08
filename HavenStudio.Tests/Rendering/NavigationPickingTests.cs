using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Rendering;

public sealed class NavigationPickingTests
{
    [Fact]
    public void Batched_picking_maps_match_node_link_and_portal_primitives_after_rebuild()
    {
        var zon = ZonFile.Read(new MemoryStream(NavigationFixtures.Zon()));
        var before = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        var after = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        NavigationSceneBuilder.BuildZonModels(zon, null, before);
        NavigationSceneBuilder.BuildZonModels(zon, 0, after);
        foreach (var pair in before)
        {
            Assert.Equal(pair.Key.IndexCount / 3, pair.Value.Count);
            Assert.Equal(pair.Value, after.Single(p => p.Key.Name == pair.Key.Name).Value);
            Assert.All(pair.Value, p => Assert.Equal(0x24 + p.NodeIndex * 0x84, p.SourceOffset));
        }
        var nv2 = Nv2File.Read(new MemoryStream(NavigationFixtures.Nv2()));
        var picks = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        NavigationSceneBuilder.BuildNv2Models(nv2, true, picks);
        var offsets = nv2.Portals.Select(p => p.SourceOffset).ToHashSet();
        foreach (var pair in picks)
        {
            Assert.Equal(pair.Key.IndexCount / 3, pair.Value.Count);
            Assert.All(pair.Value, p => { Assert.True(p.IsNv2); Assert.Contains(p.SourceOffset, offsets); });
        }
    }
}

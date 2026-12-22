using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Nv2;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Rendering;

public sealed class NavigationPickingTests
{
    [Fact]
    public void Every_portal_triangle_leads_to_its_record()
    {
        var nv2 = Nv2File.Read(new MemoryStream(NavigationFixtures.Nv2()));
        var picks = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        NavigationSceneBuilder.BuildNv2Models(nv2, true, picks);
        var offsets = nv2.Portals.Select(p => p.SourceOffset).ToHashSet();
        Assert.NotEmpty(picks);
        foreach (var pair in picks)
        {
            Assert.Equal(pair.Key.IndexCount / 3, pair.Value.Count);
            Assert.All(pair.Value, p => { Assert.True(p.IsNv2); Assert.Contains(p.SourceOffset, offsets); });
        }
    }
}

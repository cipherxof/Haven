using Avalonia3DControl.Core.Models;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

public sealed class SelectionRaycasterTests
{
    [Fact]
    public void Of_surfaces_in_the_same_place_the_one_drawn_last_comes_first()
    {
        var first = Triangle(height: 0);
        var behind = Triangle(height: -10);
        var last = Triangle(height: 0);

        var surfaces = SelectionRaycaster.FindSurfaces(
            new Vector3(0.2f, 10, 0.2f), -Vector3.UnitY, [first, behind, last]);

        Assert.Equal([last, first, behind], surfaces.Select(surface => surface.Model));
    }

    private static Model3D Triangle(float height) => new()
    {
        Positions = [0, height, 0, 1, height, 0, 0, height, 1],
        Indices = [0, 1, 2]
    };
}

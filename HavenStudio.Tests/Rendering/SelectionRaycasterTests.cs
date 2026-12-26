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

    [Fact]
    public void A_ray_does_not_slip_between_two_triangles()
    {
        // The edge between the triangles goes through every place where X and Z are the same.
        foreach (var size in new[] { 100f, 700f, 3333f })
        {
            var floor = new Model3D
            {
                Positions = [-size, 0, -size, size, 0, -size, size, 0, size, -size, 0, size],
                Indices = [0, 1, 2, 0, 2, 3],
                VertexCount = 4
            };
            for (var step = -99; step <= 99; step++)
            {
                var place = size * step / 100;
                foreach (var start in new[] { new Vector3(place, 900, place), new Vector3(place + 311, 777, place - 123) })
                {
                    var direction = Vector3.Normalize(new Vector3(place, 0, place) - start);
                    Assert.True(
                        SelectionRaycaster.FindSurfaces(start, direction, [floor]).Count > 0,
                        $"The ray from {start} misses the floor at {place}.");
                }
            }
            Assert.Empty(SelectionRaycaster.FindSurfaces(new Vector3(size + 1, 900, 0), -Vector3.UnitY, [floor]));
        }
    }
}

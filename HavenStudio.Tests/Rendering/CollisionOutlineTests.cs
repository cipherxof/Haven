using HavenStudio.Rendering;

namespace HavenStudio.Tests.Rendering;

public sealed class CollisionOutlineTests
{
    // A square of two triangles, the way a polygon of the game is drawn.
    private static readonly float[] Square = [0, 0, 0, 2, 0, 0, 2, 0, 2, 0, 0, 2];
    private static readonly uint[] Triangles = [0, 1, 2, 0, 2, 3];

    [Fact]
    public void Outline_of_a_quad_leaves_out_its_diagonal()
    {
        var outline = GeomSceneBuilder.FindOutline(Square, Triangles, [0, 1]);

        Assert.Equal([(0u, 1u), (1u, 2u), (2u, 3u), (3u, 0u)], outline.Order());
    }

    [Fact]
    public void Edge_distances_are_zero_on_the_two_edges_that_meet_in_a_corner()
    {
        var distances = GeomSceneBuilder.BuildEdgeDistances(Square, Triangles, [0, 0], [0, 0]);

        for (var vertex = 0; vertex < 4; vertex++)
        {
            Assert.Equal([0f, 0f, 2f, 2f], distances.Skip(vertex * 4).Take(4).Order());
        }
    }

    [Fact]
    public void A_triangle_that_is_stored_as_a_quad_keeps_all_three_edges()
    {
        var outline = GeomSceneBuilder.FindOutline(Square, [0, 1, 2, 0, 2, 2], [0, 1]);

        Assert.Equal(3, outline.Count);
    }
}

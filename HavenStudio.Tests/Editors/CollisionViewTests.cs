using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Editors;

public sealed class CollisionViewTests
{
    [Fact]
    public void Hiding_a_primitive_or_a_polygon_takes_only_its_triangles_out_of_the_view() => Run(collision =>
    {
        var block = collision.Blocks.First(candidate => Polygons(candidate).Count > 1);
        var model = collision.FindBlockModel(block)!;
        var all = model.Indices.Length;
        var polygon = Polygons(block)[0];

        polygon.IsVisible = false;
        Assert.Equal(all - 6, model.Indices.Length);
        Assert.True(block.IsVisible);

        polygon.IsVisible = true;
        Assert.Equal(all, model.Indices.Length);

        polygon.ParentPrim.IsVisible = false;
        Assert.Equal(all - 6 * polygon.ParentPrim.Children.Count, model.Indices.Length);

        polygon.ParentPrim.IsVisible = true;
        Assert.Equal(all, model.Indices.Length);
    });

    private static List<CollisionGeoPrimViewModel> Polygons(CollisionBlockViewModel block) =>
        block.Prims.SelectMany(prim => prim.Children).Where(child => child.Poly != null).ToList();

    private static void Run(Action<CollisionEditorViewModel> test) => MapFixture.Run(
        "main {\n}\n",
        GeomFixtures.BuildWithFields(EndianBinaryReader.DefaultEndianness, 0x111111),
        (_, _, collision) =>
        {
            test(collision);
            return Task.CompletedTask;
        });
}

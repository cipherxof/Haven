using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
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

    [Fact]
    public void Legend_counts_each_polygon_under_one_kind_and_hides_it() => Run(collision =>
    {
        var bullets = Assert.Single(collision.Legend);
        Assert.Equal(CollisionCategory.Of(GeoCollisionAttributes.Bullet), bullets.Category);
        var block = collision.Blocks.First(candidate => Polygons(candidate).Count > 1);
        var model = collision.FindBlockModel(block)!;
        var all = model.Indices.Length;
        var prim = Polygons(block)[0].ParentPrim;

        prim.AttributeText = $"0x{GeoCollisionAttributes.Water:X}";

        var water = collision.Legend[0];
        Assert.Equal(CollisionCategory.Of(GeoCollisionAttributes.Water), water.Category);
        Assert.Equal(prim.Children.Count, water.Count);

        water.IsShown = false;
        Assert.Equal(all - 6 * prim.Children.Count, model.Indices.Length);

        collision.ShowOnly(water);
        Assert.Equal(6 * prim.Children.Count, model.Indices.Length);
        Assert.False(bullets.IsShown);

        collision.ShowOnly(water);
        Assert.Equal(all, model.Indices.Length);
        Assert.True(bullets.IsShown);
    });

    [Fact]
    public void Alt_click_goes_through_the_faces_behind_each_other() => Run(collision =>
    {
        var block = collision.Blocks.First(candidate => Polygons(candidate).Count > 1);
        var surfaces = Polygons(block)
            .Take(2)
            .Select(face => new CollisionSceneSelection(block, face.ParentPrim, face, null))
            .ToArray();
        int Choose(CollisionGeoPrimViewModel? selected, bool isBehind) =>
            CollisionEditorViewModel.ChooseSurface(surfaces, selected?.ParentPrim, selected, isBehind);

        Assert.Equal(0, Choose(null, isBehind: false));
        Assert.Equal(1, Choose(null, isBehind: true));
        Assert.Equal(1, Choose(surfaces[0].GeoPrim, isBehind: true));
        Assert.Equal(0, Choose(surfaces[1].GeoPrim, isBehind: true));
    });

    [Fact]
    public void Isolating_shows_only_the_selection_and_show_all_undoes_every_kind_of_hiding() => Run(collision =>
    {
        var block = collision.Blocks.First(candidate => Polygons(candidate).Count > 1);
        var face = Polygons(block)[0];
        int DrawnIndices() => collision.Blocks
            .Where(candidate => candidate.IsVisible)
            .Sum(candidate => collision.FindBlockModel(candidate)?.Indices.Length ?? 0);
        var all = DrawnIndices();

        collision.Select(new CollisionSceneSelection(block, face.ParentPrim, face, null));
        collision.IsolateSelected();
        Assert.Equal(6 * face.ParentPrim.Children.Count, DrawnIndices());
        Assert.Same(face.ParentPrim, collision.SelectedPrim);

        collision.HideSelected();
        Assert.Equal(0, DrawnIndices());
        Assert.Null(collision.SelectedPrim);

        collision.ShowAll();
        Assert.Equal(all, DrawnIndices());

        // A single polygon that was switched off, and a kind that was, come back as well.
        face.IsVisible = false;
        collision.Legend[0].IsShown = false;
        collision.ShowAll();
        Assert.Equal(all, DrawnIndices());
        Assert.True(face.IsVisible);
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

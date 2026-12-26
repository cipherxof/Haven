using HavenStudio.Editors;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;
using static HavenStudio.Tests.TestSupport.MapGestures;

namespace HavenStudio.Tests.Editors;

/// <summary>Putting things on what is below them.</summary>
public sealed class GroundTests
{
    /// <summary>The model is an upright square. Laid down, it covers 200 units of ground from its position on.</summary>
    private const string Flat = "    chara [07a516] [111111] -model crate -pos 0 50 0 -dir 16384 0 0\n";

    /// <summary>Rises by 45° along Z.</summary>
    private const string Slope = "    chara [07a516] [111111] -model crate -pos 0 50 0 -dir 8192 0 0\n";

    [Fact]
    public void Objects_drop_on_the_ground_and_not_on_each_other() => Run(
        $"main {{\n{Flat}    chara [07a516] [111111] -model crate -pos 10 900 100\n    chara [07a516] [111111] -model crate -pos 20 500 100\n}}\n",
        NoMarkers(),
        (map, gcx, _) =>
        {
            var before = gcx.CopyDocument();
            var (upper, lower) = (Object(map, 10), Object(map, 20));
            map.SelectItems([upper, lower]);
            Assert.True(map.CanPutOnGround);

            map.DropToGround();

            Assert.False(map.HasNotice, map.Notice);
            Assert.Equal(new Vector3(10, 50, 100), upper.Placement.Position);
            Assert.Equal(new Vector3(20, 50, 100), lower.Placement.Position);
            Assert.Equal(new Vector3(10, 50, 100), Assert.Single(upper.Models).Position);
            Assert.IsType<MultiSelectionEntity>(map.SelectedEntity);
            map.Undo();
            Assert.Equal(before, gcx.CopyDocument());
            Assert.Equal(new Vector3(10, 900, 100), Assert.Single(upper.Models).Position);
            Assert.False(map.CanUndo);
            return Task.CompletedTask;
        });

    [Fact]
    public void An_aligned_object_is_tilted_like_the_slope() => Run(
        $"main {{\n{Slope}    chara [07a516] [111111] -model crate -pos 10 900 100 -dir 0 16384 0\n}}\n",
        NoMarkers(),
        (map, gcx, _) =>
        {
            var before = gcx.CopyDocument();
            var crate = Object(map, 10);
            map.SelectItems([crate]);

            map.AlignToGround();

            Assert.False(map.HasNotice, map.Notice);
            Assert.Equal(new Vector3(10, 150, 100), crate.Placement.Position);
            AssertUp(new Vector3(0, 1, -1), crate.Placement.Rotation!.Value);
            Assert.Equal(crate.Placement.Rotation, Assert.Single(crate.Models).Rotation);
            var aligned = gcx.CopyDocument();
            map.AlignToGround();
            Assert.Equal(aligned, gcx.CopyDocument());
            map.Undo();
            Assert.Equal(before, gcx.CopyDocument());
            Assert.False(map.CanUndo);
            return Task.CompletedTask;
        });

    [Fact]
    public void An_object_takes_the_marker_along_that_it_stands_on() => Run(
        $"main {{\n{Slope}    chara [07a516] [111111] -model crate -eft [aaaaaa]\n}}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 2, new Vector3(10, 900, 100))),
        (map, _, collision) =>
        {
            var marker = collision.Effects[0];
            var index = marker.Effect.Index;
            var crate = Object(map, 10);
            map.SelectItems([crate, marker]);

            map.AlignToGround();

            Assert.False(map.HasNotice, map.Notice);
            Assert.Equal((10f, 100f), (marker.X, marker.Z));
            Assert.Equal(150, marker.Y, 0.01f);
            AssertUp(new Vector3(0, 1, -1), new Vector3(marker.RotationX, marker.RotationY, marker.RotationZ));
            Assert.Equal(crate.Placement.Position, Assert.Single(crate.Models).Position);
            Assert.Equal(150, crate.PositionY, 0.01f);
            map.Undo();
            Assert.Equal((900f, 0f, index), (marker.Y, marker.RotationX, marker.Effect.Index));
            Assert.False(map.CanUndo);
            return Task.CompletedTask;
        });

    [Fact]
    public void An_object_above_nothing_stays() => Run(
        $"main {{\n{Flat}    chara [07a516] [111111] -model crate -pos 5000 900 100\n}}\n",
        NoMarkers(),
        (map, gcx, _) =>
        {
            var before = gcx.CopyDocument();
            map.SelectItems([Object(map, 5000)]);

            map.DropToGround();

            Assert.Contains("no ground below 1 item", map.Notice);
            Assert.Equal(before, gcx.CopyDocument());
            Assert.False(map.CanUndo);
            return Task.CompletedTask;
        });

    private static void AssertUp(Vector3 expected, Vector3 rotation) =>
        Assert.InRange((Vector3.Normalize(expected) - EulerRotation.ToMatrix(rotation).Row1).Length, 0, 0.001f);
}

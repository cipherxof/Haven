using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Formats;

/// <summary>The collision meshes that objects use, and everything in a GEOM that points to them.</summary>
public sealed class GeomReferenceTests
{
    private const uint First = 0x111111;
    private const uint Last = 0x222222;
    private const uint Added = 0x333333;

    [Theory]
    [InlineData(Endianness.Big)]
    [InlineData(Endianness.Little)]
    public void A_mesh_is_added_without_moving_what_points_to_the_others(Endianness endianness)
    {
        var original = GeomFixtures.Build(endianness, First, Last);
        var source = GeomFixtures.Build(endianness, 0x444444, 0x555555, Added);
        var target = GeomFixtures.Load(original, endianness);
        Assert.Equal(original, GeomFixtures.Save(target, endianness));
        using var stream = new MemoryStream(source);
        var mesh = Assert.IsType<GeoReferenceMesh>(GeomFile.ReadReferenceMesh(stream, endianness, Added));

        target.AddReferenceMesh(mesh);

        var saved = GeomFixtures.Save(target, endianness);
        var result = GeomFixtures.Load(saved, endianness);
        using (var written = new MemoryStream(saved))
        {
            Assert.Equal([First, Added, Last], GeomFile.ReadReferenceHashes(written, endianness));
        }
        Assert.Equal([First, Added, Last], result.GeomRefs.Select(reference => reference.Hash));
        Assert.Equal(
            [0x10, 0x11, 0x10, 0x11, 0x10, 0x13],
            result.GeomRefs.SelectMany(reference => result.GeomRefBlocks[reference]).Select(block => (int)block.Flag));
        Assert.Equal(target.GeomBlocks.Select(block => block.Offset), result.GeomBlocks.Select(block => block.Offset));
        // The first corner of every block tells where it came from.
        Assert.Equal([0, 1, 20, 21, 10, 11], result.GeomRefs.SelectMany(reference => FirstCorners(result, reference)));
        Assert.Equal(99, result.BlockVertexData[Assert.Single(result.GeomBlocksUnk)].Data[0].X);
        Assert.Equal(result.GeomRefs[^1].BlockOffset, GetUser(result).BlockOffset);
        foreach (var reference in result.GeomRefs)
        {
            var blocks = result.GeomRefBlocks[reference];
            Assert.All(blocks, block => Assert.Equal(blocks[^1].Offset + 0x20, block.MaterialOffset));
            Assert.Equal([reference.Hash ^ 0xFF, 0u], result.GeomRefBlockMaterial[blocks[^1]].Materials);
        }

        target.RemoveReferenceMesh(mesh);
        Assert.Equal(original, GeomFixtures.Save(target, endianness));
        target.AddReferenceMesh(mesh);
        Assert.Equal(saved, GeomFixtures.Save(target, endianness));
        Assert.Throws<InvalidOperationException>(() => target.AddReferenceMesh(mesh));
    }

    [Fact]
    public void The_first_mesh_of_a_stage_ends_the_list()
    {
        var target = GeomFixtures.Load(GeomFixtures.Build(Endianness.Big), Endianness.Big);
        using var stream = new MemoryStream(GeomFixtures.Build(Endianness.Big, Added, First));

        target.AddReferenceMesh(GeomFile.ReadReferenceMesh(stream, Endianness.Big, Added)!);

        var result = GeomFixtures.Load(GeomFixtures.Save(target, Endianness.Big), Endianness.Big);
        var blocks = result.GeomRefBlocks[Assert.Single(result.GeomRefs)];
        Assert.Equal([0x10, 0x13], blocks.Select(block => (int)block.Flag));
        Assert.Equal(99, result.BlockVertexData[Assert.Single(result.GeomBlocksUnk)].Data[0].X);
    }

    [Fact]
    public void Meshes_stay_connected_when_the_collision_in_front_of_them_grows()
    {
        var target = GeomFixtures.Load(GeomFixtures.Build(Endianness.Big, First, Last), Endianness.Big);
        var block = target.GeomGroupBlocks.Values.Single().Single();
        target.BlockVertexData[block] = new GeoVertexHeader(new Vector4[7]);

        var result = GeomFixtures.Load(GeomFixtures.Save(target, Endianness.Big), Endianness.Big);

        Assert.Equal(result.GeomRefs[^1].BlockOffset, GetUser(result).BlockOffset);
        Assert.Equal([0, 1, 10, 11], result.GeomRefs.SelectMany(reference => FirstCorners(result, reference)));
        Assert.All(result.GeomRefs.Select(reference => result.GeomRefBlocks[reference]), blocks =>
            Assert.All(blocks, own => Assert.Equal(blocks[^1].Offset + 0x20, own.MaterialOffset)));
    }

    [Fact]
    public void A_mesh_can_be_read_from_a_file_that_is_damaged_elsewhere()
    {
        var data = GeomFixtures.Build(Endianness.Big, First, Last);
        var geometry = GeomFixtures.Load(data, Endianness.Big);
        var groupVertices = geometry.GeomGroupBlocks.Values.Single().Single().VertexOffset;
        var material = geometry.GeomRefBlocks[geometry.GeomRefs[0]][^1].MaterialOffset;
        // This list would take 32 GB.
        data[groupVertices] = 0x7F;
        Assert.Throws<EndOfStreamException>(() => GeomFixtures.Load(data, Endianness.Big));

        using var stream = new MemoryStream(data);
        Assert.Equal(2, GeomFile.ReadReferenceMesh(stream, Endianness.Big, Last)?.Blocks.Count);
        stream.Position = 0;
        Assert.Null(GeomFile.ReadReferenceMesh(stream, Endianness.Big, Added));
        data[material + 1] = 5;
        stream.Position = 0;
        Assert.Throws<InvalidDataException>(() => GeomFile.ReadReferenceMesh(stream, Endianness.Big, First));
    }

    [Theory]
    [InlineData("n001a_tree_a0", 0, 0xCD5C8C)]
    [InlineData("s03a_car05_sk", 1, 0x7F16C4)]
    public void Meshes_are_named_after_their_models(string model, int candidate, uint hash)
    {
        Assert.Equal(hash, CollisionMeshName.GetCandidates(model).ElementAt(candidate));
    }

    private static IEnumerable<int> FirstCorners(GeomFile geometry, GeoPrimRef reference) =>
        geometry.GeomRefBlocks[reference].Select(block => (int)geometry.BlockVertexData[block].Data[0].X);

    private static GeoPrimRef GetUser(GeomFile geometry) =>
        geometry.BlockFaceData[geometry.GeomGroupBlocks.Values.Single().Single()].Single().Ref!.Single();
}

using System.Text;
using System.Text.Json;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Formats;

/// <summary>The rules here were measured on the static collision of the stages of the game.</summary>
public sealed class CollisionCompilerTests
{
    private const float CellWidth = 7000f;

    [Theory]
    [InlineData(Endianness.Big)]
    [InlineData(Endianness.Little)]
    public void Polygons_get_the_normal_and_the_surface_of_their_mesh(Endianness endianness)
    {
        var geometry = Compile(endianness,
            Quad("floor", "attr_0x20A000834 SAND_A CLBR", (0, 0, 0), (0, 0, 1000), (1000, 0, 1000), (1000, 0, 0)),
            Quad("wall", "attr_0x208202830 0x123456 0x228D72.001", (0, 0, 0), (1000, 0, 0), (1000, 1000, 0), (0, 1000, 0)),
            Quad("plain", "attr_0x40", (0, 0, 500), (1000, 0, 500), (1000, 1000, 500), (0, 1000, 500)));

        var polygons = ReadPolygons(geometry).ToDictionary(polygon => polygon.Attribute);
        var floor = polygons[0x20A000834];
        Assert.Equal(new Vector3(0, 1, 0), floor.Normal);
        Assert.Equal(new GeoSurface(Hash("SAND_A"), Hash("CLBR")), floor.Surface);
        Assert.Equal(Hash("floor"), floor.Name);
        var wall = polygons[0x208202830];
        Assert.Equal(new Vector3(0, 0, 1), wall.Normal);
        Assert.Equal(new GeoSurface(0x123456, 0x228D72), wall.Surface);
        Assert.Equal(GeoSurface.Default, polygons[0x40].Surface);
    }

    [Fact]
    public void Records_have_the_layout_that_the_game_reads()
    {
        var geometry = Compile(Endianness.Big,
            Quad("floor", "attr_0x4", (0, 0, 0), (0, 0, 1000), (1000, 0, 1000), (1000, 0, 0)),
            Quad("wall", "attr_0x10", (0, 0, 0), (1000, 0, 0), (1000, 600, 0), (0, 600, 0)));

        var group = Assert.Single(geometry.GeomGroups);
        Assert.Equal(8, group.TypesCount);
        Assert.Equal(10, group.RadixSize);
        var block = Assert.Single(geometry.GeomBlocks);
        Assert.Equal(0x11, block.Flag);
        Assert.Equal(0x14UL, block.Attribute);
        var records = geometry.BlockFaceData[block];
        Assert.Equal(4, records.Count);
        foreach (var record in records.Where(record => record.Poly != null))
        {
            Assert.Equal((0, 0x20, 0x12), (record.Type, record.Field002, record.Field003));
            Assert.Equal((block.VertexOffset - record.Offset) / 0x10, record.Field014);
        }

        var bounds = records.Single(record => record.Field != null && record.Attribute == 0x10);
        Assert.Equal((4, 0x20, 0x04, 0), (bounds.Type, bounds.Field002, bounds.Field003, bounds.Field014));
        var field = bounds.Field![0];
        Assert.Equal(new Vector3(500, 300, 0), new Vector3(field.WorldX, field.WorldY, field.WorldZ));
        Assert.Equal(new Vector3(600, 400, 100), new Vector3(field.SizeX, field.SizeY, field.SizeZ));
        var child = records.Single(record => record.Offset == bounds.Offset + bounds.Child * 0x10);
        Assert.Equal(0x10UL, child.Attribute);
    }

    [Fact]
    public void A_polygon_is_in_every_cell_it_reaches_into()
    {
        var geometry = Compile(Endianness.Big,
            Quad("floor", "attr_0x4", (0, 0, 0), (0, 0, 20000), (20000, 0, 20000), (20000, 0, 0)),
            Quad("crate", "attr_0x10", (8000, 0, 8000), (9000, 0, 8000), (9000, 900, 8000), (8000, 900, 8000)));

        var group = Assert.Single(geometry.GeomGroups);
        Assert.Equal((3, 1, 3), (group.MaxX, group.MaxY, group.MaxZ));
        Assert.Equal(9, ReadPolygons(geometry).Count(polygon => polygon.Attribute == 0x4));
        Assert.Equal(1, ReadPolygons(geometry).Count(polygon => polygon.Attribute == 0x10));
        var cells = geometry.GroupRadixData[group];
        for (var cell = 0; cell < cells.Count; cell++)
        {
            var block = geometry.GeomGroupBlocks[group][cells[cell].Offset + cells[cell].Types[1]];
            var start = geometry.BlockVertexData[block].Data[0];
            Assert.Equal(new Vector4(cell % 3 * CellWidth, 0, cell / 3 * CellWidth, 0), start);
        }
    }

    [Fact]
    public void A_triangle_ends_where_it_starts_and_a_dart_is_not_a_quad()
    {
        var geometry = Compile(Endianness.Big, new Mesh("dart", "attr_0x4",
            [(0, 0, 0), (0, 0, 1000), (200, 0, 200), (1000, 0, 0)],
            [0, 1, 2, 0, 2, 3]));

        var block = Assert.Single(geometry.GeomBlocks);
        var polygons = Assert.Single(geometry.BlockFaceData[block]).Poly!;
        Assert.Equal(2, polygons.Length);
        Assert.All(polygons, polygon => Assert.Equal(polygon.Data[0], polygon.Data[3]));
    }

    [Fact]
    public void A_large_mesh_is_split_into_records_and_blocks_that_fit()
    {
        const int side = 60;

        var geometry = Compile(Endianness.Big, Ground("ground", side));

        Assert.True(geometry.GeomBlocks.Count > 1);
        Assert.All(geometry.BlockFaceData.Values.SelectMany(records => records), record => Assert.True(record.Length <= 32));
        var triangles = ReadPolygons(geometry).Sum(polygon => polygon.Corners.Length - 2);
        Assert.Equal(side * side * 2, triangles);
    }

    [Fact]
    public void Replacing_collision_keeps_the_markers_but_not_the_links_between_the_old_groups()
    {
        var geometry = GeomFixtures.Load(
            GeomFixtures.BuildWithMarkers(Endianness.Big, GeomFixtures.Marker(0x123456, 2, new Vector3(1, 2, 3))),
            Endianness.Big);
        Assert.Single(geometry.GeomBlocksUnk);
        using var gltf = BuildGltf(Quad("floor", "attr_0x4", (0, 0, 0), (0, 0, 1000), (1000, 0, 1000), (1000, 0, 0)));

        GeomMeshExchange.ReplaceCollision(geometry, gltf);

        var reloaded = Reload(geometry);
        Assert.Equal(0x123456, Assert.Single(reloaded.GeoEffects).Name);
        Assert.Single(ReadPolygons(reloaded));
        Assert.Empty(reloaded.GeomBlocksUnk);
        Assert.Equal(geometry.GeomRefs.Select(mesh => mesh.Hash), reloaded.GeomRefs.Select(mesh => mesh.Hash));
        Assert.True(GeoStructureValidator.Validate(reloaded).IsValid);
    }

    [Theory]
    [InlineData(Endianness.Big)]
    [InlineData(Endianness.Little)]
    public void Building_a_map_from_a_file_moves_the_markers_to_the_empties_with_their_names(Endianness endianness)
    {
        var geometry = GeomFixtures.Load(
            GeomFixtures.BuildWithMarkers(endianness,
                GeomFixtures.Marker(Hash("SPAWNS"), 0, Vector3.Zero,
                    GeomFixtures.Marker(Hash("PRP_START_A01"), 4098, new Vector3(1, 2, 3)),
                    GeomFixtures.Marker(Hash("PRP_START_A02"), 4098, new Vector3(4, 5, 6)),
                    GeomFixtures.Marker(Hash("PRP_BOX"), 2, new Vector3(7, 8, 9)),
                    GeomFixtures.Marker(Hash("PRP_BOX"), 2, new Vector3(7, 8, 9)))),
            endianness);
        // A quarter turn around the height, as Blender writes it.
        var turned = new[] { 0f, MathF.Sqrt(0.5f), 0f, MathF.Sqrt(0.5f) };
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.gltf");
        try
        {
            using (var gltf = BuildGltf(
                       [Quad("floor", "attr_0x4", (0, 0, 0), (0, 0, 1000), (1000, 0, 1000), (1000, 0, 0))],
                       new { name = "PRP_START_A01", translation = new[] { 100f, 0f, 200f }, rotation = turned },
                       new { name = "PRP_BOX.001", translation = new[] { 20f, 0f, 0f } },
                       new { name = "PRP_BOX", translation = new[] { 10f, 0f, 0f } },
                       new { name = "PRP_NOWHERE", translation = new[] { 0f, 0f, 0f } },
                       new { name = "my helper", translation = new[] { 0f, 0f, 0f } }))
            {
                File.WriteAllBytes(path, gltf.ToArray());
            }

            var (summary, markers, compiled) = GeomMeshExchange.BuildMap(geometry, path, endianness);

            Assert.Equal((2, 3), (summary.Triangles, markers));
            Assert.Contains("PRP_NOWHERE", Assert.Single(summary.Warnings));
            var saved = GeomFixtures.Load(compiled, endianness);
            Assert.Single(ReadPolygons(saved));
            var placed = Assert.Single(saved.GeoEffects).Children;
            Assert.Equal(
                [new Vector3(100, 0, 200), new Vector3(4, 5, 6), new Vector3(10, 0, 0), new Vector3(20, 0, 0)],
                placed.Select(marker => new Vector3(marker.X, marker.Y, marker.Z)));
            Assert.Equal(MathF.PI / 2, placed[0].RotationY, 4);
            Assert.Equal(0f, placed[1].RotationY);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Changing_the_mesh_of_a_block_keeps_surfaces_and_names_and_updates_normals()
    {
        var geometry = Compile(Endianness.Big,
            Quad("floor", "attr_0x4 SAND_A", (0, 0, 0), (0, 0, 1000), (1000, 0, 1000), (1000, 0, 0)),
            Quad("ice", "attr_0x4 ICED_A", (2000, 0, 0), (2000, 0, 1000), (3000, 0, 1000), (3000, 0, 0)));
        // The ice becomes one steep triangle.
        using var changed = BuildGltf(new Mesh("block_0", "attr_0x4",
            [(0, 0, 0), (0, 0, 1000), (1000, 0, 1000), (1000, 0, 0), (2000, 0, 0), (2000, 0, 1000), (2000, 1000, 0)],
            [0, 1, 2, 0, 2, 3, 4, 6, 5]));

        var summary = GeomMeshExchange.ImportTopology(geometry, changed);

        Assert.Equal(1, summary.UpdatedBlocks);
        var polygons = ReadPolygons(Reload(geometry)).ToDictionary(polygon => polygon.Name);
        Assert.Equal((Hash("SAND_A"), new Vector3(0, 1, 0)), (polygons[Hash("floor")].Surface.Material, polygons[Hash("floor")].Normal));
        Assert.Equal((Hash("ICED_A"), new Vector3(1, 0, 0)), (polygons[Hash("ice")].Surface.Material, polygons[Hash("ice")].Normal));
    }

    [Fact]
    public void A_block_that_gets_too_much_collision_continues_in_other_blocks_of_its_cell()
    {
        const int side = 60;
        var geometry = Compile(Endianness.Big,
            Quad("floor", "attr_0x4 SAND_A", (0, 0, 0), (0, 0, 6000), (6000, 0, 6000), (6000, 0, 0)),
            Quad("far", "attr_0x4 ICED_A", (21500, 0, 0), (21500, 0, 6000), (27000, 0, 6000), (27000, 0, 0)));
        Assert.Equal(2, geometry.GeomBlocks.Count);
        using var changed = BuildGltf(
            Ground("block_0", side),
            Quad("block_1", "attr_0x4", (21500, 0, 0), (21500, 0, 6000), (27000, 0, 6000), (27000, 0, 0)));

        GeomMeshExchange.ImportTopology(geometry, changed);

        var reloaded = Reload(geometry);
        Assert.True(reloaded.GeomBlocks.Count > 2);
        var issues = GeoStructureValidator.Validate(reloaded);
        Assert.True(issues.IsValid, string.Join("\n", issues.Issues));
        var polygons = ReadPolygons(reloaded).ToLookup(polygon => polygon.Name);
        Assert.Equal(side * side * 2, polygons[Hash("floor")].Sum(polygon => polygon.Corners.Length - 2));
        Assert.All(polygons[Hash("floor")], polygon => Assert.Equal(Hash("SAND_A"), polygon.Surface.Material));
        Assert.All(polygons[Hash("far")], polygon => Assert.Equal(Hash("ICED_A"), polygon.Surface.Material));
        Assert.Single(polygons[Hash("far")]);
    }

    [Theory]
    [InlineData("attr_0x4 CONC_Z")]
    [InlineData("attr_0x4 CONC_A PINK")]
    [InlineData("attr_0x4 CONC_A CWHT more")]
    public void A_surface_that_the_game_does_not_have_is_an_error(string material)
    {
        var exception = Assert.Throws<InvalidDataException>(() => GeoSurface.Parse(material));
        Assert.Contains(material, exception.Message);
    }

    private static uint Hash(string name) => HavenStudio.Utils.String.HashString(name);

    private static Mesh Quad(string name, string material, params (float, float, float)[] corners) =>
        new(name, material, corners, [0, 1, 2, 0, 2, 3]);

    /// <summary>Uneven ground of quads with sides of 100 units.</summary>
    private static Mesh Ground(string name, int side)
    {
        var positions = new List<(float, float, float)>();
        var indices = new List<int>();
        for (var z = 0; z <= side; z++)
        {
            for (var x = 0; x <= side; x++)
            {
                positions.Add((x * 100, (x * 7 + z * 13) % 5 * 10, z * 100));
            }
        }
        for (var z = 0; z < side; z++)
        {
            for (var x = 0; x < side; x++)
            {
                var corner = z * (side + 1) + x;
                indices.AddRange([corner, corner + side + 1, corner + side + 2, corner, corner + side + 2, corner + 1]);
            }
        }
        return new Mesh(name, "attr_0x4", [.. positions], [.. indices]);
    }

    private static GeomFile Compile(Endianness endianness, params Mesh[] meshes)
    {
        using var gltf = BuildGltf(meshes);
        var output = new MemoryStream();
        GeomMeshExchange.ImportAsNew(gltf, output, endianness: endianness);
        return new GeomFile(output, endianness);
    }

    private static GeomFile Reload(GeomFile geometry) =>
        GeomFixtures.Load(GeomFixtures.Save(geometry, Endianness.Big), Endianness.Big);

    private static List<StoredPolygon> ReadPolygons(GeomFile geometry)
    {
        var result = new List<StoredPolygon>();
        foreach (var group in geometry.GeomGroups)
        {
            var lists = geometry.GroupMaterialData[group];
            Assert.True(lists.IsValid);
            foreach (var block in geometry.GeomGroupBlocks[group])
            {
                var header = geometry.BlockVertexData[block];
                foreach (var record in geometry.BlockFaceData[block])
                {
                    foreach (var polygon in record.Poly ?? [])
                    {
                        var corners = Enumerable.Range(0, 4)
                            .Select(corner => polygon.Data[corner] | (polygon.Data[4] >> corner * 2 & 3) << 8)
                            .Distinct()
                            .Select(corner => (header.Data[header.VertexStart + corner] + header.Data[0]).Xyz)
                            .ToArray();
                        var (material, colour) = GeoSurface.Unpack(polygon.Attribute);
                        result.Add(new StoredPolygon(
                            record.Name,
                            record.Attribute,
                            header.Data[header.FaceStart + polygon.Data[5]].Xyz,
                            new GeoSurface(lists.Materials[material], lists.Colors[colour]),
                            corners));
                    }
                }
            }
        }
        return result;
    }

    internal static MemoryStream BuildGltf(params Mesh[] meshes) => BuildGltf(meshes, []);

    private static MemoryStream BuildGltf(Mesh[] meshes, params object[] empties)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        var views = new List<object>();
        var accessors = new List<object>();
        void Add(int componentType, string type, int count, Action write)
        {
            var start = buffer.Position;
            write();
            accessors.Add(new { bufferView = views.Count, componentType, count, type });
            views.Add(new { buffer = 0, byteOffset = start, byteLength = buffer.Position - start });
        }
        foreach (var mesh in meshes)
        {
            Add(5126, "VEC3", mesh.Positions.Length, () =>
            {
                foreach (var (x, y, z) in mesh.Positions)
                {
                    writer.Write(x);
                    writer.Write(y);
                    writer.Write(z);
                }
            });
            Add(5125, "SCALAR", mesh.Indices.Length, () => Array.ForEach(mesh.Indices, writer.Write));
        }
        var document = new
        {
            asset = new { version = "2.0" },
            nodes = meshes.Select((mesh, index) => (object)new { name = mesh.Name, mesh = index }).Concat(empties),
            meshes = meshes.Select((_, index) => new
            {
                primitives = new[]
                {
                    new { attributes = new { POSITION = index * 2 }, indices = index * 2 + 1, material = index }
                }
            }),
            materials = meshes.Select(mesh => new { name = mesh.Material }),
            buffers = new[]
            {
                new
                {
                    byteLength = buffer.Length,
                    uri = "data:application/octet-stream;base64," + Convert.ToBase64String(buffer.ToArray())
                }
            },
            bufferViews = views,
            accessors
        };
        return new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(document)));
    }

    internal sealed record Mesh(string Name, string Material, (float, float, float)[] Positions, int[] Indices);

    private sealed record StoredPolygon(
        uint Name, ulong Attribute, Vector3 Normal, GeoSurface Surface, Vector3[] Corners);
}

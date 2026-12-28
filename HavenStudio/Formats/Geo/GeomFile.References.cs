using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;

namespace HavenStudio.Formats.Geo;

/// <summary>A collision mesh that scripts can give to an object, with everything a GEOM stores for it.</summary>
/// <param name="Materials">The headers behind the blocks. Only the last block of a mesh has one.</param>
public sealed record GeoReferenceMesh(
    GeoPrimRef Reference,
    IReadOnlyList<GeoBlock> Blocks,
    IReadOnlyDictionary<GeoBlock, List<Geom>> Faces,
    IReadOnlyDictionary<GeoBlock, GeoVertexHeader> Vertices,
    IReadOnlyDictionary<GeoBlock, GeoMaterialHeader> Materials)
{
    public uint Hash => Reference.Hash;
}

/// <summary>
/// The reference chunk: a list of meshes, a table with the offsets of further blocks, the blocks of all meshes, their
/// data, and those further blocks. Static collision can use a mesh as well, and then stores the offset of its blocks.
/// </summary>
public partial class GeomFile
{
    private const int ReferenceSize = 0x70;
    /// <summary>Set on the last block of a mesh, which has the materials of the mesh behind it.</summary>
    private const byte EndOfReference = 0x01;
    /// <summary>Set on the last block of the whole list of meshes.</summary>
    private const byte EndOfReferences = 0x02;

    /// <summary>Lists the meshes of a GEOM without reading the rest of it.</summary>
    public static IReadOnlyList<uint> ReadReferenceHashes(Stream stream, Endianness endianness)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new EndianBinaryReader(stream, endianness, leaveOpen: true);
        return ReadReferenceList(reader).Select(reference => reference.Hash).ToArray();
    }

    /// <summary>
    /// Reads one mesh, to add it to another GEOM. The rest of the file is not looked at, so it may even be damaged.
    /// Returns null when the file does not have the mesh.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The mesh is damaged, or it uses other meshes, which would be missing in the copy.
    /// </exception>
    public static GeoReferenceMesh? ReadReferenceMesh(Stream stream, Endianness endianness, uint hash)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new EndianBinaryReader(stream, endianness, leaveOpen: true);
        if (ReadReferenceList(reader).FirstOrDefault(reference => reference.Hash == hash) is not { } found)
        {
            return null;
        }

        var blocks = new List<GeoBlock>();
        var faces = new Dictionary<GeoBlock, List<Geom>>();
        var vertices = new Dictionary<GeoBlock, GeoVertexHeader>();
        var materials = new Dictionary<GeoBlock, GeoMaterialHeader>();
        stream.Position = found.BlockOffset;
        while (blocks.Count < found.BlockCount)
        {
            var block = new GeoBlock(reader);
            blocks.Add(block);
            if ((block.Flag & EndOfReference) != 0)
            {
                materials[block] = new GeoMaterialHeader(reader);
            }
        }
        if (materials.Count != 1 || !materials.TryGetValue(blocks[^1], out var header) || !header.IsValid)
        {
            throw new InvalidDataException($"The materials of collision mesh 0x{hash:X6} are damaged.");
        }

        foreach (var block in blocks)
        {
            if (block.FaceOffset > 0)
            {
                stream.Position = block.FaceOffset;
                faces[block] = Enumerable.Range(0, block.GeomCount).Select(_ => new Geom(reader)).ToList();
                if (faces[block].Any(face => face.Ref != null))
                {
                    throw new InvalidDataException($"Collision mesh 0x{hash:X6} is made of other meshes.");
                }
            }
            if (block.VertexOffset > 0)
            {
                stream.Position = block.VertexOffset;
                vertices[block] = new GeoVertexHeader(reader);
            }
        }
        return new GeoReferenceMesh(found, blocks, faces, vertices, materials);
    }

    private static List<GeoPrimRef> ReadReferenceList(EndianBinaryReader reader)
    {
        var references = new List<GeoPrimRef>();
        if (new GeoDef(reader).Chunks.Find(chunk => chunk.Type == (ushort)GeoChunkType.REFS) is not { } chunk)
        {
            return references;
        }
        var stream = reader.BaseStream;
        stream.Position = chunk.DataOffset;
        while (stream.Position + ReferenceSize <= stream.Length)
        {
            var reference = new GeoPrimRef(reader);
            if (reference.BlockCount == 0)
            {
                break;
            }
            references.Add(reference);
        }
        return references;
    }

    public void AddReferenceMesh(GeoReferenceMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (GeomRefs.Any(reference => reference.Hash == mesh.Hash))
        {
            throw new InvalidOperationException($"The GEOM already has collision mesh 0x{mesh.Hash:X6}.");
        }

        // The block that ends the list stays the last one, so the new mesh goes before it.
        var end = GeomRefs.FindIndex(reference =>
            GeomRefBlocks[reference].Any(block => (block.Flag & EndOfReferences) != 0));
        foreach (var block in mesh.Blocks)
        {
            block.Flag = (byte)(block.Flag & ~EndOfReferences);
        }
        var next = end >= 0 ? GeomRefBlocks[GeomRefs[end]][0] : GeomBlocksUnk.FirstOrDefault();
        if (end < 0)
        {
            mesh.Blocks[^1].Flag |= EndOfReferences;
        }

        GeomRefs.Insert(end >= 0 ? end : GeomRefs.Count, mesh.Reference);
        GeomRefBlocks[mesh.Reference] = [.. mesh.Blocks];
        GeomBlocks.InsertRange(next == null ? GeomBlocks.Count : GeomBlocks.IndexOf(next), mesh.Blocks);
        foreach (var block in mesh.Blocks)
        {
            if (mesh.Faces.TryGetValue(block, out var faces))
            {
                BlockFaceData[block] = faces;
            }
            if (mesh.Vertices.TryGetValue(block, out var vertices))
            {
                BlockVertexData[block] = vertices;
            }
            if (mesh.Materials.TryGetValue(block, out var materials))
            {
                GeomRefBlockMaterial[block] = materials;
            }
        }
    }

    /// <summary>Takes a mesh out again that was added with <see cref="AddReferenceMesh"/>.</summary>
    public void RemoveReferenceMesh(GeoReferenceMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (!GeomRefs.Remove(mesh.Reference))
        {
            return;
        }
        GeomRefBlocks.Remove(mesh.Reference);
        foreach (var block in mesh.Blocks)
        {
            GeomBlocks.Remove(block);
            BlockFaceData.Remove(block);
            BlockVertexData.Remove(block);
            GeomRefBlockMaterial.Remove(block);
        }
    }

    private void WriteReferences(EndianBinaryWriter writer)
    {
        var stream = writer.BaseStream;
        var start = stream.Position;
        // Static collision finds a mesh by its offset, so it is looked up before the offsets change.
        var users = FindReferenceUsers();

        WriteReferenceList(writer);
        var blocks = GeomRefs.SelectMany(reference => GeomRefBlocks[reference]).ToList();
        foreach (var reference in GeomRefs)
        {
            var own = GeomRefBlocks[reference];
            // Every block can point to the header behind the last one.
            var moved = (int)stream.Position - own[0].Offset;
            reference.BlockOffset = (int)stream.Position;
            foreach (var block in own)
            {
                if (block.MaterialOffset > 0)
                {
                    block.MaterialOffset += moved;
                }
                WriteBlock(block, writer);
            }
        }
        foreach (var block in blocks.OrderBy(block => block.FaceOffset))
        {
            WriteBlockData(block, writer);
        }

        var links = GeomRefRegionLinks.Offsets;
        var link = 0;
        foreach (var block in GeomBlocksUnk)
        {
            WriteBlock(block, writer);
            WriteBlockData(block, writer);
            link = Array.FindIndex(links, link, offset => offset != 0);
            links[link++] = (uint)block.Offset;
        }

        var end = stream.Position;
        stream.Position = start;
        WriteReferenceList(writer);
        foreach (var (block, uses) in users)
        {
            foreach (var (primitive, reference) in uses)
            {
                primitive.BlockOffset = reference.BlockOffset;
            }
            stream.Position = block.FaceOffset;
            foreach (var face in BlockFaceData[block])
            {
                face.WriteTo(writer);
            }
        }
        stream.Position = end;
    }

    /// <summary>
    /// Removes the shapes that tell the game which groups it has to look at in places where two groups meet. They name
    /// the groups by number, so they are wrong once the groups are others.
    /// </summary>
    private void RemoveGroupLinks()
    {
        foreach (var block in GeomBlocksUnk)
        {
            GeomBlocks.Remove(block);
            BlockFaceData.Remove(block);
            BlockVertexData.Remove(block);
            BlockMaterialData.Remove(block);
        }
        GeomBlocksUnk.Clear();
        Array.Clear(GeomRefRegionLinks.Offsets);
    }

    /// <summary>Removes all static collision, and leaves the markers, routes and collision meshes of objects.</summary>
    internal void RemoveGroups()
    {
        foreach (var block in GeomGroupBlocks.Values.SelectMany(blocks => blocks).ToArray())
        {
            GeomBlocks.Remove(block);
            BlockFaceData.Remove(block);
            BlockVertexData.Remove(block);
            BlockMaterialData.Remove(block);
        }
        GeomGroups.Clear();
        GeomGroupBlocks.Clear();
        GroupMaterialData.Clear();
        GroupRadixData.Clear();
        ShapeBlocks.Clear();
        _ownSurfaces.Clear();
        RemoveGroupLinks();
    }

    private void WriteReferenceList(EndianBinaryWriter writer)
    {
        foreach (var reference in GeomRefs)
        {
            reference.WriteTo(writer);
        }
        GeomRefRegionLinks.WriteTo(writer);
    }

    private Dictionary<GeoBlock, List<(GeoPrimRef Primitive, GeoPrimRef Reference)>> FindReferenceUsers()
    {
        var references = new Dictionary<int, GeoPrimRef>();
        foreach (var reference in GeomRefs)
        {
            references.TryAdd(reference.BlockOffset, reference);
        }
        var users = new Dictionary<GeoBlock, List<(GeoPrimRef, GeoPrimRef)>>();
        foreach (var block in GeomGroupBlocks.Values.SelectMany(blocks => blocks))
        {
            if (!BlockFaceData.TryGetValue(block, out var faces))
            {
                continue;
            }
            foreach (var primitive in faces.SelectMany(face => face.Ref ?? []))
            {
                if (references.TryGetValue(primitive.BlockOffset, out var reference))
                {
                    if (!users.TryGetValue(block, out var uses))
                    {
                        users[block] = uses = [];
                    }
                    uses.Add((primitive, reference));
                }
            }
        }
        return users;
    }
}

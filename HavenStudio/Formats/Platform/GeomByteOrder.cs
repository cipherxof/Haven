using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;

namespace HavenStudio.Formats.Platform;

/// <summary>
/// Changes the byte order of a GEOM. The PS3 and the Arcade version have the same layout. <see cref="Geo.GeomFile"/>
/// cannot do this, because it copies what it does not read.
/// </summary>
/// <remarks>Follows formats/geom.py of the stage converter of savemgo, which gives the files of the PC version.</remarks>
public static class GeomByteOrder
{
    public static byte[] Swap(byte[] data, Endianness from) => new Walker(new SwapMap(data, from)).Walk();

    private sealed class Walker(SwapMap map)
    {
        private readonly HashSet<long> _blocks = [];
        private HashSet<long> _geoms = [];

        public byte[] Walk()
        {
            map.Words(0, 2);
            var count = map.U32(8);
            map.U32(12);
            map.Words(16, 4);
            var chunks = new List<(ushort Type, uint Size, uint Offset)>();
            for (var index = 0; index < count; index++)
            {
                long at = 0x20 + index * 12;
                var type = map.U16(at);
                map.U16(at + 2);
                chunks.Add((type, map.U32(at + 4), map.U32(at + 8)));
            }
            if (chunks.Count == 0)
            {
                return map.Swapped();
            }
            // The bytes up to the first chunk are the same in the files of both games.
            var end = 0x20 + chunks.Count * 12;
            map.Raw(end, chunks.Min(chunk => chunk.Offset) - end);
            foreach (var (type, size, offset) in chunks)
            {
                switch (type)
                {
                    case 0: Groups(offset); break;
                    case 1: References(offset); break;
                    // Ledges.
                    case 5: map.Words(offset, size / 4); break;
                    case 6: Effects(offset, size); break;
                    case 7: Routes(offset, size); break;
                    default: throw new InvalidDataException($"The GEOM has a chunk of the unknown type {type}.");
                }
            }
            return map.Swapped();
        }

        /// <summary>The layout that dots, lines, boxes and fields start with.</summary>
        private void Point(long at)
        {
            map.Words(at, 3);
            map.Halves(at + 0x0C, 2);
            map.Words(at + 0x10, 3);
            map.U32(at + 0x1C);
        }

        private long Material(long at)
        {
            // Where the lists of materials and colors are, and how long they are.
            var (materials, materialCount, colors, colorCount) =
                (map.U8(at), map.U8(at + 1), map.U8(at + 2), map.U8(at + 3));
            var end = at + 4;
            foreach (var (start, size) in new[] { (materials, materialCount), (colors, colorCount) })
            {
                if (size == 0)
                {
                    continue;
                }
                var next = at + (start + 1) * 4;
                while (map.U32(next) != 0)
                {
                    next += 4;
                }
                end = long.Max(end, next + 4);
            }
            return end;
        }

        private void Geom(long at)
        {
            var head = map.U32(at);
            var (count, type, flags) = (head >> 24, (head >> 16) & 0xFF, head & 0xFF);
            var next = map.S32(at + 4);
            map.S32(at + 8);
            var child = map.S32(at + 12);
            map.Words(at + 16, 2);
            map.U64(at + 24);
            var data = at + 0x20;
            switch (head & 7)
            {
                case 0:
                    for (var index = 0; index < count; index++)
                    {
                        Point(data + index * 0x20);
                    }
                    break;
                case 1:
                    for (var index = 0; index < count; index++)
                    {
                        var line = data + index * 0x30;
                        Point(line);
                        map.Words(line + 0x20, 4);
                    }
                    break;
                case 2:
                    for (var index = 0; index < count; index++)
                    {
                        var face = data + index * 8;
                        map.Raw(face, 6);
                        map.U16(face + 6);
                    }
                    if (count % 2 != 0)
                    {
                        map.Raw(data + count * 8, 8);
                    }
                    break;
                case 3:
                    for (var index = 0; index < count; index++)
                    {
                        var box = data + index * 0x60;
                        Point(box);
                        map.Words(box + 0x20, 16);
                    }
                    if (flags == 0x23)
                    {
                        map.Words(data + count * 0x60, 4);
                    }
                    break;
                case 4:
                    Point(data);
                    data += 0x20;
                    if (type != 0 && flags == 0x24)
                    {
                        map.Words(data, 4);
                        data += 0x10;
                    }
                    // Fields of custom maps can have more words. A field with children is followed by them.
                    if (child == 0 && next > 0 && at + next * 0x10L > data)
                    {
                        map.Words(data, (at + next * 0x10L - data) / 4);
                    }
                    break;
                case 5:
                    for (var index = 0; index < count; index++)
                    {
                        Reference(data + index * 0x70);
                    }
                    break;
            }
        }

        private (int Count, long Block) Reference(long at)
        {
            map.Words(at, 3);
            map.U16(at + 0x0C);
            var count = map.U16(at + 0x0E);
            map.Words(at + 0x10, 3);
            map.U32(at + 0x1C);
            map.Words(at + 0x20, 16);
            map.U64(at + 0x60);
            var block = map.S32(at + 0x68);
            map.U32(at + 0x6C);
            return (count, block);
        }

        /// <returns>Where the block ends, after its material list when it has one.</returns>
        private long Block(long at, bool hasMaterial = false)
        {
            var flag = map.U8(at);
            map.U8(at + 1);
            map.Halves(at + 2, 5);
            var vertices = map.S32(at + 12);
            var faces = map.S32(at + 16);
            var material = map.S32(at + 20);
            map.U64(at + 24);
            var end = at + 0x20;
            if (hasMaterial && flag != 0x10)
            {
                end = (Material(end) + 15) & ~15L;
            }
            if (!_blocks.Add(at))
            {
                return end;
            }
            if (!hasMaterial)
            {
                BlockData(vertices, faces, material);
                return end;
            }
            // Custom maps have blocks of objects that point into the middle of the data of the static collision.
            // What was read for that counts, and such a block stays as it is.
            var geoms = new HashSet<long>(_geoms);
            map.Begin();
            try
            {
                BlockData(vertices, faces, material);
                map.Commit();
            }
            catch (InvalidDataException)
            {
                map.Rollback();
                _geoms = geoms;
            }
            return end;
        }

        private void BlockData(long vertices, long faces, long material)
        {
            if (faces > 0 && faces < map.Length)
            {
                GeomList(faces);
            }
            if (vertices > 0 && vertices < map.Length)
            {
                var length = map.S32(vertices);
                map.Words(vertices + 4, 3);
                map.Words(vertices + 16, 4L * length);
            }
            if (material > 0 && material < map.Length)
            {
                Material(material);
            }
        }

        /// <summary>The geoms of a block, along their links to the next one and to their children.</summary>
        private void GeomList(long start)
        {
            var pending = new Stack<long>([start]);
            while (pending.TryPop(out var at))
            {
                if (at <= 0 || at >= map.Length || !_geoms.Add(at))
                {
                    continue;
                }
                Geom(at);
                var next = map.PeekS32(at + 4);
                var child = map.PeekS32(at + 12);
                if (child != 0)
                {
                    pending.Push(at + child * 0x10L);
                }
                if (next != 0)
                {
                    pending.Push(at + next * 0x10L);
                }
            }
        }

        private void Groups(long at)
        {
            var groups = new List<(int Material, long Cells, int Head, short Radix, int Data, int Blocks)>();
            while (true)
            {
                map.Words(at, 3);
                var material = map.S32(at + 0x0C);
                map.Words(at + 0x10, 4);
                var cells = (long)map.S32(at + 0x20) * map.S32(at + 0x24) * map.S32(at + 0x28);
                var head = map.S32(at + 0x2C);
                var flag = map.S32(at + 0x30);
                map.U16(at + 0x34);
                groups.Add((material, cells, head, map.S16(at + 0x36), map.S32(at + 0x38), map.S32(at + 0x3C)));
                at += 0x40;
                if (flag == 1)
                {
                    break;
                }
            }
            foreach (var group in groups)
            {
                for (long cell = 0; cell < group.Cells; cell++)
                {
                    var record = group.Data + cell * group.Radix;
                    map.S16(record);
                    map.Raw(record + 2, group.Radix - 2);
                }
                var count = (group.Head - (group.Blocks - group.Data)) / 32;
                for (var index = 0; index < count; index++)
                {
                    Block(group.Blocks + index * 0x20L);
                }
                if (group.Material > 0)
                {
                    Material(group.Material);
                }
            }
        }

        private void References(long at)
        {
            var references = new List<(int Count, long Block)>();
            while (map.PeekU16(at + 0x0E) != 0)
            {
                references.Add(Reference(at));
                at += 0x70;
            }
            // The record that ends the list is the start of a table of more blocks, which ends at the first block.
            var end = references.Count > 0 ? references.Min(reference => reference.Block) : at + 0x70;
            var links = new List<long>();
            for (var link = at; link < end; link += 4)
            {
                links.Add(map.U32(link));
            }
            foreach (var (count, first) in references)
            {
                var block = first;
                for (var index = 0; index < count; index++)
                {
                    block = Block(block, hasMaterial: true);
                }
            }
            foreach (var link in links.Where(link => link > 0 && link < map.Length))
            {
                Block(link);
            }
        }

        /// <summary>A tree of headers whose last word says where position, rotation and scale are.</summary>
        private void Effects(long start, uint size)
        {
            if (size < 16)
            {
                return;
            }
            var nodes = new List<long>();
            var seen = new HashSet<long>();
            var pending = new Stack<long>([0]);
            while (pending.TryPop(out var node))
            {
                if (!seen.Add(node))
                {
                    continue;
                }
                nodes.Add(node);
                var next = map.PeekS32(start + node);
                var child = map.PeekS32(start + node + 4);
                if (next != 0)
                {
                    pending.Push(node + next);
                }
                if (child != 0)
                {
                    pending.Push(node + child);
                }
            }
            var headers = nodes.SelectMany(node => Enumerable.Range(0, 16).Select(offset => node + offset)).ToHashSet();
            foreach (var node in nodes)
            {
                map.Words(start + node, 3);
                var slots = map.U32(start + node + 12);
                Slot(node, slots & 0x3FF, isRotation: false);
                Slot(node, (slots >> 20) & 0x3FF, isRotation: false);
                Slot(node, (slots >> 10) & 0x3FF, isRotation: true);
            }

            void Slot(long node, uint slot, bool isRotation)
            {
                // A value that runs into the header of another node is left alone.
                if (slot == 0 || Enumerable.Range(0, 8).Any(offset => headers.Contains(node + slot * 8L + offset)))
                {
                    return;
                }
                var at = start + node + slot * 8L;
                if (isRotation)
                {
                    map.Halves(at, 4);
                }
                else
                {
                    map.Words(at, 4);
                }
            }
        }

        /// <summary>A table of records with the offsets of their data, then the data.</summary>
        private void Routes(long start, uint size)
        {
            var end = start + size;
            var data = end;
            for (var at = start; at < data; at += 0x10)
            {
                map.Words(at, 2);
                map.Halves(at + 8, 2);
                var offset = map.U32(at + 12);
                if (offset > start && offset < data)
                {
                    data = offset;
                }
            }
            map.Words(data, (end - data) / 4);
        }
    }
}

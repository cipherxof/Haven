using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;

namespace HavenStudio.Formats.Zon;

/// <summary>Lossless fixed-layout writer. Structural relocation is deliberately capability-gated.</summary>
public static class ZonWriter
{
    public static byte[] Write(ZonFile source, IReadOnlyList<ZonZone> zones)
    {
        if (zones.Count != source.Zones.Count)
            throw new InvalidDataException("Zone creation/deletion requires a verified relocation and external-reference policy.");
        byte[] result = source.ToArray(source.Endianness);
        bool big = source.Endianness == Endianness.Big;
        uint U32(int offset) => big ? BinaryPrimitives.ReadUInt32BigEndian(result.AsSpan(offset, 4)) :
            BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(offset, 4));
        void W32(int offset, uint value)
        {
            if (big) BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(offset, 4), value);
            else BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset, 4), value);
        }
        void W16(int offset, ushort value)
        {
            if (big) BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(offset, 2), value);
            else BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset, 2), value);
        }
        void Vector(int offset, ZonVector value)
        {
            W32(offset, BitConverter.SingleToUInt32Bits(value.X));
            W32(offset + 4, BitConverter.SingleToUInt32Bits(value.Y));
            W32(offset + 8, BitConverter.SingleToUInt32Bits(value.Z));
        }
        int table = checked((int)U32(12));
        // Reject aliased typed regions for edits: updating one entity must not modify another.
        var occupied = new HashSet<int>();
        void Claim(int start, int count)
        {
            for (int i = start; i < checked(start + count); i++)
                if (!occupied.Add(i)) throw new InvalidDataException($"ZON typed regions overlap at 0x{i:X}; editing is unsupported.");
        }
        Claim(0, 16);
        Claim(table, checked(zones.Count * 20));
        for (int z = 0; z < zones.Count; z++)
        {
            var before = source.Zones[z];
            var zone = zones[z];
            if (zone.Nodes.Count != before.Nodes.Count || zone.MapCosts.Count != before.MapCosts.Count ||
                zone.NodeOffset != before.NodeOffset || zone.MapOffset != before.MapOffset || zone.ZoneId != before.ZoneId)
                throw new InvalidDataException("Node/zone reindexing or table relocation is not yet supported; source identities and counts must be retained.");
            bool graphChanged = zone.Nodes.Where((node, index) =>
                node.LinkCount != before.Nodes[index].LinkCount ||
                !node.Links.Take(node.LinkCount).Select(l => (l.LinkId, l.Flags, l.Distance))
                    .SequenceEqual(before.Nodes[index].Links.Take(before.Nodes[index].LinkCount).Select(l => (l.LinkId, l.Flags, l.Distance)))).Any();
            if (graphChanged) zone = zone with { MapCosts = ZonCostBuilder.Build(zone) };
            else if (!zone.MapCosts.SequenceEqual(before.MapCosts) && !zone.MapCosts.SequenceEqual(ZonCostBuilder.Build(zone)))
                throw new InvalidDataException("Edited stored costs do not match the movement graph.");
            Claim(checked((int)zone.NodeOffset), checked(zone.Nodes.Count * 0x84));
            Claim(checked((int)zone.MapOffset), checked(zone.MapCosts.Count * 4));
            W32(table + z * 20 + 4, unchecked((uint)zone.NameHash));
            for (int n = 0; n < zone.Nodes.Count; n++)
            {
                var node = zone.Nodes[n];
                var old = before.Nodes[n];
                if (node.NodeId != old.NodeId || node.ZoneId != old.ZoneId || node.Links.Count != 12)
                    throw new InvalidDataException("Serialized node identities and twelve link slots must be preserved.");
                int offset = checked((int)zone.NodeOffset + n * 0x84);
                result[offset + 3] = node.LinkCount;
                W32(offset + 4, unchecked((uint)node.NameHash));
                W32(offset + 8, node.Flags);
                for (int l = 0; l < 12; l++)
                {
                    var link = node.Links[l];
                    int slot = offset + 12 + l * 8;
                    result[slot] = link.LinkId;
                    result[slot + 1] = link.Padding;
                    W16(slot + 2, link.Flags);
                    W32(slot + 4, unchecked((uint)link.Distance));
                }
                Vector(offset + 0x6C, node.Position);
                Vector(offset + 0x78, node.Size);
            }
            for (int c = 0; c < zone.MapCosts.Count; c++)
                W32(checked((int)zone.MapOffset + c * 4), unchecked((uint)zone.MapCosts[c]));
        }
        using var input = new MemoryStream(result, writable: false);
        _ = ZonFile.Read(input);
        return result;
    }
}

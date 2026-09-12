using System.Buffers.Binary;
using System.Globalization;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;

if (args.Length == 0) { Console.WriteLine("usage: navdump <nv2|zon|hex|geomcoll|geomnodes> [args]"); return 1; }
string cmd = args[0];
switch (cmd)
{
    case "nv2": Nv2(args[1]); return 0;
    case "zon": Zon(args[1]); return 0;
    case "hex": return Hex(args[1], args.Length > 2 ? int.Parse(args[2], NumberStyles.HexNumber) : 0, args.Length > 3 ? int.Parse(args[3]) : 64);
    case "geomcoll": return GeomColl(args[1], args.Length > 2 && args[2] == "le" ? Endianness.Little : Endianness.Big);
    default: return 1;
}

static int Hex(string path, int offset, int count)
{
    byte[] bytes = File.ReadAllBytes(path);
    var span = bytes.AsSpan(offset, Math.Min(count, bytes.Length - offset));
    for (int i = 0; i < span.Length; i += 16)
    {
        int n = Math.Min(16, span.Length - i);
        var row = span.Slice(i, n).ToArray();
        Console.Write($"  {offset + i:X8}: " + string.Join(" ", row.Select(b => b.ToString("X2"))) + $"  | {string.Join("", row.Select(b => b >= 32 && b < 127 ? (char)b : '.'))}|");
        Console.WriteLine();
    }
    return 0;
}

static uint U32(byte[] b, int o, Endianness e) => e == Endianness.Big ? BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(o, 4)) : BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o, 4));
static ushort U16(byte[] b, int o, Endianness e) => e == Endianness.Big ? BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(o, 2)) : BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o, 2));
static int I32(byte[] b, int o, Endianness e) => unchecked((int)U32(b, o, e));
static float F32(byte[] b, int o, Endianness e) => BitConverter.Int32BitsToSingle(I32(b, o, e));
static string F4(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

static int Nv2(string path)
{
    byte[] bytes = File.ReadAllBytes(path);
    var file = Nv2File.Read(new MemoryStream(bytes, writable: false));
    Endianness e = file.Endianness;
    Console.WriteLine($"=== {Path.GetFileName(path)} ({bytes.Length} bytes)");
    Console.WriteLine($"ver=0x{file.Version:X4} flags=0x{file.HeaderFlags:X4} endianness={e} payload={file.DeclaredPayloadSize} r1=0x{file.Reserved1:X8} r2=0x{file.Reserved2:X8}");

    void Chunks(IReadOnlyList<Nv2Chunk> chunks, string indent, int ownerEnd)
    {
        foreach (var chunk in chunks)
        {
            int payload = chunk.Offset + 16;
            Console.WriteLine($"{indent}{chunk.Type} @0x{chunk.Offset:X8} size={chunk.PayloadSize} r1=0x{chunk.Reserved1:X8} r2=0x{chunk.Reserved2:X8}");
            if (chunk.Type == "GROP")
            {
                int p = payload;
                Console.WriteLine($"{indent}  words +0..+8 = 0x{U32(bytes,p,e):X8} 0x{U32(bytes,p+4,e):X8} 0x{U32(bytes,p+8,e):X8}");
                Console.WriteLine($"{indent}  childCount={U16(bytes,p+0x0C,e)} childType={U16(bytes,p+0x0E,e)} first=0x{U32(bytes,p+0x10,e):X8} gid=0x{U32(bytes,p+0x14,e):X8}");
                Console.WriteLine($"{indent}  +0x18=0x{U32(bytes,p+0x18,e):X8} +0x1C=0x{U32(bytes,p+0x1C,e):X8}");
                ushort expN = U16(bytes, p + 0x20, e); uint expOff = U32(bytes, p + 0x24, e);
                ushort rtN = U16(bytes, p + 0x28, e); uint rtOff = U32(bytes, p + 0x2C, e);
                Console.WriteLine($"{indent}  exports n={expN} off=+0x{expOff:X8} routes n={rtN} off=+0x{rtOff:X8}");
                for (int r = 0; r < rtN; r++)
                {
                    int ro = p + checked((int)rtOff) + r * 0x18;
                    Console.WriteLine($"{indent}  route[{r}] flags=0x{U32(bytes,ro,e):X8} nodes={U16(bytes,ro+4,e)} prefix={U16(bytes,ro+6,e)} ptrs=({U32(bytes,ro+8,e):X8},{U32(bytes,ro+12,e):X8},{U32(bytes,ro+16,e):X8},{U32(bytes,ro+20,e):X8})");
                }
                for (int x = 0; x < expN; x++)
                {
                    int xo = p + checked((int)expOff) + x * 0x10;
                    Console.WriteLine($"{indent}  export[{x}] id0=0x{U32(bytes,xo,e):X8} id1=0x{U32(bytes,xo+4,e):X8} flags=0x{U32(bytes,xo+8,e):X8} attr=0x{U32(bytes,xo+12,e):X8}");
                }
            }
            if (chunk.Type == "SBLK")
            {
                int p = payload;
                var words = Enumerable.Range(0, 9).Select(i => $"0x{U32(bytes, p + i * 4, e):X8}({F4(F32(bytes, p + i * 4, e))})").ToArray();
                Console.WriteLine($"{indent}  header: {string.Join(" ", words)}");
            }
            if (chunk.PayloadSize > 0 && chunk.Type == "RREF")
            {
                int cnt = chunk.PayloadSize / 4;
                var vals = Enumerable.Range(0, Math.Min(10, cnt)).Select(i => U32(bytes, payload + i * 4, e)).ToArray();
                Console.WriteLine($"{indent}  first: " + string.Join(" ", vals.Select(v => v.ToString("X8"))));
            }
            if (chunk.PayloadSize > 0 && chunk.Type is "DTBL" or "RFLG" or "RNOD" or "RREF" or "RIDX")
            {
                int stride = chunk.Type == "RFLG" ? 1 : chunk.Type is "DTBL" or "RIDX" ? 2 : 4;
                int n = chunk.PayloadSize / stride;
                long min = long.MaxValue, max = long.MinValue; int nonzero = 0;
                for (int i = 0; i < n; i++)
                {
                    long v = chunk.Type == "RFLG" ? bytes[payload + i] : chunk.Type is "DTBL" or "RIDX" ? U16(bytes, payload + i * 2, e) : U32(bytes, payload + i * 4, e);
                    if (v != 0) nonzero++;
                    if (v < min) min = v; if (v > max) max = v;
                }
                Console.WriteLine($"{indent}  values n={n} nonzero={nonzero} min={min} max={max}");
            }
            if (chunk.Type == "SAFT")
            {
                int rec = chunk.PayloadSize / 0x2C;
                for (int r = 0; r < Math.Min(2, rec); r++)
                    Console.WriteLine($"{indent}  saft[{r}]: " + string.Join(" ", Enumerable.Range(0, 11).Select(i => F4(F32(bytes, payload + r * 0x2C + i * 4, e)))));
                Console.WriteLine($"{indent}  records={rec}");
            }
            if (chunk.Children.Count > 0) Chunks(chunk.Children, indent + "  ", ownerEnd);
        }
    }
    Chunks(file.Chunks, "", bytes.Length);

    foreach (var bsp in file.Bsps)
    {
        int payload = bsp.ChunkOffset + 16;
                int cellCount = bsp.Cells.Count;
        int portals = bsp.Cells.Sum(c => c.Portals.Count);
        Console.WriteLine($"--- BSPN @0x{bsp.ChunkOffset:X8} (group childType={bsp.ChildType}, cells={cellCount})");
        Console.WriteLine($"  header words: 0x{U32(bytes,payload,e):X8} 0x{U32(bytes,payload+4,e):X8} 0x{U32(bytes,payload+8,e):X8} 0x{U32(bytes,payload+0xC,e):X8} 0x{U32(bytes,payload+0x10,e):X8}  (hdr, planes, recOff, idxOff, dataEnd)");
        int planeCount = bsp.Nodes.Count;
        Console.WriteLine($"  planes={planeCount} (one-per-leaf expect {2 * cellCount - 1})");
        var normals = bsp.Nodes.GroupBy(n => (F4(n.Normal.X), F4(n.Normal.Y), F4(n.Normal.Z))).OrderByDescending(g => g.Count()).Take(6).ToList();
        foreach (var g in normals) Console.WriteLine($"  normal {g.Key}: {g.Count()}");
        var leafIds = bsp.Nodes.Where(n => n.LeafId >= 0).Select(n => n.LeafId).ToArray();
        if (leafIds.Length > 0)
        {
            Console.WriteLine($"  leaves={leafIds.Length} distinct={leafIds.Distinct().Count()} min={leafIds.Min()} max={leafIds.Max()}");
            bool treeOk = true;
            foreach (var n in bsp.Nodes)
            {
                if (n.LeafId < 0) { if (n.PositiveChild >= planeCount || n.NegativeChild >= planeCount || n.PositiveChild < 0 || n.NegativeChild < 0) { treeOk = false; break; } }
                else if (n.PositiveChild != -1 || n.NegativeChild != -1) { }
            }
            Console.WriteLine($"  tree children in range: {treeOk}");
        }
        // block index table
        int idxOff = payload + (int)U32(bytes, payload + 0xC, e);
        var blockOffsets = Enumerable.Range(0, cellCount).Select(i => U32(bytes, idxOff + i * 4, e)).ToArray();
        var distinct = blockOffsets.Distinct().Count();
        Console.WriteLine($"  blockIndex: {cellCount} entries, {distinct} distinct blocks");
        long packedOk = 0, sumRecords = 0;
        uint lastCount = 0;
        for (int bi = 0; bi < cellCount; bi++)
        {
            int bo = (int)blockOffsets[bi];
            uint cnt = U32(bytes, payload + bo + 4, e);
            sumRecords += cnt; lastCount = bi == cellCount - 1 ? cnt : lastCount;
            long blockEnd = (long)bo + 0xC + (long)cnt * 0x2C;
            if (bi + 1 < cellCount && blockOffsets[bi + 1] == blockEnd) packedOk++;
        }
        long lastEnd = (long)blockOffsets[cellCount - 1] + 0xC + (long)lastCount * 0x2C;
        Console.WriteLine($"  packing: contiguous={packedOk}/{cellCount - 1} sumRecords={sumRecords} firstBlock=0x{blockOffsets[0]:X} lastBlock=0x{blockOffsets[cellCount - 1]:X} lastEnd=0x{lastEnd:X} dataEnd=0x{U32(bytes, payload + 0x10, e):X} payloadEnd=0x{(U32(bytes, payload + 0x10, e) + 0x14 + 0xF) & ~0xFL:X}");
        var flags = new Dictionary<uint, int>();
        foreach (var cell in bsp.Cells) flags[cell.Flags] = flags.TryGetValue(cell.Flags, out int c) ? c + 1 : 1;
        Console.WriteLine($"  cellFlags: " + string.Join(" ", flags.OrderByDescending(kv => kv.Value).Select(kv => $"0x{kv.Key:X8}x{kv.Value}")));
        var pflags = new Dictionary<uint, int>(); var pattrs = new Dictionary<uint, int>();
        float hwMin = float.MaxValue, hwMax = float.MinValue, hMin = float.MaxValue, hMax = float.MinValue;
        uint firstNode = file.Groups.FirstOrDefault(g => g.Chunk.Children.Any(c => c.Offset == bsp.ChunkOffset))?.FirstNodeId ?? 0;
        int destOutOfRange = 0;
        foreach (var cell in bsp.Cells) foreach (var portal in cell.Portals)
        {
            pflags[portal.Flags] = pflags.TryGetValue(portal.Flags, out int c) ? c + 1 : 1;
            pattrs[portal.Attributes] = pattrs.TryGetValue(portal.Attributes, out int cc) ? cc + 1 : 1;
            if (portal.HalfWidth < hwMin) hwMin = portal.HalfWidth; if (portal.HalfWidth > hwMax) hwMax = portal.HalfWidth;
            if (portal.Height < hMin) hMin = portal.Height; if (portal.Height > hMax) hMax = portal.Height;
            if (portal.DestinationId < firstNode || portal.DestinationId >= firstNode + cellCount) destOutOfRange++;
        }
        Console.WriteLine($"  portals={portals} flags: " + string.Join(" ", pflags.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"0x{kv.Key:X8}x{kv.Value}")));
        Console.WriteLine($"  attrs: " + string.Join(" ", pattrs.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"0x{kv.Key:X8}x{kv.Value}")));
        Console.WriteLine($"  halfWidth [{hwMin:0.##} .. {hwMax:0.##}] height [{hMin:0.##} .. {hMax:0.##}] destOutOfRange={destOutOfRange} (first=0x{firstNode:X8} cells={cellCount})");
        if (cellCount > 0)
        {
            var cell = bsp.Cells.First(c => c.Portals.Count > 0);
            Console.WriteLine($"  sample cell#{cell.Index} flags=0x{cell.Flags:X8} opaque={cell.OpaqueHeader} portals={cell.Portals.Count}");
            foreach (var portal in cell.Portals.Take(4))
                Console.WriteLine($"    dest=0x{portal.DestinationId:X8} flags=0x{portal.Flags:X8} attr=0x{portal.Attributes:X8} pos=({F4(portal.Position.X)},{F4(portal.Position.Y)},{F4(portal.Position.Z)}) dir=({F4(portal.Direction.X)},{F4(portal.Direction.Y)},{F4(portal.Direction.Z)}) hw={F4(portal.HalfWidth)} h={F4(portal.Height)}");
        }
        var planes = bsp.Nodes.Where(n => n.LeafId < 0).Take(4);
        foreach (var n in planes)
            Console.WriteLine($"  plane +{n.PositiveChild} -{n.NegativeChild} n=({F4(n.Normal.X)},{F4(n.Normal.Y)},{F4(n.Normal.Z)}) d={F4(n.Distance)}");
    }
    return 0;
}

static int Zon(string path)
{
    byte[] bytes = File.ReadAllBytes(path);
    var file = ZonFile.Read(new MemoryStream(bytes, writable: false));
    Console.WriteLine($"=== {Path.GetFileName(path)} ({bytes.Length} bytes) ver=0x{file.Version:X8} endianness={file.Endianness} declared={file.DeclaredSize}");
    foreach (var zone in file.Zones)
    {
        int links = zone.Nodes.Sum(n => n.LinkCount);
        int maxLinks = zone.Nodes.Max(n => (int)n.LinkCount);
        int minCost = zone.MapCosts.Count > 0 ? zone.MapCosts.Min() : 0;
        int maxCost = zone.MapCosts.Count > 0 ? zone.MapCosts.Max() : 0;
        var pos = zone.Nodes.Select(n => n.Position).ToList();
        Console.WriteLine($"zone id={zone.ZoneId} hash=0x{zone.NameHash:X8} nodes={zone.Nodes.Count} links={links} maxLinks={maxLinks} costs={zone.MapCosts.Count} costRange=[{minCost},{maxCost}]");
        if (pos.Count > 0)
            Console.WriteLine($"  pos range x=[{pos.Min(p => p.X):0.##},{pos.Max(p => p.X):0.##}] y=[{pos.Min(p => p.Y):0.##},{pos.Max(p => p.Y):0.##}] z=[{pos.Min(p => p.Z):0.##},{pos.Max(p => p.Z):0.##}]");
        if (zone.Nodes.Count > 0)
        {
            var n = zone.Nodes[0];
            Console.WriteLine($"  node0 id={n.NodeId} zid={n.ZoneId} links={n.LinkCount} hash=0x{n.NameHash:X8} flags=0x{n.Flags:X8} size=({n.Size.X:0.##},{n.Size.Y:0.##},{n.Size.Z:0.##})");
        }
    }
    return 0;
}

static int GeomColl(string path, Endianness endian)
{
    byte[] bytes = File.ReadAllBytes(path);
    using var stream = new MemoryStream(bytes, writable: false);
    var geometry = new GeomFile(stream, endian);
    int total = 0, coll = 0, floorTri = 0, collF14 = 0, floorF14Low = 0, f14LowCount = 0;
    var candColl = new int[16];
    var candCollF14 = new int[8];
    var nonZeroBytes = new int[4];
    var hist64 = new Dictionary<ulong, int>();
    var histLow = new Dictionary<uint, int>();
    var histF14Low = new Dictionary<uint, int>();
    var histF14 = new Dictionary<uint, int>();
    float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
    foreach (var block in geometry.GeomBlocks)
    {
        if (!geometry.BlockVertexData.TryGetValue(block, out var vertices) ||
            !geometry.BlockFaceData.TryGetValue(block, out var faces) ||
            !GeomMeshDecoder.TryDecodeBlock(vertices, faces, out var mesh)) continue;
        total += mesh.TriangleCount;
        for (int i = 0; i < mesh.TriangleCount; i++)
        {
            var primitive = faces[mesh.PrimitiveIndices[i]];
            uint f14 = unchecked((uint)primitive.Field014);
            for (int shift = 0; shift < 64; shift += 4)
                if ((primitive.Attribute & (0x30uL << shift)) != 0) candColl[shift / 4]++;
            for (int shift = 0; shift < 32; shift += 4)
            {
                uint pair = (f14 >> shift) & 0x30u;
                if (pair != 0) candCollF14[shift / 4]++;
                if (((f14 >> shift) & 0xFFu) != 0) nonZeroBytes[shift / 8]++;
            }
            if ((f14 & 0xFFu) != 0) f14LowCount++;
            if ((primitive.Attribute & 0x30uL) != 0) coll++;
            if ((f14 & 0x30u) != 0) collF14++;
            if (((f14 & 0xFFu) & 4) != 0) floorF14Low++;
            if ((primitive.Attribute & 0x4uL) != 0) floorTri++;
            hist64[primitive.Attribute] = hist64.TryGetValue(primitive.Attribute, out int c64) ? c64 + 1 : 1;
            uint low = unchecked((uint)(primitive.Attribute & 0xFFu));
            histLow[low] = histLow.TryGetValue(low, out int c) ? c + 1 : 1;
            histF14Low[f14 & 0xFFu] = histF14Low.TryGetValue(f14 & 0xFFu, out int c2) ? c2 + 1 : 1;
            histF14[f14] = histF14.TryGetValue(f14, out int c3) ? c3 + 1 : 1;
            for (int j = 0; j < 3; j++)
            {
                int k = (int)mesh.Indices[i * 3 + j] * 3;
                float x = mesh.Positions[k], y = mesh.Positions[k + 1], z = mesh.Positions[k + 2];
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
                if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
            }
        }
    }
    Console.WriteLine($"=== {Path.GetFileName(path)} blocks={geometry.GeomBlocks.Count} tris={total}");
    Console.WriteLine($"  (u64Attr&0x30)={coll}  (F14&0x30)={collF14}  floorBit0x4_u64={floorTri}  floor0x4_f14low={floorF14Low}  f14LowNonZero={f14LowCount}");
    Console.WriteLine($"  u64 bit-pair(0x30<<shift) counts: " + string.Join(" ", Enumerable.Range(0, 16).Where(s => candColl[s] > 0).Select(s => $"b{s*4}-{s*4+1}:{candColl[s]}")));
    Console.WriteLine($"  F14 byte-pair counts: " + string.Join(" ", Enumerable.Range(0, 8).Where(s => candCollF14[s] > 0).Select(s => $"b{s*4}-{s*4+1}:{candCollF14[s]}")));
    Console.WriteLine($"  F14 non-zero bytes b0..b3: " + string.Join(" ", Enumerable.Range(0, 4).Select(i => nonZeroBytes[i].ToString())));
    Console.WriteLine($"  u64Attr top16: " + string.Join(" ", hist64.OrderByDescending(kv => kv.Value).Take(16).Select(kv => $"0x{kv.Key:X16}x{kv.Value}")));
    Console.WriteLine($"  u64Attr lowbyte top12: " + string.Join(" ", histLow.OrderByDescending(kv => kv.Value).Take(12).Select(kv => $"0x{kv.Key:X2}x{kv.Value}")));
    Console.WriteLine($"  F14 full top12: " + string.Join(" ", histF14.OrderByDescending(kv => kv.Value).Take(12).Select(kv => $"0x{kv.Key:X8}x{kv.Value}")));
    Console.WriteLine($"  F14 lowbyte top12: " + string.Join(" ", histF14Low.OrderByDescending(kv => kv.Value).Take(12).Select(kv => $"0x{kv.Key:X2}x{kv.Value}")));
    Console.WriteLine($"  bbox x=[{minX:0.##},{maxX:0.##}] y=[{minY:0.##},{maxY:0.##}] z=[{minZ:0.##},{maxZ:0.##}]");
    return 0;
}

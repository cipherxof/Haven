using HavenStudio.Extensions;

namespace HavenStudio.Formats.Platform;

/// <summary>Changes the byte order of a .ptl file of a stage.</summary>
/// <remarks>Follows formats/ptl.py of the stage converter of savemgo.</remarks>
public static class PtlByteOrder
{
    public static byte[] Swap(byte[] data, Endianness from)
    {
        var map = new SwapMap(data, from);
        map.Raw(0, 4);
        map.Words(0x10, 8);
        var header = new long[8];
        for (var index = 0; index < header.Length; index++)
        {
            header[index] = map.U32(0x10 + index * 4);
        }
        var (bCount, cCount, bOffset, cOffset) = (header[0], header[1], header[2], header[3]);
        var (dCount, dOffset, eCount, eOffset) = (header[4], header[5], header[6], header[7]);

        var lists = 0x30 + bCount * 16;
        map.Words(0x30, bCount * 4);
        map.Halves(lists, (bOffset - lists) / 2);
        for (long index = 0; index < bCount; index++)
        {
            var at = bOffset + index * 16;
            map.Raw(at, 4);
            map.Words(at + 4, 3);
        }
        for (long index = 0; index < cCount; index++)
        {
            var at = cOffset + index * 16;
            map.Halves(at, 4);
            map.Words(at + 8, 2);
        }
        map.Words(dOffset, dCount * 4);
        map.Words(eOffset, eCount * 4);
        return map.Swapped();
    }
}

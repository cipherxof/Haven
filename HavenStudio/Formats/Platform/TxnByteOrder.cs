using HavenStudio.Extensions;

namespace HavenStudio.Formats.Platform;

/// <summary>Changes the byte order of a .txn texture list.</summary>
/// <remarks>Follows formats/txn.py of the stage converter of savemgo.</remarks>
public static class TxnByteOrder
{
    public static byte[] Swap(byte[] data, Endianness from)
    {
        var map = new SwapMap(data, from);
        map.Words(0, 8);
        var (imageCount, images) = (map.PeekS32(0x08), map.PeekS32(0x0C));
        var (infoCount, infos) = (map.PeekS32(0x10), map.PeekS32(0x14));
        for (var index = 0; index < imageCount; index++)
        {
            long at = images + index * 0x10L;
            map.Halves(at, 4);
            map.Words(at + 8, 2);
        }
        for (var index = 0; index < infoCount; index++)
        {
            long at = infos + index * 0x30L;
            map.Words(at, 3);
            map.Halves(at + 12, 4);
            map.Words(at + 20, 7);
        }
        return map.Swapped();
    }
}

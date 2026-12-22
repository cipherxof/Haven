using System.Collections.Generic;
using HavenStudio.Extensions;

namespace HavenStudio.Formats.Platform;

/// <summary>Changes the byte order of a .vlm file, the volumes of a stage.</summary>
/// <remarks>Follows formats/vlm.py of the stage converter of savemgo.</remarks>
public static class VlmByteOrder
{
    public static byte[] Swap(byte[] data, Endianness from)
    {
        var map = new SwapMap(data, from);
        map.Raw(0, 4);
        map.Words(4, 2);
        var count = map.U32(12);
        var pending = new Stack<long>();
        for (var index = 0; index < count; index++)
        {
            long at = 0x10 + index * 0x30;
            map.Words(at, 10);
            pending.Push(at + 0x28 + map.U32(at + 0x28));
            // The game fills these slots for its pointers when it runs.
            map.Raw(at + 0x2C, 4);
        }
        var seen = new HashSet<long>();
        while (pending.TryPop(out var box))
        {
            if (!seen.Add(box))
            {
                continue;
            }
            map.Words(box, 8);
            var next = map.U32(box + 0x20);
            map.U32(box + 0x24);
            map.U16(box + 0x28);
            var planes = map.U16(box + 0x2A);
            map.Raw(box + 0x2C, 4);
            map.Words(box + 0x30, planes * 8);
            if (next != 0)
            {
                pending.Push(box + 0x20 + next);
            }
        }
        return map.Swapped();
    }
}

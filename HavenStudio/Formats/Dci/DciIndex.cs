using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Dld;

namespace HavenStudio.Formats.Dci;

/// <summary>
/// The .dci files of a stage as the game reads them: they count for all .dld and .dlz files, and the first one that
/// names a level of a texture list decides about it.
/// </summary>
public sealed class DciIndex(IReadOnlyList<DciFile> files)
{
    public DciEntry? Find(uint listHash, DldPriority level) => files
        .SelectMany(file => file.Entries)
        .FirstOrDefault(entry => entry.ListHash == listHash && entry.Level == (ushort)level);

    /// <summary>Makes a place for new data of an image and returns the number that its entry needs.</summary>
    /// <param name="usedNumbers">The numbers of the entries that the list has with this level.</param>
    public int AddImage(uint listHash, DldPriority level, int imageIndex, IEnumerable<uint> usedNumbers)
    {
        if (Find(listHash, level) is not { } entry || !entry.HasTable && entry.Offset != DciEntry.DropAll)
        {
            return imageIndex;
        }
        var used = usedNumbers.ToArray();
        if (!entry.HasTable)
        {
            // A table brings back every entry that it does not name.
            foreach (var other in used)
            {
                entry.Set(other, -1);
            }
        }
        var number = entry.Aliases.Select(alias => (uint)alias.EntryNumber).Concat(used).DefaultIfEmpty().Max() + 1;
        entry.Set(number, imageIndex);
        return (int)number;
    }
}

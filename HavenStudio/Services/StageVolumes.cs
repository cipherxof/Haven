using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Extensions;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Services;

/// <summary>
/// The .vlm files of a stage. The game looks up there in which group of the collision a position is, and with volumes
/// for groups that do not exist, players fall through the floor.
/// </summary>
internal static class StageVolumes
{
    private const string Extension = ".vlm";
    /// <summary>Volumes with this in front of their name are for sounds. Stages with one group have them, too.</summary>
    private const string SoundPrefix = "sd_";
    private const int HeaderSize = 0x10;
    private const int SizeOffset = 4;
    private const int CountOffset = 12;

    private static ReadOnlySpan<byte> Magic => "vlm\0"u8;

    /// <summary>Works out how the volumes have to change for collision that is one group now.</summary>
    /// <param name="groupsBefore">How many groups the collision had.</param>
    public static VolumeUpdate UpdateForOneGroup(IWorkspaceCatalog stage, int groupsBefore)
    {
        ArgumentNullException.ThrowIfNull(stage);
        // Archives of updates can have the same volumes again.
        var files = stage.Snapshot!.WithExtension(Extension)
            .Where(file => !file.Name.StartsWith(SoundPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(file => (file.Path, Count: ReadCount(stage.ReadAllBytes(file.Path), stage.Endianness)))
            .ToArray();
        var changes = files
            .Where(file => file.Count > 0)
            .Select(file => new WorkspaceChange(file.Path, BuildEmpty(stage.Endianness)))
            .ToArray();
        if (changes.Length > 0)
        {
            var names = changes.Select(change => change.Path.FileName).Distinct(StringComparer.OrdinalIgnoreCase);
            return new VolumeUpdate(changes, Notice:
                $"The collision is one group now, so Haven emptied {string.Join(" and ", names)}, as in the stages of the game with one group.");
        }
        return new VolumeUpdate([], Warning: groupsBefore <= 1 || files.Any(file => file.Count == 0)
            ? null
            : $"The stage had {groupsBefore} collision groups and now has one, but no .vlm file was found that could be " +
              "emptied. If the stage has one, replace it with the empty one of a stage with one group, or players fall " +
              "through the floor.");
    }

    /// <summary>
    /// A file without volumes is only the header. All stages of MGO2 and of the Arcade version with one group of
    /// collision have exactly these bytes.
    /// </summary>
    private static byte[] BuildEmpty(Endianness byteOrder)
    {
        var data = new byte[HeaderSize];
        Magic.CopyTo(data);
        if (byteOrder == Endianness.Big)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(SizeOffset), HeaderSize);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(SizeOffset), HeaderSize);
        }
        return data;
    }

    /// <summary>The number of volumes, or null when this is not a .vlm file of the byte order.</summary>
    private static uint? ReadCount(byte[] data, Endianness byteOrder)
    {
        return data.Length >= HeaderSize && data.AsSpan().StartsWith(Magic) && Read(SizeOffset) == data.Length
            ? Read(CountOffset)
            : null;

        uint Read(int offset) => byteOrder == Endianness.Big
            ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset))
            : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    }
}

/// <param name="Notice">What was done, for the user.</param>
/// <param name="Warning">What the user has to do.</param>
internal sealed record VolumeUpdate(IReadOnlyList<WorkspaceChange> Changes, string? Notice = null, string? Warning = null);

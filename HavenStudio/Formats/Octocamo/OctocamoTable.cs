using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;

namespace HavenStudio.Formats.Octocamo;

/// <summary>
/// The camo table of a stage (.octt), which says what OctoCamo copies from a collision polygon: the material decides
/// the muscle suit pattern, the colour the cloth. The registry of the stage (.octl) names the patterns and materials
/// that the table may use.
/// </summary>
public sealed class OctocamoTable
{
    private const uint Version = 3;
    private const int ColourStart = 16;
    private const int ColourSize = 48;
    private const int RowStart = 0x610;
    private const int RowSize = 16;
    private const int Capacity = 32;

    private readonly byte[] _data;
    private readonly Dictionary<uint, uint> _patterns = [];
    private readonly HashSet<uint> _ambiguous = [];
    private readonly Dictionary<uint, Vector3> _colours = [];
    private readonly HashSet<uint> _registeredPatterns = [];
    private readonly HashSet<uint> _registeredMaterials = [];

    /// <exception cref="InvalidDataException">The files are not a camo table and its registry.</exception>
    public OctocamoTable(byte[] table, byte[]? registry)
    {
        ArgumentNullException.ThrowIfNull(table);
        _data = table.ToArray();
        if (_data.Length < RowStart || Read(_data, 0) != Version)
        {
            throw new InvalidDataException("This version of OctoCamo table is not supported.");
        }
        var rows = Read(_data, 4);
        var colours = Read(_data, 8);
        if (rows > Capacity || colours > Capacity || RowStart + rows * RowSize > _data.Length)
        {
            throw new InvalidDataException("The OctoCamo table has impossible counts.");
        }

        for (var index = 0; index < colours; index++)
        {
            var offset = ColourStart + index * ColourSize;
            _colours[Read(_data, offset)] =
                new Vector3(ReadFloat(offset + 16), ReadFloat(offset + 20), ReadFloat(offset + 24));
        }
        for (var row = 0; row < rows; row++)
        {
            var material = Read(_data, RowStart + row * RowSize);
            var pattern = Read(_data, RowStart + row * RowSize + 4);
            // A table may have a material twice. Which of two different rows the game uses is not known.
            if (material == 0 || _ambiguous.Contains(material))
            {
                continue;
            }
            if (!_patterns.TryAdd(material, pattern) && _patterns[material] != pattern)
            {
                _patterns.Remove(material);
                _ambiguous.Add(material);
            }
        }

        if (registry != null)
        {
            var patterns = registry.Length < 16 ? -1L : Read(registry, 4);
            var materials = registry.Length < 16 ? -1L : Read(registry, 8);
            if (patterns < 0 || 16 + (patterns + materials) * 4 > registry.Length)
            {
                throw new InvalidDataException("The OctoCamo registry is too short.");
            }
            _registeredPatterns.UnionWith(Enumerable.Range(0, (int)patterns).Select(i => Read(registry, 16 + i * 4)));
            _registeredMaterials.UnionWith(
                Enumerable.Range((int)patterns, (int)materials).Select(i => Read(registry, 16 + i * 4)));
        }
    }

    /// <summary>The patterns that rows of the table use.</summary>
    public IEnumerable<uint> UsedPatterns => _patterns.Values.Where(pattern => pattern != 0).Distinct();

    /// <summary>The pattern of a material, or 0 when the table does not say.</summary>
    public uint GetPattern(uint material) => _patterns.GetValueOrDefault(material);

    public bool IsAmbiguous(uint material) => _ambiguous.Contains(material);
    public bool TryGetColour(uint colour, out Vector3 rgb) => _colours.TryGetValue(colour, out rgb);
    public bool CanUsePattern(uint pattern) => _registeredPatterns.Contains(pattern);
    public bool CanMap(uint material) => _registeredMaterials.Contains(material) && !_ambiguous.Contains(material);

    /// <summary>The bytes of a table in which a material has another pattern. The table keeps its size.</summary>
    /// <param name="usedMaterials">The materials of the collision, whose rows are never given to another one.</param>
    /// <exception cref="InvalidOperationException">The table cannot say this.</exception>
    public byte[] WithPattern(uint material, uint pattern, IReadOnlySet<uint> usedMaterials)
    {
        if (!CanMap(material) || !CanUsePattern(pattern))
        {
            throw new InvalidOperationException(
                "The registry of the stage does not allow this pattern for this material.");
        }
        var data = _data.ToArray();
        var rows = (int)Read(data, 4);
        var all = Enumerable.Range(0, rows);
        var row = all.FirstOrDefault(i => Read(data, RowStart + i * RowSize) == material, -1);
        if (row < 0)
        {
            row = all.FirstOrDefault(i => !usedMaterials.Contains(Read(data, RowStart + i * RowSize)), -1);
        }
        if (row < 0)
        {
            row = rows;
            if (row >= Capacity || RowStart + (row + 1) * RowSize > data.Length ||
                data.AsSpan(RowStart + row * RowSize, RowSize).ContainsAnyExcept((byte)0))
            {
                throw new InvalidOperationException("The camo table of this stage has no free row.");
            }
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), rows + 1);
        }
        var offset = RowStart + row * RowSize;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), material);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset + 4), pattern);
        // What the other eight bytes of a row mean is not known, so they stay. Most tables of the game have values there.
        return data;
    }

    private float ReadFloat(int offset) => BinaryPrimitives.ReadSingleBigEndian(_data.AsSpan(offset));

    private static uint Read(byte[] data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
}

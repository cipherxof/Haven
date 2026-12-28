using System;
using System.Collections.Generic;
using System.IO;
using HavenStudio.Extensions;

namespace HavenStudio.Formats.Geo;

public class GeoMaterialHeader
{
    public byte MaterialOffset;
    public byte MaterialSize;
    public byte ColorOffset;
    public byte ColorSize;
    public List<uint> Materials = new List<uint>();
    public List<uint> Colors = new List<uint>();

    /// <summary>Makes a header from lists without their end markers.</summary>
    public GeoMaterialHeader(IEnumerable<uint> materials, IEnumerable<uint> colors)
    {
        Materials.AddRange(materials);
        Materials.Add(0);
        Colors.AddRange(colors);
        Colors.Add(0);
        Measure();
    }

    public GeoMaterialHeader(EndianBinaryReader reader)
    {
        var matStart = reader.BaseStream.Position;
        var data = reader.ReadUInt32();
        var bytes = BitConverter.GetBytes(data);

        if (reader.Endianness != Endianness.Big)
        {
            Array.Reverse(bytes);
        }

        MaterialOffset = bytes[3];
        MaterialSize = bytes[2];
        ColorOffset = bytes[1];
        ColorSize = bytes[0];

        if (MaterialSize > 0)
        {
            reader.BaseStream.Seek(matStart + ((MaterialOffset + 1) * 4), SeekOrigin.Begin);

            while (true)
            {
                var mat = reader.ReadUInt32();
                Materials.Add(mat);

                if (mat == 0)
                    break;
            }
        }

        if (ColorSize > 0)
        {
            reader.BaseStream.Seek(matStart + ((ColorOffset + 1) * 4), SeekOrigin.Begin);

            while (true)
            {
                var color = reader.ReadUInt32();
                Colors.Add(color);

                if (color == 0)
                    break;
            }
        }
    }

    /// <summary>False when the lists are not where a header has them, so this is probably something else.</summary>
    public bool IsValid => MaterialOffset == 0 && ColorOffset == MaterialSize &&
                           MaterialSize == Materials.Count && ColorSize == Colors.Count;

    /// <summary>Has to run after a list got longer or shorter.</summary>
    internal void Measure()
    {
        MaterialSize = checked((byte)Materials.Count);
        ColorOffset = MaterialSize;
        ColorSize = checked((byte)Colors.Count);
    }

    public void WriteTo(EndianBinaryWriter writer)
    {
        writer.Write(MaterialOffset);
        writer.Write(MaterialSize);
        writer.Write(ColorOffset);
        writer.Write(ColorSize);

        foreach (var mat in Materials)
        {
            writer.Write(mat);
        }

        foreach (var color in Colors)
        {
            writer.Write(color);
        }

        int padding = (16 - ((int)writer.BaseStream.Position % 16));
        if (padding != 16)
            writer.Write(new byte[padding]);
    }
}
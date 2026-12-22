using System;
using HavenStudio.Extensions;

namespace HavenStudio.Formats.Geo;

public class Geom
{
    public int Offset;

    public enum Primitive
    {
        GEO_DOT = 0, // 0x20
        GEO_LINE = 1, // 0x30
        GEO_POLY = 2, // 0x10
        GEO_BOX = 3, // 0x30
        GEO_FIELD = 4, // 0x20
        GEO_REF = 5, // 0x70
        GEO_UNKNOWN = 6
    }

    public byte Length;
    public byte Type;
    public byte Field002;
    public byte Field003;
    public int Next;
    public int Prev;
    public int Child;
    public uint Name;
    public int Field014;
    public ulong Attribute;
    public byte[] Data;

    public uint Flag;

    public GeoPrimDot[]? Dot;
    public GeoPrimLine[]? Line;
    public GeoPrimField[]? Field;
    public GeoPrimBox[]? Box;
    public GeoPrimPoly[]? Poly;
    public GeoPrimRef[]? Ref;

    public Geom()
    {
        Data = [];
    }

    public Geom(EndianBinaryReader reader)
    {
        var pos = reader.BaseStream.Position;
        Offset = checked((int)pos);

        // One packed 32-bit value, so its bytes are reversed in the little-endian (Arcade) files.
        Flag = reader.ReadUInt32();
        Length = (byte)(Flag >> 24);
        Type = (byte)(Flag >> 16);
        Field002 = (byte)(Flag >> 8);
        Field003 = (byte)Flag;
        Next = reader.ReadInt32();
        Prev = reader.ReadInt32();
        Child = reader.ReadInt32();
        Name = reader.ReadUInt32();
        Field014 = reader.ReadInt32();
        Attribute = reader.ReadUInt64();
        Data = new byte[0];

        Primitive primType = GetPrimType();

        switch (primType)
        {
            case Primitive.GEO_DOT:
                Dot = new GeoPrimDot[Length];

                for (int i = 0; i < Length; i++)
                {
                    Dot[i] = new GeoPrimDot(reader);
                }

                break;
            case Primitive.GEO_LINE:
                Line = new GeoPrimLine[Length];

                for (int i = 0; i < Length; i++)
                {
                    Line[i] = new GeoPrimLine(reader);
                }

                break;
            case Primitive.GEO_POLY:
                Poly = new GeoPrimPoly[Length];

                for (int i = 0; i < Length; i++)
                {
                    Poly[i] = new GeoPrimPoly(reader);
                }

                if (Length % 2 == 1)
                {
                    Data = reader.ReadBytes(8);
                }

                break;
            case Primitive.GEO_BOX:
                Box = new GeoPrimBox[Length];

                for (int i = 0; i < Length; i++)
                {
                    Box[i] = new GeoPrimBox(reader);
                }

                if (Field003 == 0x23)
                {
                    Data = reader.ReadBytes(0x10);
                }

                break;
            case Primitive.GEO_FIELD:
                Field = new GeoPrimField[1];
                Field[0] = new GeoPrimField(reader);

                if (Type != 0 && Field003 == 0x24)
                {
                    Data = reader.ReadBytes(0x10);
                }

                break;
            case Primitive.GEO_REF:
                Ref = new GeoPrimRef[Length];

                for (int i = 0; i < Length; i++)
                {
                    Ref[i] = new GeoPrimRef(reader);

                    if (Ref[i].BlockOffset == 0 && Ref[i].Hash != 0)
                    {
                        if (Field003 == 0x5)
                        {
                            //Field003 = 0x4;
                        }
                    }
                }

                break;
            case Primitive.GEO_UNKNOWN:
            default:
                break;
        }
    }

    public int GetSize()
    {
        var primType = GetPrimType();
        var primTypeSize = new int[] { 0x20, 0x30, 0x08, 0x30, 0x20, 0x70, 0x00 };
        return primTypeSize[(int)primType] + Data.Length;
    }

    public Primitive GetPrimType()
    {
        uint primType = Flag & 0x7;

        if (primType >= 0 && primType <= 5)
            return (Primitive)primType;

        return Primitive.GEO_UNKNOWN;
    }

    public void WriteTo(EndianBinaryWriter writer)
    {
        writer.Write((uint)Length << 24 | (uint)Type << 16 | (uint)Field002 << 8 | Field003);
        writer.Write(Next);
        writer.Write(Prev);
        writer.Write(Child);
        writer.Write(Name);
        writer.Write(Field014);
        writer.Write(Attribute);

        Primitive primType = GetPrimType();

        switch (primType)
        {
            case Primitive.GEO_DOT:
                for (int i = 0; i < Length; i++)
                {
                    Dot?[i].WriteTo(writer);
                }

                break;
            case Primitive.GEO_LINE:
                for (int i = 0; i < Length; i++)
                {
                    Line?[i].WriteTo(writer);
                }

                break;
            case Primitive.GEO_POLY:
                for (int i = 0; i < Length; i++)
                {
                    Poly?[i].WriteTo(writer);
                }

                break;
            case Primitive.GEO_BOX:
                for (int i = 0; i < Length; i++)
                {
                    Box?[i].WriteTo(writer);
                }

                break;
            case Primitive.GEO_FIELD:
                Field?[0].WriteTo(writer);
                break;
            case Primitive.GEO_REF:
                for (int i = 0; i < Length; i++)
                {
                    Ref?[i].WriteTo(writer);
                }

                break;
            default:
                break;
        }

        writer.Write(Data);
    }
}

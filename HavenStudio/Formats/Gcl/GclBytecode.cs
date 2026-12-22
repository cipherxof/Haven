using System;
using System.Collections.Generic;
using System.IO;

namespace HavenStudio.Formats.Gcl;

/// <summary>Bytecode differences between the games that share the GCX container.</summary>
public sealed record GclDialect(string Name, bool HasOptionCodes, bool CallsByHash)
{
    /// <summary>MGS4, Metal Gear Online 2 and Metal Gear Arcade.</summary>
    public static readonly GclDialect Mgs4 = new("mgs4", HasOptionCodes: true, CallsByHash: false);
    /// <summary>MGS3 and the first Metal Gear Online. Options are a letter without a name hash.</summary>
    public static readonly GclDialect Mgs3 = new("mgs3", HasOptionCodes: false, CallsByHash: false);
    /// <summary>Peace Walker. Procs are called by name hash.</summary>
    public static readonly GclDialect PeaceWalker = new("pw", HasOptionCodes: true, CallsByHash: true);

    public static GclDialect? Find(string name) => name switch
    {
        "mgs4" => Mgs4,
        "mgs3" => Mgs3,
        "pw" => PeaceWalker,
        _ => null
    };
}

/// <summary>Reads bytecode into nodes. The high half of each tag byte selects the kind of value.</summary>
public ref struct GclBytecodeReader(ReadOnlySpan<byte> data, int position, GclDialect dialect)
{
    private const int MaximumDepth = 512;

    private readonly ReadOnlySpan<byte> _data = data;
    private readonly GclDialect _dialect = dialect;
    private int _depth;

    public int Position { get; private set; } = position;

    /// <summary>Reads values up to <paramref name="end"/>, which must fall between two values.</summary>
    public List<GclNode> ReadSequence(int end)
    {
        var nodes = ReadBody(end, out var overrun);
        return overrun == 0 ? nodes : throw new GclException($"A value runs past the end of its block at 0x{end:X}.");
    }

    public GclNode ReadValue()
    {
        var start = Position;
        var tag = ReadByte();
        if (tag >= 0xC0)
        {
            return GclNode.Small((tag & 0x3F) - 1);
        }

        switch (tag & 0xF0)
        {
            case 0x00:
                return ReadLiteral(tag, start);
            case 0x10 or 0x20:
                Position = start;
                long code = 0;
                for (var index = 0; index < 4; index++)
                {
                    code = code << 8 | ReadByte();
                }
                return new GclNode
                {
                    Kind = GclKind.Variable,
                    Value = code,
                    Body = (tag & 0xF0) == 0x20 ? [ReadNested(), ReadNested()] : []
                };
            case 0x40:
                if ((tag & 0xF) != 15)
                {
                    return new GclNode { Kind = GclKind.Argument, Value = tag & 0xF, Data = [tag] };
                }
                var number = ReadByte();
                return new GclNode { Kind = GclKind.Argument, Value = number + 15, Data = [tag, number] };
            case 0x90:
                return new GclNode { Kind = GclKind.Local, Value = tag };
            case 0xA0 or 0xB0:
                return GclNode.Operator(tag);
            default:
                return ReadContainer(tag, start);
        }
    }

    private GclNode ReadLiteral(byte tag, int start)
    {
        switch (tag)
        {
            case 0:
                return GclNode.End();
            case 7:
                return new GclNode { Kind = GclKind.String, Data = ReadBytes(ReadByte()) };
            case 13:
                return new GclNode { Kind = GclKind.Array, Value = ReadLittleEndian(3), Type = ReadByte() };
            case GclLiteral.Proc when _dialect.CallsByHash:
                return GclNode.Literal(GclLiteral.Proc, ReadLittleEndian(3), GclProcMark.Hash);
            case GclLiteral.Vector:
                return new GclNode { Kind = GclKind.Literal, Type = tag, Data = ReadBytes(12) };
        }

        var size = GclLiteral.Size(tag);
        if (size == 0)
        {
            throw new GclException($"Unknown literal type 0x{tag:X} at 0x{start:X}.");
        }
        var value = ReadLittleEndian(size);
        return GclNode.Literal(tag, tag switch
        {
            GclLiteral.Short => (short)value,
            GclLiteral.Int => (int)value,
            _ => value
        });
    }

    private GclNode ReadContainer(byte tag, int start)
    {
        var width = int.Max(0, (tag & 0xF) - 12);
        var size = width == 0 ? tag & 0xF : (int)ReadLittleEndian(width);
        var end = Position + size;
        if (end > _data.Length)
        {
            throw new GclException($"A block runs past the end of the file at 0x{start:X}.");
        }
        if (++_depth > MaximumDepth)
        {
            throw new GclException($"Blocks are nested too deeply at 0x{start:X}.");
        }

        GclNode node;
        int shortfall;
        List<GclNode> body;
        switch (tag & 0xF0)
        {
            case 0x30:
                body = ReadBody(end, out shortfall);
                node = new GclNode { Kind = GclKind.Expression, SizeWidth = width, Body = body, Shortfall = shortfall };
                break;
            case 0x50:
                var letter = ReadByte();
                var optionCode = _dialect.HasOptionCodes ? ReadLittleEndian(3) : 0;
                body = ReadBody(end, out shortfall);
                node = new GclNode
                {
                    Kind = GclKind.Option,
                    SizeWidth = width,
                    Letter = letter,
                    HasCode = _dialect.HasOptionCodes,
                    Value = optionCode,
                    Body = body,
                    Shortfall = shortfall
                };
                break;
            case 0x60:
                var command = ReadLittleEndian(3);
                int argumentSize = ReadByte();
                var isWide = (argumentSize & 0x80) != 0;
                if (isWide)
                {
                    argumentSize = (argumentSize & 0x7F) << 8 | ReadByte();
                }
                var arguments = ReadBody(Position + argumentSize, out var argumentShortfall);
                body = ReadBody(end, out shortfall);
                node = new GclNode
                {
                    Kind = GclKind.Command,
                    Offset = start,
                    SizeWidth = width,
                    Value = command,
                    ArgumentsWide = isWide,
                    Arguments = arguments,
                    ArgumentShortfall = argumentShortfall,
                    Body = body,
                    Shortfall = shortfall
                };
                break;
            case 0x70:
                var proc = ReadLittleEndian(_dialect.CallsByHash ? 3 : 2);
                body = ReadBody(end, out shortfall);
                node = new GclNode
                {
                    Kind = GclKind.Call,
                    SizeWidth = width,
                    Value = proc,
                    Mark = _dialect.CallsByHash ? GclProcMark.Hash : GclProcMark.Number,
                    Body = body,
                    Shortfall = shortfall
                };
                break;
            default:
                body = ReadBody(end, out shortfall);
                node = new GclNode { Kind = GclKind.Block, SizeWidth = width, Body = body, Shortfall = shortfall };
                break;
        }
        _depth--;
        return node;
    }

    private GclNode ReadNested()
    {
        if (++_depth > MaximumDepth)
        {
            throw new GclException($"Values are nested too deeply at 0x{Position:X}.");
        }
        var node = ReadValue();
        _depth--;
        return node;
    }

    /// <summary>The original compiler declares a few blocks too short, so the last value may run past the end.</summary>
    private List<GclNode> ReadBody(int end, out int overrun)
    {
        var nodes = new List<GclNode>();
        while (Position < end)
        {
            nodes.Add(ReadValue());
        }
        overrun = Position - end;
        return nodes;
    }

    private byte ReadByte() => Position < _data.Length
        ? _data[Position++]
        : throw new GclException($"Read past the end of the file at 0x{Position:X}.");

    private byte[] ReadBytes(int count)
    {
        if (count > _data.Length - Position)
        {
            throw new GclException($"Read past the end of the file at 0x{Position:X}.");
        }
        var bytes = _data.Slice(Position, count).ToArray();
        Position += count;
        return bytes;
    }

    private long ReadLittleEndian(int count)
    {
        long value = 0;
        for (var index = 0; index < count; index++)
        {
            value |= (long)ReadByte() << (8 * index);
        }
        return value;
    }
}

/// <summary>Writes nodes back to bytecode.</summary>
public static class GclBytecodeWriter
{
    public const int MaximumStringLength = 255;

    public static byte[] Write(GclNode node)
    {
        var output = new MemoryStream(node.Length);
        Write(output, node);
        return output.ToArray();
    }

    public static byte[] Write(IEnumerable<GclNode> nodes)
    {
        var output = new MemoryStream();
        foreach (var node in nodes)
        {
            Write(output, node);
        }
        return output.ToArray();
    }

    public static void Write(Stream output, GclNode node)
    {
        switch (node.Kind)
        {
            case GclKind.End:
                output.WriteByte(0);
                break;
            case GclKind.Small:
                output.WriteByte((byte)(0xC0 | (int)(node.Value + 1)));
                break;
            case GclKind.Local or GclKind.Operator:
                output.WriteByte((byte)node.Value);
                break;
            case GclKind.Argument:
                output.Write(node.Data);
                break;
            case GclKind.String:
                if (node.Data.Length > MaximumStringLength)
                {
                    throw new GclException("A string is longer than 254 bytes. Use a resource for longer text.");
                }
                output.WriteByte(7);
                output.WriteByte((byte)node.Data.Length);
                output.Write(node.Data);
                break;
            case GclKind.Array:
                output.WriteByte(13);
                WriteLittleEndian(output, node.Value, 3);
                output.WriteByte((byte)node.Type);
                break;
            case GclKind.Literal:
                output.WriteByte((byte)node.Type);
                if (node.Type == GclLiteral.Vector)
                {
                    output.Write(node.Data);
                }
                else
                {
                    WriteLittleEndian(output, node.Value, node.Length - 1);
                }
                break;
            case GclKind.Variable:
                for (var shift = 24; shift >= 0; shift -= 8)
                {
                    output.WriteByte((byte)(node.Value >> shift));
                }
                WriteAll(output, node.Body);
                break;
            case GclKind.Expression:
                WriteSize(output, node, 0x30);
                WriteAll(output, node.Body);
                break;
            case GclKind.Block:
                WriteSize(output, node, 0x80);
                WriteAll(output, node.Body);
                break;
            case GclKind.Option:
                WriteSize(output, node, 0x50);
                output.WriteByte(node.Letter);
                if (node.HasCode)
                {
                    WriteLittleEndian(output, node.Value, 3);
                }
                WriteAll(output, node.Body);
                break;
            case GclKind.Call:
                if (node.Mark == GclProcMark.Unresolved)
                {
                    throw new GclException($"@proc{node.Value} was not resolved to a proc name.");
                }
                WriteSize(output, node, 0x70);
                WriteLittleEndian(output, node.Value, node.Mark == GclProcMark.Hash ? 3 : 2);
                WriteAll(output, node.Body);
                break;
            case GclKind.Command:
                WriteSize(output, node, 0x60);
                WriteLittleEndian(output, node.Value, 3);
                var size = node.ArgumentsLength - node.ArgumentShortfall;
                if (size > 0x7FFF)
                {
                    throw new GclException($"A command has too many arguments ({size} bytes).");
                }
                if (node.ArgumentsWide || size > 0x7F)
                {
                    output.WriteByte((byte)(0x80 | size >> 8));
                }
                output.WriteByte((byte)size);
                WriteAll(output, node.Arguments);
                WriteAll(output, node.Body);
                break;
        }
    }

    private static void WriteSize(Stream output, GclNode node, int tag)
    {
        var size = node.BodyLength - node.Shortfall;
        if (size is < 0 or > 0xFFFFFF)
        {
            throw new GclException($"A block has an invalid size of {size} bytes.");
        }
        var width = int.Max(node.SizeWidth, GclNode.SizeFieldWidth(size));
        if (width == 0)
        {
            output.WriteByte((byte)(tag | size));
            return;
        }
        output.WriteByte((byte)(tag | (12 + width)));
        WriteLittleEndian(output, size, width);
    }

    private static void WriteAll(Stream output, List<GclNode> nodes)
    {
        foreach (var node in nodes)
        {
            Write(output, node);
        }
    }

    private static void WriteLittleEndian(Stream output, long value, int count)
    {
        for (var index = 0; index < count; index++)
        {
            output.WriteByte((byte)(value >> (8 * index)));
        }
    }
}

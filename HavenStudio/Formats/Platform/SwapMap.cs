using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using HavenStudio.Extensions;

namespace HavenStudio.Formats.Platform;

/// <summary>
/// Turns a file into the other byte order. A walker reads the file in its own order and every field that it reads is
/// remembered, then turned around. Bytes that no walker reads stay as they are, which is right for byte arrays, text
/// and padding. Unlike a reader and a writer, this keeps what nobody knows the meaning of.
/// </summary>
internal sealed class SwapMap(byte[] data, Endianness order)
{
    private readonly bool _isBig = order == Endianness.Big;
    private readonly Dictionary<long, int> _fields = [];
    private List<long>? _journal;

    public int Length => data.Length;

    public byte U8(long offset)
    {
        Claim(offset, 1);
        return data[offset];
    }

    public ushort U16(long offset)
    {
        Claim(offset, 2);
        return PeekU16(offset);
    }

    public short S16(long offset) => unchecked((short)U16(offset));

    public uint U32(long offset)
    {
        Claim(offset, 4);
        return unchecked((uint)PeekS32(offset));
    }

    public int S32(long offset) => unchecked((int)U32(offset));

    public void U64(long offset) => Claim(offset, 8);

    public void Halves(long offset, long count)
    {
        for (long index = 0; index < count; index++)
        {
            Claim(offset + index * 2, 2);
        }
    }

    public void Words(long offset, long count)
    {
        for (long index = 0; index < count; index++)
        {
            Claim(offset + index * 4, 4);
        }
    }

    public void Raw(long offset, long count)
    {
        for (long index = 0; index < count; index++)
        {
            Claim(offset + index, 1);
        }
    }

    /// <summary>Reads a value without saying that it is a field.</summary>
    public ushort PeekU16(long offset)
    {
        var bytes = Slice(offset, 2);
        return _isBig ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    }

    public int PeekS32(long offset)
    {
        var bytes = Slice(offset, 4);
        return _isBig ? BinaryPrimitives.ReadInt32BigEndian(bytes) : BinaryPrimitives.ReadInt32LittleEndian(bytes);
    }

    /// <summary>The fields read from now on can be forgotten again with <see cref="Rollback"/>.</summary>
    public void Begin() => _journal = [];

    public void Commit() => _journal = null;

    public void Rollback()
    {
        foreach (var offset in _journal!)
        {
            _fields.Remove(offset);
        }
        _journal = null;
    }

    public byte[] Swapped()
    {
        var result = (byte[])data.Clone();
        foreach (var (offset, width) in _fields)
        {
            if (width > 1)
            {
                result.AsSpan((int)offset, width).Reverse();
            }
        }
        return result;
    }

    private ReadOnlySpan<byte> Slice(long offset, int width) => offset >= 0 && offset + width <= data.Length
        ? data.AsSpan((int)offset, width)
        : throw new InvalidDataException($"A field at 0x{offset:X} is outside the file.");

    private void Claim(long offset, int width)
    {
        _ = Slice(offset, width);
        if (!_fields.TryGetValue(offset, out var known))
        {
            _journal?.Add(offset);
            _fields.Add(offset, width);
        }
        else if (known != width)
        {
            throw new InvalidDataException($"The field at 0x{offset:X} is read with {known} and {width} bytes.");
        }
    }
}

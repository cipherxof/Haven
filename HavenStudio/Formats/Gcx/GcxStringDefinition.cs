using System;
using System.Text;

namespace HavenStudio.Formats.Gcx;

public class GcxStringDefinition
{
    private string? _value;
    private byte[]? _data;

    public int Type { get; set; }
    public int Offset { get; set; }
    public int Index { get; set; }

    public GcxScript? Script { get; set; }
    public string? Value
    {
        get => _value;
        set
        {
            _value = value;
            _data = null;
        }
    }

    /// <summary>
    /// The stored bytes of a string. Japanese scripts hold EUC-JP text, which Value cannot show, so the original bytes
    /// are written back unless Value is changed.
    /// </summary>
    public ReadOnlySpan<byte> Data => _data ??= Encoding.UTF8.GetBytes(_value ?? string.Empty);

    public void SetData(ReadOnlySpan<byte> data)
    {
        _value = Encoding.UTF8.GetString(data);
        _data = data.ToArray();
    }

    public GcxStringDefinition(int type, int offset)
    {
        Type = type;
        Offset = offset;
    }

    public static GcxStringDefinition FromPacked(int def)
    {
        int type = (int)((uint)def >> 24);
        int offset = def & 0x00FF_FFFF;
        return new GcxStringDefinition(type, offset);
    }
}
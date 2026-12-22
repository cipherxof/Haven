using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using HavenStudio.Formats.Geo;

namespace HavenStudio.Editors;

/// <summary>One named collision attribute bit, shown as a toggle chip.</summary>
public sealed class CollisionAttributeFlag : INotifyPropertyChanged
{
    private readonly CollisionAttributeFlags _owner;

    internal CollisionAttributeFlag(CollisionAttributeFlags owner, GeoCollisionAttributeDefinition definition)
    {
        _owner = owner;
        Flag = definition.Flag;
        DisplayName = definition.DisplayName;
    }

    public ulong Flag { get; }
    public string DisplayName { get; }
    public string ToolTip => $"0x{Flag:X}";

    public bool IsSet
    {
        get => (_owner.Value & Flag) != 0;
        set
        {
            if (IsSet != value)
            {
                _owner.Toggle(Flag);
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSet)));
}

/// <summary>
/// Presents a collision attribute mask as its 33 named bits. Bits without a name are kept
/// as they are, because a chip only ever flips its own bit.
/// </summary>
public sealed class CollisionAttributeFlags : INotifyPropertyChanged, IDisposable
{
    private readonly INotifyPropertyChanged _source;
    private readonly Func<ulong> _read;
    private readonly Action<ulong> _write;

    public CollisionAttributeFlags(INotifyPropertyChanged source, Func<ulong> read, Action<ulong> write)
    {
        _source = source;
        _read = read;
        _write = write;
        Flags = GeoCollisionAttributes.Definitions
            .Select(definition => new CollisionAttributeFlag(this, definition))
            .ToArray();
        _source.PropertyChanged += OnSourceChanged;
    }

    public IReadOnlyList<CollisionAttributeFlag> Flags { get; }
    public ulong Value => _read();
    public string RawText
    {
        get => $"0x{Value:X}";
        set
        {
            var text = value.Trim();
            var parsed = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? ulong.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number)
                : ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number);
            if (parsed && number != Value)
            {
                _write(number);
            }
            // Puts the current value back after unreadable input.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RawText)));
        }
    }
    public string Summary => string.Create(
        CultureInfo.InvariantCulture,
        $"{Flags.Count(flag => flag.IsSet)} of {Flags.Count}");

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Toggle(ulong flag) => _write(Value ^ flag);

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(CollisionBlockViewModel.AttributeText) or null or ""))
        {
            return;
        }
        foreach (var flag in Flags)
        {
            flag.Notify();
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RawText)));
    }

    public void Dispose() => _source.PropertyChanged -= OnSourceChanged;
}

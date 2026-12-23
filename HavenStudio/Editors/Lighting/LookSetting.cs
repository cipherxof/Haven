using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Media;
using Avalonia3DControl.Rendering;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcl;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.Lighting;

/// <summary>What a setting does with its new numbers.</summary>
public interface ILookEditor
{
    /// <summary>Shows the numbers on the map. The script stays as it is.</summary>
    void Preview(LookSetting setting, IReadOnlyList<int> numbers);

    /// <summary>Writes the numbers to the script as one step that can be undone.</summary>
    void Change(LookSetting setting, IReadOnlyList<int> numbers);
}

/// <summary>A value that a script command gives the look of a stage. Scripts only have whole numbers.</summary>
public abstract class LookSetting : INotifyPropertyChanged
{
    private readonly ILookEditor _editor;
    private readonly int _count;
    private readonly Func<StageLook, float[]?> _otherwise;
    private int[] _numbers = [];
    private int[]? _preview;
    private bool _isInScript;

    /// <param name="option">The option of the command that has the numbers.</param>
    /// <param name="count">How many numbers the option needs at least.</param>
    /// <param name="otherwise">The numbers that the game uses without the option. Null when they are not known.</param>
    protected LookSetting(
        ILookEditor editor, string label, string toolTip, string option, int count, Func<StageLook, float[]?> otherwise)
    {
        _editor = editor;
        Label = label;
        ToolTip = toolTip;
        Option = option;
        _count = count;
        _otherwise = otherwise;
    }

    public string Label { get; }
    public string ToolTip { get; }
    public string Option { get; }

    /// <summary>Whether the value is that of another setting of the section when the script leaves the option out.</summary>
    public bool FollowsAnother { get; init; }

    /// <summary>The kind of the command that has the option.</summary>
    public uint Command { get; private set; }
    public bool IsAvailable { get; private set; }
    public bool CanEdit { get; private set; }

    protected IReadOnlyList<int> Numbers => _preview ?? _numbers;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <param name="look">The look that the command is a part of.</param>
    internal void Read(ScriptCommand? command, StageLook look)
    {
        var option = GclNames.Hash(Option);
        var numbers = command == null ? null : command.ReadNumbers(option, _count) ?? _otherwise(look);
        _preview = null;
        _numbers = numbers?.Select(number => (int)MathF.Round(number)).ToArray() ?? [];
        Command = command?.Kind ?? 0;
        IsAvailable = numbers != null;
        _isInScript = command?.Has(option) == true;
        CanEdit = IsAvailable && command!.CanWrite(option);
        if (IsAvailable)
        {
            OnRead();
        }
        NotifyChanged();
    }

    /// <summary>What gives this setting the value that it has in another look. Null when nothing has to change.</summary>
    internal LookChange? FindChange(LookSetting other)
    {
        if (!CanEdit || !other.IsAvailable)
        {
            return null;
        }
        // A value that follows another one changes with it, so being equal now is not enough.
        var isSame = FollowsAnother && !_isInScript
            ? !other._isInScript
            : other._numbers.SequenceEqual(_numbers.Take(other._numbers.Length));
        return isSame ? null : new LookChange(Command, Option, other._numbers);
    }

    /// <summary>Writes what was only shown until now.</summary>
    public void Commit()
    {
        if (_preview is not { } numbers)
        {
            return;
        }
        if (numbers.SequenceEqual(_numbers))
        {
            _preview = null;
            NotifyChanged();
            return;
        }
        _editor.Change(this, numbers);
    }

    protected virtual void OnRead()
    {
    }

    protected void Preview(int[] numbers)
    {
        if (CanEdit && !numbers.SequenceEqual(Numbers))
        {
            _preview = numbers;
            _editor.Preview(this, numbers);
        }
        NotifyChanged();
    }

    protected void Change(int[] numbers)
    {
        if (CanEdit && !numbers.SequenceEqual(_numbers))
        {
            _editor.Change(this, numbers);
        }
    }

    protected virtual void NotifyChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <param name="Index">Which number of the option it is.</param>
public sealed class LookNumber(
    ILookEditor editor,
    string label,
    string toolTip,
    string option,
    int count,
    int index,
    Func<StageLook, float[]?> otherwise) : LookSetting(editor, label, toolTip, option, count, otherwise)
{
    public int Value
    {
        get => IsAvailable ? Numbers[index] : 0;
        set
        {
            if (IsAvailable)
            {
                var numbers = Numbers.ToArray();
                numbers[index] = value;
                Change(numbers);
            }
        }
    }
}

/// <summary>A value that a slider changes. The map follows it, and the script gets the value where it stops.</summary>
public sealed class LookSlider(
    LookSetting setting, string label, string toolTip, double minimum, double maximum, Func<double> read, Action<double> preview)
    : INotifyPropertyChanged
{
    public string Label { get; } = label;
    public string ToolTip { get; } = toolTip;
    public double Minimum { get; } = minimum;
    public double Maximum => Math.Max(maximum, Value);
    public bool CanEdit => setting.CanEdit;

    public double Value
    {
        get => Math.Round(read(), 1);
        set
        {
            if (value != Value && double.IsFinite(value))
            {
                preview(Math.Clamp(value, Minimum, Maximum));
                setting.Commit();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Preview(double value)
    {
        value = Math.Round(value);
        if (value != Value)
        {
            preview(value);
        }
    }

    public void Commit() => setting.Commit();

    internal void NotifyChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>
/// The direction of a light. Scripts have it as a vector for the sun and as two angles for the light from all around.
/// </summary>
public sealed class LookDirection : LookSetting
{
    private const float VectorLength = 1000;

    private readonly bool _isVector;
    private double _height;
    private double _around;

    public LookDirection(
        ILookEditor editor, string label, string toolTip, string option, bool isVector, Func<StageLook, Vector3> otherwise)
        : base(editor, label, toolTip, option, isVector ? 3 : 2, look => ToNumbers(otherwise(look), isVector))
    {
        _isVector = isVector;
        Height = new LookSlider(
            this,
            "Height °",
            "90 is straight down and 0 is level. Below 0 the light comes from below.",
            -90,
            90,
            () => _height,
            value => Turn(value, _around));
        Around = new LookSlider(
            this,
            "Around °",
            "Turns the light around the stage. It makes no difference when the light goes straight down.",
            -180,
            180,
            () => _around,
            value => Turn(_height, value));
    }

    public LookSlider Height { get; }
    public LookSlider Around { get; }

    protected override void OnRead()
    {
        // A light that goes straight down does not say how far it is turned, so what the user chose stays.
        if (Compose().SequenceEqual(Numbers))
        {
            return;
        }
        (_height, _around) = _isVector
            ? ToAngles(new Vector3(Numbers[0], Numbers[1], Numbers[2]))
            : Numbers[0] is >= -90 and <= 90 && Numbers[1] is >= -180 and <= 180
                ? (Numbers[0], Numbers[1])
                : ToAngles(ToVector(Numbers[0], Numbers[1]));
    }

    protected override void NotifyChanged()
    {
        base.NotifyChanged();
        Height.NotifyChanged();
        Around.NotifyChanged();
    }

    private void Turn(double height, double around)
    {
        (_height, _around) = (height, around);
        Preview(Compose());
    }

    private int[] Compose()
    {
        int[] numbers = _isVector
            ? ToNumbers(ToVector(_height, _around), isVector: true).Select(number => (int)MathF.Round(number)).ToArray()
            : [(int)Math.Round(_height), (int)Math.Round(_around)];
        return [.. numbers, .. Numbers.Skip(numbers.Length)];
    }

    private static float[] ToNumbers(Vector3 direction, bool isVector)
    {
        if (isVector)
        {
            return [direction.X * VectorLength, direction.Y * VectorLength, direction.Z * VectorLength];
        }
        var (height, around) = ToAngles(direction);
        return [(float)height, (float)around];
    }

    private static Vector3 ToVector(double height, double around)
    {
        var (down, turn) = (MathHelper.DegreesToRadians(height), MathHelper.DegreesToRadians(around));
        return new Vector3(
            (float)(Math.Cos(down) * Math.Sin(turn)), (float)-Math.Sin(down), (float)(Math.Cos(down) * Math.Cos(turn)));
    }

    private static (double Height, double Around) ToAngles(Vector3 direction)
    {
        if (direction.LengthSquared == 0)
        {
            return (90, 0);
        }
        direction.Normalize();
        var isVertical = Math.Abs(direction.X) + Math.Abs(direction.Z) < 1e-4;
        return (
            MathHelper.RadiansToDegrees(Math.Asin(Math.Clamp(-direction.Y, -1, 1))),
            isVertical ? 0 : MathHelper.RadiansToDegrees(Math.Atan2(direction.X, direction.Z)));
    }
}

/// <summary>A color. Lights can be brighter than a color on the screen, so it also has a strength.</summary>
public sealed class LookColor : LookSetting
{
    private const int Channels = 3;
    private const double LargestStrength = 400;

    private readonly int _full;
    private readonly double[] _shares = new double[Channels];
    private double _strength = 1;

    /// <param name="full">The number of a full channel.</param>
    public LookColor(
        ILookEditor editor, string label, string toolTip, string option, int full, Func<StageLook, Vector3> otherwise)
        : base(editor, label, $"{toolTip} {full} is a full channel.", option, Channels, look =>
        {
            var color = otherwise(look) * full;
            return [color.X, color.Y, color.Z];
        })
    {
        _full = full;
        Strength = new LookSlider(
            this,
            "Strength %",
            "Makes the color brighter than the picker can.",
            0,
            LargestStrength,
            () => _strength * 100,
            value =>
            {
                _strength = value / 100;
                Preview(Compose());
            });
    }

    public LookSlider Strength { get; }

    public int Red { get => GetChannel(0); set => SetChannel(0, value); }
    public int Green { get => GetChannel(1); set => SetChannel(1, value); }
    public int Blue { get => GetChannel(2); set => SetChannel(2, value); }

    /// <summary>The color without its strength.</summary>
    public Color Picked => Color.FromRgb(ToByte(_shares[0]), ToByte(_shares[1]), ToByte(_shares[2]));

    public void PreviewPicked(Color color)
    {
        if (color == Picked)
        {
            return;
        }
        (_shares[0], _shares[1], _shares[2]) = (color.R / 255.0, color.G / 255.0, color.B / 255.0);
        Preview(Compose());
    }

    protected override void OnRead()
    {
        // The color and strength that the user chose stay, although other pairs give the same numbers.
        if (Compose().SequenceEqual(Numbers))
        {
            return;
        }
        _strength = Math.Max(1, Numbers.Take(Channels).Max() / (double)_full);
        for (var channel = 0; channel < Channels; channel++)
        {
            _shares[channel] = Numbers[channel] / (_strength * _full);
        }
    }

    protected override void NotifyChanged()
    {
        base.NotifyChanged();
        Strength.NotifyChanged();
    }

    private int[] Compose() =>
        [.. _shares.Select(share => (int)Math.Round(share * _strength * _full)), .. Numbers.Skip(Channels)];

    private int GetChannel(int channel) => IsAvailable ? Numbers[channel] : 0;

    private void SetChannel(int channel, int value)
    {
        if (IsAvailable)
        {
            var numbers = Numbers.ToArray();
            numbers[channel] = value;
            Change(numbers);
        }
    }

    private static byte ToByte(double share) => (byte)Math.Round(Math.Clamp(share, 0, 1) * 255);
}

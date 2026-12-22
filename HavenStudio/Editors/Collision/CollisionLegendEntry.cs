using System;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using HavenStudio.Rendering;

namespace HavenStudio.Editors;

/// <summary>A kind of collision that the open GEOM has, with a switch that hides it in the viewport.</summary>
public sealed class CollisionLegendEntry : INotifyPropertyChanged
{
    private readonly Action _onShownChanged;
    private int _count;
    private bool _isShown = true;

    public CollisionLegendEntry(CollisionCategory category, Action onShownChanged)
    {
        Category = category;
        _onShownChanged = onShownChanged;
        Brush = BrushOf(category);
    }

    internal static IBrush BrushOf(CollisionCategory category) => new ImmutableSolidColorBrush(Color.FromRgb(
        (byte)(category.Color.X * 255), (byte)(category.Color.Y * 255), (byte)(category.Color.Z * 255)));

    public CollisionCategory Category { get; }
    public string Name => Category.Name;
    public IBrush Brush { get; }
    public string CountText => Count.ToString("N0", CultureInfo.CurrentCulture);
    public string ToolTip =>
        $"{CountText} polygons. Click to hide or show them, right-click to show only them.";

    /// <summary>How many polygons are of this kind.</summary>
    public int Count
    {
        get => _count;
        internal set
        {
            if (_count != value)
            {
                _count = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountText)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ToolTip)));
            }
        }
    }

    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isShown != value)
            {
                _isShown = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsShown)));
                _onShownChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

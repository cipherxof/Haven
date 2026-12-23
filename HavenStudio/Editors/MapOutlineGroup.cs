using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace HavenStudio.Editors;

public enum OutlineLayer
{
    StageModels,
    Placements,
    Collision,
    Effects,
    Cameras,
    Lights,
    Navigation
}

/// <summary>A top-level scene list entry: one viewport layer and the objects in it.</summary>
public sealed class MapOutlineGroup : INotifyPropertyChanged
{
    private readonly Func<bool> _isVisible;
    private readonly Action<bool> _setVisible;
    private int? _count;

    public MapOutlineGroup(
        OutlineLayer layer,
        string displayName,
        Func<bool> isVisible,
        Action<bool> setVisible)
    {
        Layer = layer;
        DisplayName = displayName;
        _isVisible = isVisible;
        _setVisible = setVisible;
    }

    public OutlineLayer Layer { get; }
    public string DisplayName { get; }
    public ObservableCollection<object> Children { get; } = [];

    /// <summary>Total objects in the layer, including nested ones; null when a count means nothing.</summary>
    public int? Count
    {
        get => _count;
        internal set
        {
            if (_count == value)
            {
                return;
            }
            _count = value;
            OnPropertyChanged();
        }
    }

    public bool IsVisible
    {
        get => _isVisible();
        set
        {
            if (_isVisible() != value)
            {
                _setVisible(value);
            }
            OnPropertyChanged();
        }
    }

    internal void NotifyVisibilityChanged() => OnPropertyChanged(nameof(IsVisible));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

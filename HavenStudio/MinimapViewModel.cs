using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using HavenStudio.Services;

namespace HavenStudio;

public sealed class MinimapViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly List<MinimapLevel> _levels = new();
    private int _selectedIndex = -1;
    private bool _isLoading;
    private bool _isMissing;
    private MinimapCamera? _camera;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsLoading => _isLoading;
    public bool HasLevels => _levels.Count > 0;
    public bool IsVisible => _isLoading || CanGenerate;

    /// <summary>Also a map that has no minimap yet can get one.</summary>
    public bool CanGenerate => HasLevels || _isMissing;
    public bool CanNavigate => _levels.Count > 1;

    public IReadOnlyList<MinimapLevel> Levels => _levels;

    public MinimapLevel? CurrentLevel =>
        _selectedIndex >= 0 && _selectedIndex < _levels.Count ? _levels[_selectedIndex] : null;

    public Bitmap? CurrentImage => CurrentLevel?.Image;

    public double AspectRatio => CurrentImage is { } image ? image.Size.AspectRatio : 1;

    /// <summary>Where the camera is on the current map.</summary>
    public MinimapCamera? Camera
    {
        get => _camera;
        set
        {
            if (_camera != value)
            {
                _camera = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>The floor, for a map that has several.</summary>
    public string CurrentLabel => CanNavigate && CurrentLevel is { } level
        ? level.IsForSmallRooms ? $"{level.Floor} small" : level.Floor
        : "Minimap";

    public string CounterText => HasLevels ? $"{_selectedIndex + 1} / {_levels.Count}" : string.Empty;

    public string StatusText => _isLoading ? "Loading minimap…" : _isMissing ? "No minimap yet" : string.Empty;

    public void SetLoading()
    {
        ClearLevels();
        _isLoading = true;
        _isMissing = false;
        RaiseAll();
    }

    /// <param name="isMissing">Whether the stage is a map that should have a minimap.</param>
    public void SetEmpty(bool isMissing = false)
    {
        ClearLevels();
        _isLoading = false;
        _isMissing = isMissing;
        RaiseAll();
    }

    public void SetLevels(IEnumerable<MinimapLevel> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);
        ClearLevels();
        _levels.AddRange(levels);
        _selectedIndex = _levels.Count > 0 ? 0 : -1;
        _isLoading = false;
        _isMissing = false;
        RaiseAll();
    }

    public void Next()
    {
        if (_levels.Count > 1)
        {
            _selectedIndex = (_selectedIndex + 1) % _levels.Count;
            RaiseSelection();
        }
    }

    public void Previous()
    {
        if (_levels.Count > 1)
        {
            _selectedIndex = (_selectedIndex - 1 + _levels.Count) % _levels.Count;
            RaiseSelection();
        }
    }

    private void ClearLevels()
    {
        foreach (var level in _levels)
        {
            level.Image.Dispose();
        }

        _levels.Clear();
        _selectedIndex = -1;
    }

    private void RaiseSelection()
    {
        OnPropertyChanged(nameof(CurrentLevel));
        OnPropertyChanged(nameof(CurrentImage));
        OnPropertyChanged(nameof(AspectRatio));
        OnPropertyChanged(nameof(CurrentLabel));
        OnPropertyChanged(nameof(CounterText));
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(HasLevels));
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(CanGenerate));
        OnPropertyChanged(nameof(CanNavigate));
        OnPropertyChanged(nameof(StatusText));
        RaiseSelection();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public void Dispose()
    {
        ClearLevels();
    }

    public sealed record MinimapLevel(
        string Label,
        Bitmap Image,
        MinimapProjection? Projection)
    {
        public string Floor => MinimapFloors.GetStorey(Label) switch
        {
            < 0 and var storey => $"B{-storey}",
            var storey => $"{storey}F"
        };

        /// <summary>The game has other pictures for matches with few players on a large map.</summary>
        public bool IsForSmallRooms => Label.Contains("_mini", StringComparison.OrdinalIgnoreCase);
    }
}

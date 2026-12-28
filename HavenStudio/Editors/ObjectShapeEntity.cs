using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace HavenStudio.Editors;

/// <summary>Where the shape of an object comes from.</summary>
public enum ObjectShapeKind
{
    None,
    /// <summary>What the makers of the game put around the same model.</summary>
    Game,
    /// <summary>The surfaces of the object's own collision mesh.</summary>
    Mesh,
    Box,
    /// <summary>It is none of these any more, or the game folder is not known.</summary>
    Other
}

public sealed record ObjectShapeOption(ObjectShapeKind Kind, string DisplayName)
{
    public override string ToString() => DisplayName;
}

/// <summary>The part of the static collision that belongs to an object, for the inspector.</summary>
public sealed class ObjectShapeEntity(MapEditorViewModel map, PlacementEntity owner) : INotifyPropertyChanged
{
    private IReadOnlyList<ObjectShapeOption>? _options;
    private bool _isRefreshing;

    public IReadOnlyList<ObjectShapeOption> Options => _options ??= map.GetShapeOptions(owner);

    public ObjectShapeOption? Selected
    {
        get
        {
            var kind = map.GetShapeKind(owner);
            return Options.FirstOrDefault(option => option.Kind == kind);
        }
        set
        {
            // A list that gets new items selects none or another one for a moment.
            if (!_isRefreshing && value != null && value.Kind != map.GetShapeKind(owner))
            {
                map.SetShape(owner, value.Kind);
            }
        }
    }

    public bool IsAvailable => map.CanHaveShape(owner);
    public string Message => map.DescribeShape(owner);

    /// <summary>Shows what an edit has changed.</summary>
    internal void Refresh()
    {
        _isRefreshing = true;
        try
        {
            var options = map.GetShapeOptions(owner);
            if (_options?.SequenceEqual(options) != true)
            {
                _options = options;
                OnPropertyChanged(nameof(Options));
            }
            OnPropertyChanged(nameof(Selected));
            OnPropertyChanged(nameof(IsAvailable));
            OnPropertyChanged(nameof(Message));
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public event PropertyChangedEventHandler? PropertyChanged;
}

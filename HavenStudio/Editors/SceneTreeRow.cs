using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using HavenStudio.Editors.Navigation;

namespace HavenStudio.Editors;

/// <summary>A visible line of the flattened scene list.</summary>
public abstract class SceneTreeEntry;

/// <summary>The navigation layer's ZON / NV2 / extents / bounds switches, shown under its group.</summary>
public sealed class SceneTreeNavigationSwitches(MapEditorViewModel map) : SceneTreeEntry
{
    public MapEditorViewModel Map { get; } = map;
}

public sealed class SceneTreeRow : SceneTreeEntry, INotifyPropertyChanged, IDisposable
{
    private const double FirstIndent = 6;
    private const double IndentStep = 16;

    private readonly SceneTreeViewModel _tree;
    private bool _isExpanded;
    private bool _hasChildren;

    internal SceneTreeRow(SceneTreeViewModel tree, object item, OutlineLayer layer, int depth)
    {
        _tree = tree;
        Item = item;
        Layer = layer;
        Depth = depth;
        if (item is INotifyPropertyChanged observable)
        {
            observable.PropertyChanged += OnItemChanged;
        }
    }

    public object Item { get; }
    public OutlineLayer Layer { get; }
    public int Depth { get; }
    public Thickness Indent => new(Depth == 0 ? 0 : FirstIndent + Depth * IndentStep, 0, 0, 0);
    public bool IsGroup => Item is MapOutlineGroup;
    public string Title => SceneTreeText.Describe(Item).Title;
    public string Detail => SceneTreeText.Describe(Item).Detail;

    /// <summary>Conditions are often longer than the list is wide.</summary>
    public string? Tip => Item is StageBranchOutline branch
        ? $"{branch.Branch.Script} loads these models only {branch.Branch.Text}"
        : null;

    public bool HasChildren
    {
        get => _hasChildren;
        internal set => Set(ref _hasChildren, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        internal set => Set(ref _isExpanded, value);
    }

    public bool CanToggleVisibility => Item is
        MapOutlineGroup or
        SwitchableOutline or
        CollisionBlockViewModel or
        CollisionPrimViewModel or
        CollisionGeoPrimViewModel or
        CollisionEffectViewModel or
        PlacementEntity;

    public bool IsLocked => Item is PlacementEntity { IsLocked: true };

    public bool IsItemVisible
    {
        get => Item switch
        {
            MapOutlineGroup group => group.IsVisible,
            SwitchableOutline outline => outline.IsVisible,
            CollisionBlockViewModel block => block.IsVisible,
            CollisionPrimViewModel prim => prim.IsVisible,
            CollisionGeoPrimViewModel polygon => polygon.IsVisible,
            CollisionEffectViewModel effect => effect.IsVisible,
            PlacementEntity placement => placement.IsVisible,
            _ => true
        };
        set
        {
            switch (Item)
            {
                case MapOutlineGroup group: group.IsVisible = value; break;
                case SwitchableOutline outline: outline.IsVisible = value; break;
                case CollisionBlockViewModel block: block.IsVisible = value; break;
                case CollisionPrimViewModel prim: prim.IsVisible = value; break;
                case CollisionGeoPrimViewModel polygon: polygon.IsVisible = value; break;
                case CollisionEffectViewModel effect: effect.IsVisible = value; break;
                case PlacementEntity placement: placement.IsVisible = value; break;
            }
            OnPropertyChanged();
        }
    }

    /// <summary>The light's own colour, so lights can be told apart in the list.</summary>
    public IBrush? Swatch => Item is LightEntity light && light.GetColor() != null
        ? new SolidColorBrush(light.SwatchColor)
        : null;

    public bool HasSwatch => Item is LightEntity light && light.GetColor() != null;

    public void Toggle() => _tree.Toggle(this);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    private void Set(ref bool field, bool value, [CallerMemberName] string? propertyName = null)
    {
        if (field == value)
        {
            return;
        }
        field = value;
        OnPropertyChanged(propertyName);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public void Dispose()
    {
        if (Item is INotifyPropertyChanged observable)
        {
            observable.PropertyChanged -= OnItemChanged;
        }
    }
}

/// <summary>How scene objects are named in the scene list and in search results.</summary>
public static class SceneTreeText
{
    public static (string Title, string Detail) Describe(object item) => item switch
    {
        MapOutlineGroup group => (group.DisplayName, group.Count?.ToString("N0") ?? string.Empty),
        StageModelEntity model => (model.Name, model.Reference.IsSky ? "sky" : model.Reference.IsGrass ? "grass" : string.Empty),
        StageBranchOutline branch => (branch.Branch.Text, branch.Branch.Script),
        PlacementEntity placement => (placement.ModelName, $"#{placement.Index}"),
        CollisionBlockViewModel block => (block.DisplayName, Plural(block.Prims.Count, "prim")),
        CollisionPrimViewModel prim => (prim.ShortName, prim.TypeName),
        CollisionGeoPrimViewModel polygon => (polygon.ShortName, polygon.AttributeText),
        CollisionEffectViewModel effect => (
            effect.DisplayName,
            effect.Children.Count(child => child.IsInMode) is > 0 and var count ? count.ToString("N0") : string.Empty),
        LightFileOutline file => (file.DisplayName, string.Empty),
        LightGroupOutline group => ($"Group {group.Index}", $"{group.Group.Lights.Count:N0} {group.Kind}"),
        LightEntity light when light.IsGlobal => ("Global light", string.Empty),
        LightEntity light => ($"Light {light.RecordIndex}", light.Kind),
        CameraEntity camera => (camera.DisplayName, $"{camera.Camera.Angle}°"),
        NavigationOutlineItem navigation => Split(navigation.Label),
        MapEntity entity => (entity.DisplayName, string.Empty),
        _ => (item.ToString() ?? string.Empty, string.Empty)
    };

    private static (string Title, string Detail) Split(string label)
    {
        var separator = label.IndexOf(" · ", StringComparison.Ordinal);
        return separator < 0 ? (label, string.Empty) : (label[..separator], label[(separator + 3)..]);
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count:N0} {noun}s";
}

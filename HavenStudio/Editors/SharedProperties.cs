using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using HavenStudio.Formats.Lit;

namespace HavenStudio.Editors;

/// <summary>
/// Values of things that are selected together. One that is not the same for all of them is empty, and setting it
/// changes all of them.
/// </summary>
public sealed class SharedProperties : INotifyPropertyChanged
{
    private readonly MapEditorViewModel _map;
    private readonly PlacementEntity[] _objects;
    private readonly LightEntity[] _colored;
    private readonly LightEntity[] _ranged;

    internal SharedProperties(MapEditorViewModel map, IReadOnlyList<MapEntity> items)
    {
        _map = map;
        _objects = items.OfType<PlacementEntity>().Where(placement => placement.CanEditModelHash).ToArray();
        _colored = items.OfType<LightEntity>().Where(light => light.CanEditColor).ToArray();
        _ranged = items.OfType<LightEntity>().Where(light => light.HasRange).ToArray();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool HasModel => _objects.Length > 0;
    public bool HasColor => _colored.Length > 0;
    public bool HasRange => _ranged.Length > 0;
    public bool HasLight => HasColor || HasRange;

    public IReadOnlyList<ProjectModelOption> Models => HasModel ? _objects[0].ProjectModels : [];

    public ProjectModelOption? Model
    {
        get => Same(_objects, placement => (uint?)placement.Placement.ModelHash) is { } hash
            ? Models.FirstOrDefault(option => option.Hash == hash)
            : null;
        set
        {
            if (value != null && value != Model)
            {
                _map.ReplaceModel(_objects, value);
            }
        }
    }

    public string Red { get => GetColor(color => color.R); set => SetColor(value, (color, part) => color with { R = part }); }
    public string Green { get => GetColor(color => color.G); set => SetColor(value, (color, part) => color with { G = part }); }
    public string Blue { get => GetColor(color => color.B); set => SetColor(value, (color, part) => color with { B = part }); }
    public string Alpha { get => GetColor(color => color.A); set => SetColor(value, (color, part) => color with { A = part }); }

    public string Range
    {
        get => Same(_ranged, light => (float?)light.RangeValue)?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        set
        {
            // Leaving a field writes its text back, which must not change anything.
            if (value != Range && float.TryParse(value, CultureInfo.CurrentCulture, out var range) && float.IsFinite(range))
            {
                _map.EditSelectedLights(
                    "edit light range", _ranged, light => light.RangeValue, _ => range, (light, updated) => light.SetRange(updated));
            }
            Refresh();
        }
    }

    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    private string GetColor(Func<LitColor, byte> getPart) =>
        Same(_colored, light => light.GetColor() is { } color ? (int?)getPart(color) : null)?.ToString(CultureInfo.CurrentCulture)
        ?? string.Empty;

    private void SetColor(string text, Func<LitColor, byte, LitColor> change)
    {
        if (int.TryParse(text, CultureInfo.CurrentCulture, out var part))
        {
            var value = (byte)Math.Clamp(part, byte.MinValue, byte.MaxValue);
            _map.EditSelectedLights(
                "edit light color",
                _colored,
                light => light.GetColor()!.Value,
                color => change(color, value),
                (light, color) => light.SetColor(color, ambient: false));
        }
        Refresh();
    }

    private static TValue? Same<TItem, TValue>(IReadOnlyList<TItem> items, Func<TItem, TValue?> getValue) where TValue : struct
    {
        var value = items.Count > 0 ? getValue(items[0]) : null;
        return items.All(item => EqualityComparer<TValue?>.Default.Equals(getValue(item), value)) ? value : null;
    }
}

using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media;
using HavenStudio.Editors;
using Lucide.Avalonia;

namespace HavenStudio.Views;

/// <summary>Checks one option of a choice: true when the bound value equals the parameter.</summary>
public sealed class MatchConverter : IValueConverter
{
    public static MatchConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Equals(value, parameter);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? parameter : BindingOperations.DoNothing;
}

/// <summary>Icons and colours shared by the scene list, inspector and search results.</summary>
public static class LayerVisuals
{
    public static readonly FuncValueConverter<OutlineLayer, LucideIconKind> Icon = new(layer => layer switch
    {
        OutlineLayer.StageModels => LucideIconKind.House,
        OutlineLayer.Placements => LucideIconKind.Box,
        OutlineLayer.Collision => LucideIconKind.Pyramid,
        OutlineLayer.Effects => LucideIconKind.Sparkles,
        OutlineLayer.Cameras => LucideIconKind.Video,
        OutlineLayer.Lights => LucideIconKind.Sun,
        _ => LucideIconKind.Waypoints
    });

    public static readonly FuncValueConverter<OutlineLayer, IBrush?> Brush = new(layer => Find(layer switch
    {
        OutlineLayer.StageModels => "ModelsBrush",
        OutlineLayer.Placements => "PlacementsBrush",
        OutlineLayer.Collision => "CollisionBrush",
        OutlineLayer.Effects => "EffectsBrush",
        OutlineLayer.Cameras => "CamerasBrush",
        OutlineLayer.Lights => "LightsBrush",
        _ => "NavigationBrush"
    }));

    private static IBrush? Find(string key) =>
        Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value)
            ? value as IBrush
            : null;
}

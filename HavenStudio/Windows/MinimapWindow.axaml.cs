using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace HavenStudio.Windows;

/// <summary>The map of the open stage with what the game shows on it.</summary>
public partial class MinimapWindow : Window
{
    public MinimapWindow()
    {
        InitializeComponent();
    }

    private MinimapWindowViewModel? Map => DataContext as MinimapWindowViewModel;

    /// <summary>Raised when the user wants to draw a minimap for the stage.</summary>
    public event Action? GenerateRequested;

    private void OnShow(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: MapPlace place })
        {
            Map?.Show(place);
        }
    }

    private void OnEntryEntered(object? sender, PointerEventArgs e) => SetHovered((sender as Control)?.DataContext as MapPlace);

    private void OnEntryLeft(object? sender, PointerEventArgs e) => SetHovered(null);

    private void SetHovered(MapPlace? place)
    {
        if (Map is { } map)
        {
            map.Hovered = place;
        }
    }

    private void OnShowAll(object? sender, RoutedEventArgs e) => MapView.ShowAll();

    private void OnGenerate(object? sender, RoutedEventArgs e) => GenerateRequested?.Invoke();
}

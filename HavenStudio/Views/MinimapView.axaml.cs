using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace HavenStudio.Views;

public partial class MinimapView : UserControl
{
    public MinimapView()
    {
        InitializeComponent();
        MapImage.Tapped += (_, _) => OpenRequested?.Invoke();
    }

    /// <summary>Raised when the user asks for the large map window.</summary>
    public event Action? OpenRequested;

    /// <summary>Raised when the user wants to draw a new minimap.</summary>
    public event Action? GenerateRequested;

    private void OnOpen(object? sender, RoutedEventArgs e) => OpenRequested?.Invoke();

    private void OnGenerate(object? sender, RoutedEventArgs e) => GenerateRequested?.Invoke();

    private void OnPrevious(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MinimapViewModel viewModel)
        {
            viewModel.Previous();
        }
    }

    private void OnNext(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MinimapViewModel viewModel)
        {
            viewModel.Next();
        }
    }
}

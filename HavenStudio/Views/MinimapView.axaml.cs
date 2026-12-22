using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace HavenStudio.Views;

public partial class MinimapView : UserControl
{
    public MinimapView()
    {
        InitializeComponent();
        MapImage.DoubleTapped += (_, _) => OpenRequested?.Invoke();
    }

    /// <summary>Raised when the user asks for the large map window.</summary>
    public event Action? OpenRequested;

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

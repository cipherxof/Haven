using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace HavenStudio.Views;

public partial class CommandPaletteView : UserControl
{
    private CommandPaletteViewModel? _palette;

    public CommandPaletteView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AddHandler(KeyDownEvent, OnPaletteKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_palette != null)
        {
            _palette.PropertyChanged -= OnPalettePropertyChanged;
        }
        _palette = DataContext as CommandPaletteViewModel;
        if (_palette != null)
        {
            _palette.PropertyChanged += OnPalettePropertyChanged;
        }
    }

    private void OnPalettePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CommandPaletteViewModel.IsOpen) && _palette is { IsOpen: true })
        {
            Dispatcher.UIThread.Post(() => QueryBox.Focus(), DispatcherPriority.Loaded);
        }
        else if (e.PropertyName == nameof(CommandPaletteViewModel.SelectedIndex) && _palette is { SelectedIndex: >= 0 } palette)
        {
            ResultList.ScrollIntoView(palette.SelectedIndex);
        }
    }

    private void OnPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: _palette?.MoveSelection(1); break;
            case Key.Up: _palette?.MoveSelection(-1); break;
            case Key.Enter: _palette?.RunSelected(); break;
            case Key.Escape: _palette?.Close(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e) => _palette?.Close();

    private void OnResultTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control { DataContext: PaletteEntry })
        {
            _palette?.RunSelected();
        }
    }
}

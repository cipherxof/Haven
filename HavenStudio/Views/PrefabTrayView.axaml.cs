using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HavenStudio.Editors;
using HavenStudio.Windows;

namespace HavenStudio.Views;

/// <summary>The strip of models under the viewport.</summary>
public partial class PrefabTrayView : UserControl
{
    private const double DragDistance = 6;
    private const double WheelDistance = 158;
    private static readonly Size GhostSize = new(132, 99);

    private (Point Start, PrefabCard Card)? _pressed;
    private Border? _ghost;

    public PrefabTrayView()
    {
        InitializeComponent();
        List.AddHandler(PointerPressedEvent, OnListPressed, RoutingStrategies.Tunnel, true);
        List.AddHandler(PointerWheelChangedEvent, OnListWheel, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnDragMoved, RoutingStrategies.Tunnel | RoutingStrategies.Direct, true);
        AddHandler(PointerReleasedEvent, OnDragReleased, RoutingStrategies.Tunnel | RoutingStrategies.Direct, true);
        PointerCaptureLost += (_, _) => EndDrag();
    }

    private MainWindow? OwnerWindow => TopLevel.GetTopLevel(this) as MainWindow;
    private PrefabTrayViewModel? ViewModel => DataContext as PrefabTrayViewModel;
    private PrefabCard? Selected => ViewModel?.Selected;

    public void FocusFilter() => Dispatcher.UIThread.Post(
        () =>
        {
            // A panel that was just opened takes the focus only after its first layout.
            FilterBox.Focus();
            FilterBox.SelectAll();
        },
        DispatcherPriority.Input);

    private Task PlaceAsync() => OwnerWindow is { } window && Selected is { } card
        ? window.AddPrefabAsync(card, place: true)
        : Task.CompletedTask;

    private async void OnPlace(object? sender, RoutedEventArgs e) => await PlaceAsync();

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window && Selected is { } card)
        {
            await window.AddPrefabAsync(card, place: false);
        }
    }

    private async void OnPreview(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window && Selected is { } card)
        {
            await window.PreviewPrefabAsync(card);
        }
    }

    private async void OnOpenStage(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window && Selected is { } card)
        {
            await window.OpenStageAsync(card.Source.Stage.Folder);
        }
    }

    private async void OnCopyName(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow?.Clipboard is { } clipboard && Selected is { } card)
        {
            await clipboard.SetTextAsync(card.Title);
        }
    }

    private async void OnChooseGame(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window)
        {
            await window.ChooseGameFolderAsync();
        }
    }

    private async void OnShowInScript(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window)
        {
            await window.ShowPlacedInScriptAsync();
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => OwnerWindow?.TogglePrefabs();

    private async void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (FindCard(e.Source) != null)
        {
            await PlaceAsync();
        }
    }

    private async void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await PlaceAsync();
        }
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(FilterBox.Text))
        {
            FilterBox.Text = string.Empty;
            e.Handled = true;
        }
        else if (e.Key == Key.Down && ViewModel is { Cards.Count: > 0 } tray)
        {
            tray.Selected ??= tray.Cards[0];
            List.ScrollIntoView(List.SelectedIndex);
            List.ContainerFromIndex(List.SelectedIndex)?.Focus();
            e.Handled = true;
        }
    }

    private void OnMenuOpening(object? sender, CancelEventArgs e) => e.Cancel = Selected == null;

    /// <summary>The wheel moves along the strip, because there is nothing above or below.</summary>
    private void OnListWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.X == 0 && List.FindDescendantOfType<ScrollViewer>() is { } scroll)
        {
            var end = Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width);
            scroll.Offset = scroll.Offset.WithX(Math.Clamp(scroll.Offset.X - e.Delta.Y * WheelDistance, 0, end));
            e.Handled = true;
        }
    }

    private static PrefabCard? FindCard(object? source) =>
        (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as PrefabCard;

    private void OnListPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && FindCard(e.Source) is { } card
            ? (e.GetPosition(this), card)
            : null;
    }

    private void OnDragMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed)
        {
            return;
        }
        if (_ghost == null)
        {
            var moved = (Vector)(e.GetPosition(this) - pressed.Start);
            if (moved.Length < DragDistance || OverlayLayer.GetOverlayLayer(this) is not { } layer)
            {
                return;
            }
            _ghost = CreateGhost(pressed.Card);
            layer.Children.Add(_ghost);
            e.Pointer.Capture(this);
            Cursor = new Cursor(StandardCursorType.DragCopy);
        }
        if (_ghost.Parent is OverlayLayer overlay)
        {
            var position = e.GetPosition(overlay);
            Canvas.SetLeft(_ghost, position.X - GhostSize.Width / 2);
            Canvas.SetTop(_ghost, position.Y - GhostSize.Height / 2);
            _ghost.Opacity = FindDropPoint(e) == null ? 0.45 : 0.9;
        }
        e.Handled = true;
    }

    private async void OnDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        var card = _ghost == null ? null : _pressed?.Card;
        var point = FindDropPoint(e);
        EndDrag();
        if (card == null)
        {
            return;
        }
        e.Pointer.Capture(null);
        e.Handled = true;
        if (point is { } drop && OwnerWindow is { } window)
        {
            await window.AddPrefabAsync(card, place: true, drop);
        }
    }

    /// <summary>The position in the viewport, or null when the pointer is not over it.</summary>
    private Point? FindDropPoint(PointerEventArgs e)
    {
        if (OwnerWindow is not { DataContext: MainWindowViewModel { ViewportControl: { } viewport } })
        {
            return null;
        }
        var point = e.GetPosition(viewport);
        return new Rect(viewport.Bounds.Size).Contains(point) ? point : null;
    }

    private void EndDrag()
    {
        _pressed = null;
        if (_ghost != null)
        {
            (_ghost.Parent as Panel)?.Children.Remove(_ghost);
            _ghost = null;
            Cursor = null;
        }
    }

    private Border CreateGhost(PrefabCard card)
    {
        var image = List.GetVisualDescendants().OfType<PrefabThumbnail>().FirstOrDefault(view => view.Card == card)?.Image;
        return new Border
        {
            Width = GhostSize.Width,
            Height = GhostSize.Height,
            IsHitTestVisible = false,
            Child = image != null
                ? new Image { Source = image, Stretch = Stretch.Uniform }
                : new TextBlock
                {
                    Text = card.Title,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                }
        };
    }
}

using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using HavenStudio.Windows;

namespace HavenStudio.Views;

/// <summary>What can be done with the selection, for a right click in the viewport or in the scene list.</summary>
public partial class SelectionMenu : ContextMenu
{
    private MainWindow? _window;
    private MainWindowViewModel? _viewModel;

    public SelectionMenu() => InitializeComponent();

    protected override Type StyleKeyOverride => typeof(ContextMenu);

    /// <param name="isOnSelection">
    /// Whether the click was on what is selected. Beside it, the menu has nothing that would change the selection.
    /// </param>
    public void Open(MainWindow window, MainWindowViewModel viewModel, Control target, bool isOnSelection)
    {
        (_window, _viewModel) = (window, viewModel);
        var map = viewModel.MapEditor;
        FrameItem.IsVisible = isOnSelection && map.CanFrameSelection;
        DuplicateItem.IsVisible = isOnSelection && map.CanDuplicateSelection;
        CopyItem.IsVisible = isOnSelection && map.CanCopySelection;
        PasteItem.IsVisible = window.CanPaste;
        DeleteItem.IsVisible = isOnSelection && map.CanDeleteSelection;
        DropItem.IsVisible = AlignItem.IsVisible = isOnSelection && map.CanPutOnGround;
        SameModelItem.IsVisible = isOnSelection && map.CanSelectSameModel;
        ScriptItem.IsVisible = isOnSelection && map.CanShowInScript;
        HideItem.IsVisible = IsolateItem.IsVisible = isOnSelection &&
            (map.IsCollisionMode ? viewModel.CollisionEditor.CanHideSelection : map.CanHideSelection);
        LockItem.IsVisible = isOnSelection && map.CanLockSelection;
        LockItem.Header = map.IsSelectionLocked ? "Unlock" : "Lock";

        var isFirst = !(FrameItem.IsVisible || DuplicateItem.IsVisible || PasteItem.IsVisible || DeleteItem.IsVisible);
        PlaceLine.IsVisible = !isFirst && DropItem.IsVisible;
        FindLine.IsVisible = !isFirst && (SameModelItem.IsVisible || ScriptItem.IsVisible);
        ViewLine.IsVisible = !isFirst;
        Open(target);
    }

    private void OnFrame(object? sender, RoutedEventArgs e) => _viewModel?.MapEditor.FocusSelected();

    private async void OnDuplicate(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel)
        {
            await viewModel.MapEditor.DuplicateSelectedAsync();
        }
    }

    private void OnCopy(object? sender, RoutedEventArgs e) => _window?.CopySelection();

    private async void OnPaste(object? sender, RoutedEventArgs e)
    {
        if (_window is { } window)
        {
            await window.PasteHereAsync();
        }
    }

    private void OnDelete(object? sender, RoutedEventArgs e) => _viewModel?.MapEditor.DeleteSelected();
    private void OnDrop(object? sender, RoutedEventArgs e) => _viewModel?.MapEditor.DropToGround();
    private void OnAlign(object? sender, RoutedEventArgs e) => _viewModel?.MapEditor.AlignToGround();
    private void OnSelectSameModel(object? sender, RoutedEventArgs e) => _viewModel?.MapEditor.SelectSameModel();

    private async void OnShowInScript(object? sender, RoutedEventArgs e)
    {
        if (_window is { } window)
        {
            await window.ShowSelectionInScriptAsync();
        }
    }

    private void OnHide(object? sender, RoutedEventArgs e) => _window?.TryChangeView(KeyModifiers.None);
    private void OnIsolate(object? sender, RoutedEventArgs e) => _window?.TryChangeView(KeyModifiers.Shift);
    private void OnShowAll(object? sender, RoutedEventArgs e) => _window?.TryChangeView(KeyModifiers.Alt);
    private void OnLock(object? sender, RoutedEventArgs e) => _viewModel?.MapEditor.ToggleLock();
}

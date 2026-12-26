using System;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HavenStudio.Editors;
using HavenStudio.Windows;

namespace HavenStudio.Views;

public partial class ScenePanelView : UserControl
{
    private SceneTreeViewModel? _tree;

    public ScenePanelView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        // Before the list selects, the keys say whether it adds to the selection.
        SceneList.AddHandler(PointerPressedEvent, (_, e) => NoteKeys(e.KeyModifiers), RoutingStrategies.Tunnel);
        SceneList.AddHandler(KeyDownEvent, (_, e) => NoteKeys(e.KeyModifiers), RoutingStrategies.Tunnel);
    }

    private void NoteKeys(KeyModifiers keys)
    {
        if (_tree != null)
        {
            _tree.IsAddingToSelection = (keys & (MainWindow.CommandKey | KeyModifiers.Shift)) != 0;
        }
    }

    public FileExplorerView FileExplorer => FilesView;

    public void ShowGame() => Show(GameTab);

    private void Show(RadioButton tab)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.IsScenePanelVisible = true;
        }
        tab.IsChecked = true;
    }

    /// <summary>Focuses the filter of the files when they are shown, and that of the scene list otherwise.</summary>
    public void FocusFilter()
    {
        if (FilesTab.IsChecked == true)
        {
            FilesView.FocusFilter();
            return;
        }
        SceneTab.IsChecked = true;
        FilterBox.Focus();
        FilterBox.SelectAll();
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_tree != null)
        {
            _tree.RevealRequested -= OnRevealRequested;
        }
        _tree = ViewModel?.SceneTree;
        if (_tree != null)
        {
            _tree.RevealRequested += OnRevealRequested;
        }
    }

    private void OnMinimize(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.IsScenePanelVisible = false;
        }
    }

    private void OnRevealRequested(int index) => SceneList.ScrollIntoView(index);

    private void OnToggleRow(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SceneTreeRow row })
        {
            row.Toggle();
        }
    }

    private void OnUnlock(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SceneTreeRow { Item: PlacementEntity placement } })
        {
            placement.IsLocked = false;
        }
    }

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Quick clicks on a row's own buttons are not a request to frame the row.
        if (e.Source is not Control { DataContext: SceneTreeRow row } source ||
            source.FindAncestorOfType<Button>(includeSelf: true) != null)
        {
            return;
        }
        if (row.IsGroup)
        {
            row.Toggle();
        }
        else
        {
            ViewModel?.MapEditor.FocusSelected();
        }
    }

    /// <summary>The right button has selected the row already, unless it was one of several that are selected.</summary>
    private void OnMenuRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_tree?.SelectedRow is SceneTreeRow { IsGroup: false } && TopLevel.GetTopLevel(this) is MainWindow window)
        {
            window.OpenSelectionMenu(SceneList, isOnSelection: true);
            e.Handled = true;
        }
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_tree?.SelectedRow is not SceneTreeRow row)
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Right when !row.IsExpanded && row.HasChildren:
                _tree.SetExpanded(row, true);
                break;
            case Key.Left when row.IsExpanded:
                _tree.SetExpanded(row, false);
                break;
            case Key.Enter:
                ViewModel?.MapEditor.FocusSelected();
                break;
            case Key.Space when row.CanToggleVisibility:
                row.IsItemVisible = !row.IsItemVisible;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(FilterBox.Text))
        {
            FilterBox.Text = string.Empty;
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            SceneList.Focus();
            e.Handled = true;
        }
    }

    private void OnShowAll(object? sender, RoutedEventArgs e) => SetAllVisible(true);

    private void OnHideAll(object? sender, RoutedEventArgs e) => SetAllVisible(false);

    private void SetAllVisible(bool visible)
    {
        ViewModel?.CollisionEditor.SetAllBlocksVisible(visible);
        ViewModel?.CollisionEditor.SetAllEffectsVisible(visible);
        if (visible)
        {
            ViewModel?.MapEditor.ShowAllGameModes();
        }
    }

    private void OnCollapseAll(object? sender, RoutedEventArgs e) => _tree?.CollapseAll();
}

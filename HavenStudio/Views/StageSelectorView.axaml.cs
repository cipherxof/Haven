using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HavenStudio.Editors;
using HavenStudio.Windows;

namespace HavenStudio.Views;

public partial class StageSelectorView : UserControl
{
    private Action<StageRow>? _pick;

    public StageSelectorView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnSelectorKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>The window that the stages open in. This view is in a popup, which has a window of its own.</summary>
    public MainWindow? Owner { get; set; }

    /// <summary>Takes the chosen stage. Without it, the stage opens in the window.</summary>
    public Action<StageRow>? Pick
    {
        get => _pick;
        set
        {
            _pick = value;
            OpenOptions.IsVisible = value == null;
        }
    }

    private StageSelectorViewModel? ViewModel => DataContext as StageSelectorViewModel;

    public void OnOpened()
    {
        ViewModel?.Open();
        FocusList();
    }

    public void FocusList()
    {
        Dispatcher.UIThread.Post(() =>
        {
            // Without a game there is no search box, but the recent stages still need the keys.
            Control first = ViewModel is not { NeedsGame: true } ? FilterBox : ViewModel.Selected != null ? this : ChooseGameButton;
            first.Focus();
            ShowSelected();
        }, DispatcherPriority.Loaded);
    }

    private void OnSelectorKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                ViewModel?.MoveSelection(1);
                ShowSelected();
                break;
            case Key.Up:
                ViewModel?.MoveSelection(-1);
                ShowSelected();
                break;
            case Key.Enter when e.Source is not Button:
                OpenSelected();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void ShowSelected()
    {
        if (ViewModel is { SelectedIndex: >= 0 } selector)
        {
            StageList.ScrollIntoView(selector.SelectedIndex);
        }
    }

    private void OnStageTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control { DataContext: StageRow { IsStage: true } })
        {
            OpenSelected();
        }
    }

    private void OpenSelected()
    {
        if (ViewModel is not { Selected: { } stage } selector)
        {
            return;
        }
        if (Pick != null)
        {
            Pick(stage);
        }
        else
        {
            Leave(window => selector.GetFolderToOpen() is { } folder ? window.OpenStageAsync(folder) : null);
        }
    }

    private void OnChooseGame(object? sender, RoutedEventArgs e) => Leave(window => window.ChooseGameFolderAsync());
    private void OnOpenFolder(object? sender, RoutedEventArgs e) => Leave(window => window.OpenFolderAsync());

    private void OnBrowseGame(object? sender, RoutedEventArgs e) => Leave(window =>
    {
        window.ScenePanelView.ShowGame();
        return null;
    });

    private void Leave(Func<MainWindow, System.Threading.Tasks.Task?> next)
    {
        if (Owner is { } window)
        {
            window.HideStageSelector();
            _ = next(window);
        }
    }
}

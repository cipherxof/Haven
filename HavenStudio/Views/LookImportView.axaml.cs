using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HavenStudio.Editors;
using HavenStudio.Windows;

namespace HavenStudio.Views;

/// <summary>Chooses a stage and what to take from its light settings.</summary>
public partial class LookImportView : UserControl
{
    public LookImportView()
    {
        InitializeComponent();
        StageList.Pick = Choose;
    }

    /// <summary>There is nothing left to choose, so the popup with this view can close.</summary>
    public Action? Finished { get; set; }

    private LookImportViewModel? ViewModel => DataContext as LookImportViewModel;

    /// <param name="owner">The window to choose the game folder in.</param>
    public void Open(LookImportViewModel viewModel, MainWindow? owner)
    {
        DataContext = viewModel;
        StageList.Owner = owner;
        viewModel.Open();
        StageList.OnOpened();
    }

    private async void Choose(StageRow stage)
    {
        if (ViewModel is { } viewModel)
        {
            await viewModel.ChooseAsync(stage);
            // The button is disabled until the stage is read.
            Dispatcher.UIThread.Post(() => LoadButton.Focus(), DispatcherPriority.Loaded);
        }
    }

    private void OnBack(object? sender, RoutedEventArgs e)
    {
        ViewModel?.Clear();
        StageList.FocusList();
    }

    private void OnLoad(object? sender, RoutedEventArgs e)
    {
        ViewModel?.Load();
        Finished?.Invoke();
    }
}

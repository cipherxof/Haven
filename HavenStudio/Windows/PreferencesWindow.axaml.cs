using Avalonia.Controls;
using Avalonia.Interactivity;
using HavenStudio.Services.Game;
using HavenStudio.Services.Scripting;

namespace HavenStudio.Windows;

public partial class PreferencesWindow : Window
{
    private static PreferencesWindow? _instance;

    public PreferencesWindow()
    {
        InitializeComponent();
    }

    private PreferencesViewModel? ViewModel => DataContext as PreferencesViewModel;

    public static void ShowSingleton(MainWindow owner, GameLibrary library)
    {
        if (_instance == null)
        {
            var viewModel = new PreferencesViewModel(SettingsStore.Current, library, GclLanguageStore.Current);
            _instance = new PreferencesWindow { DataContext = viewModel };
            _instance.Closed += (_, _) =>
            {
                _instance = null;
                viewModel.Dispose();
            };
            _instance.Show(owner);
        }
        _instance.Activate();
    }

    private async void OnChooseGameFolder(object? sender, RoutedEventArgs e)
    {
        if (Owner is MainWindow window)
        {
            await window.ChooseGameFolderAsync(this);
        }
    }

    private void OnRemoveGameFolder(object? sender, RoutedEventArgs e) => SettingsStore.Current.GameDirectory = null;

    private async void OnUpdateLanguage(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            await viewModel.UpdateLanguageAsync();
        }
    }

    private async void OnRevertLanguage(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            await viewModel.RevertLanguageAsync();
        }
    }
}

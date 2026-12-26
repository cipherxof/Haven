using System.Threading.Tasks;
using Avalonia.Interactivity;
using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Utils;

namespace HavenStudio.Windows;

/// <summary>Starting a map from a stage of the game.</summary>
public partial class MainWindow
{
    private async void OnNewMap(object? sender, RoutedEventArgs e) => await CreateMapAsync();

    internal async Task CreateMapAsync()
    {
        var library = _viewModel.Library;
        if (library.Stages.Count == 0)
        {
            MessageDialog.Info(
                "No stages to start from",
                "A new map starts as a copy of a stage. Choose the folder of your game first, with File > Choose game folder.");
            return;
        }

        using var map = new NewMapViewModel(
            library, SettingsStore.Current.SelectedGame, _viewModel.RootFolderPath, EndianBinaryReader.DefaultEndianness);
        if (await new NewMapWindow { DataContext = map }.ShowDialog<NewMapResult?>(this) is not { } result)
        {
            return;
        }
        if (library.Index is { } index && Services.Workspace.StageFolders.IsInside(result.Folder, index.Root))
        {
            _ = _viewModel.LoadGameAsync();
        }
        var isOpen = await OpenStageAsync(result.Folder);
        var place = $"The map is in {result.Folder}.";
        if (SettingsStore.Current.SelectedGame == GameType.MetalGearOnline2)
        {
            place += " Keep the name of the folder, because its files are encrypted with it.";
        }
        MessageDialog.Info(
            isOpen ? $"{map.Name} is ready" : $"{map.Name} was made, but is not open",
            string.Join("\n\n", new[] { place, result.Text }).TrimEnd());
    }
}

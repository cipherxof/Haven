using System.ComponentModel;

namespace HavenStudio.Windows;

/// <summary>A game and its folder, as the preferences list them.</summary>
public sealed class GameFolderViewModel(SettingsStore settings, GameType game) : INotifyPropertyChanged
{
    public GameType Game => game;
    public string Name => game.GetName();
    public string Folder => settings.GetGameDirectory(game) ?? "Not chosen";
    public bool HasFolder => settings.GetGameDirectory(game) != null;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Refresh()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Folder)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasFolder)));
    }
}

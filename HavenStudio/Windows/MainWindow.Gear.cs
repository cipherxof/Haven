using Avalonia.Interactivity;
using HavenStudio.Editors.Gear;
using HavenStudio.Extensions;

namespace HavenStudio.Windows;

public partial class MainWindow
{
    private GearEditorWindow? _gearEditor;

    /// <summary>The gear belongs to the game and not to a stage, so its window stays open beside the map.</summary>
    private void OnOpenGearEditor(object? sender, RoutedEventArgs e)
    {
        if (_gearEditor != null)
        {
            _gearEditor.Activate();
            return;
        }
        var editor = new GearEditorViewModel();
        _gearEditor = new GearEditorWindow { DataContext = editor };
        _gearEditor.Closed += (_, _) =>
        {
            _gearEditor = null;
            editor.Dispose();
        };
        _gearEditor.Show(this);
        _ = editor.LoadGameAsync(_viewModel.Library, EndianBinaryReader.DefaultEndianness);
    }
}

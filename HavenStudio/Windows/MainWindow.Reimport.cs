using System.ComponentModel;
using System.Threading.Tasks;

namespace HavenStudio.Windows;

/// <summary>Collision that comes from a glTF file again and again.</summary>
public partial class MainWindow
{
    internal Task ReimportCollisionAsync() => MapEditorView.ReimportCollisionAsync();

    /// <summary>The command has the name of the file.</summary>
    private void OnReimportChanged(object? sender, PropertyChangedEventArgs e) =>
        _viewModel.Palette.SetCommands(BuildPaletteCommands());
}

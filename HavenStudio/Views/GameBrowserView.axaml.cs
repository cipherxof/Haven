using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using HavenStudio.Editors;
using HavenStudio.Windows;

namespace HavenStudio.Views;

public partial class GameBrowserView : UserControl
{
    public GameBrowserView()
    {
        InitializeComponent();
    }

    private MainWindow? OwnerWindow => TopLevel.GetTopLevel(this) as MainWindow;
    private GameNode? Selected => Tree.SelectedItem as GameNode;

    /// <summary>Opens a stage or a file. Other folders and archives only expand.</summary>
    private async Task<bool> OpenAsync()
    {
        if (OwnerWindow is not { } window || Selected is not { } node)
        {
            return false;
        }
        if (node.Stage is { } stage)
        {
            await window.OpenStageAsync(stage.Folder);
            return true;
        }
        if (node.IsFile && !node.IsArchive)
        {
            await window.OpenGameFileAsync(node.Path);
            return true;
        }
        return false;
    }

    private async void OnOpen(object? sender, RoutedEventArgs e) => await OpenAsync();

    private async void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Quick clicks on the arrow only expand.
        if (e.Source is Control source && source.FindAncestorOfType<TreeViewItem>(includeSelf: true) != null &&
            source.FindAncestorOfType<Avalonia.Controls.Primitives.ToggleButton>(includeSelf: true) == null)
        {
            e.Handled = Selected is { } node && (node.IsStage || node.IsFile && !node.IsArchive);
            await OpenAsync();
        }
    }

    private async void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Selected != null)
        {
            e.Handled = true;
            await OpenAsync();
        }
    }

    private async void OnExtract(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window && Selected is { } node)
        {
            await window.ExtractGameFileAsync(node);
        }
    }

    private async void OnCopyPath(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow?.Clipboard is { } clipboard && Selected is { } node)
        {
            await clipboard.SetTextAsync(node.Path.PhysicalPath);
        }
    }

    private async void OnShowInFileManager(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window && Selected is { } node)
        {
            var folder = node.IsFolder ? node.Path.PhysicalPath : Path.GetDirectoryName(node.Path.PhysicalPath)!;
            await window.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
        }
    }

    private async void OnChooseGame(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window)
        {
            await window.ChooseGameFolderAsync();
        }
    }

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        e.Cancel = Selected == null;
        OpenItem.Header = Selected?.IsStage == true ? "Open this stage" : "Open";
        OpenItem.IsEnabled = Selected is { } node && (node.IsStage || node.IsFile && !node.IsArchive);
    }
}

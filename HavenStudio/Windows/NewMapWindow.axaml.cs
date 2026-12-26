using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using HavenStudio.Editors;

namespace HavenStudio.Windows;

/// <summary>Makes a new map from a stage of the game. Closes with a <see cref="NewMapResult"/>, or null without a map.</summary>
public partial class NewMapWindow : Window
{
    public NewMapWindow()
    {
        InitializeComponent();
        Opened += (_, _) => NameBox.Focus();
    }

    private NewMapViewModel? Map => DataContext as NewMapViewModel;

    private async void OnChooseFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose where to put the map",
            AllowMultiple = false
        });
        if (folders.FirstOrDefault()?.Path.LocalPath is { } folder && Map is { } map)
        {
            map.Folder = Path.TrimEndingDirectorySeparator(folder);
        }
    }

    private async void OnCreate(object? sender, RoutedEventArgs e)
    {
        if (Map is not { CanCreate: true } map)
        {
            return;
        }
        try
        {
            if (await map.CreateAsync() is { } result)
            {
                Close(result);
            }
        }
        catch (OperationCanceledException)
        {
            Close(null);
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The window closes when the unfinished copy is gone.
        if (Map is { IsBusy: true } map)
        {
            map.Cancel();
            e.Cancel = true;
        }
        base.OnClosing(e);
    }
}

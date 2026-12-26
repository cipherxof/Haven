using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using HavenStudio.Editors.Gear;
using HavenStudio.Utils;

namespace HavenStudio.Windows;

/// <summary>Edits the gear that SaveMGO adds to MGO2.</summary>
public partial class GearEditorWindow : Window
{
    private bool _isClosingConfirmed;
    private (int? Piece, int? Color) _shown;

    public GearEditorWindow()
    {
        InitializeComponent();
        Preview.TexturesChecked += textures => Editor?.ReportMissing(textures);
    }

    private GearEditorViewModel? Editor => DataContext as GearEditorViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Editor is { } editor)
        {
            editor.PropertyChanged += (_, _) => Dispatcher.UIThread.Post(ShowSelection, DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// A list drops its selection when it gets other rows, so it is set again here. The lists only scroll when something
    /// else was selected, because the user may be looking at another place.
    /// </summary>
    private void ShowSelection()
    {
        if (Editor is not { } editor)
        {
            return;
        }
        PieceList.SelectedItem = editor.Selected;
        ColorList.SelectedItem = editor.SelectedColor;
        var shown = (editor.Selected?.Number, editor.SelectedColor?.Number);
        if (shown.Item1 != _shown.Piece)
        {
            PieceList.ScrollIntoView(PieceList.SelectedIndex);
        }
        if (shown != _shown)
        {
            ColorList.ScrollIntoView(ColorList.SelectedIndex);
        }
        _shown = shown;
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Editor is { HasFile: false } && SettingsStore.Current.GearFile is { } path && File.Exists(path))
        {
            await OpenAsync(path);
        }
    }

    private async void OnOpen(object? sender, RoutedEventArgs e) => await ChooseFileAsync();

    private async Task ChooseFileAsync()
    {
        if (!await ConfirmLeavingFileAsync())
        {
            return;
        }
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open gear.toml of mgo-plugin",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Gear") { Patterns = ["*.toml"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            await OpenAsync(path);
        }
    }

    private async Task OpenAsync(string path)
    {
        try
        {
            await Editor!.OpenAsync(path);
            SettingsStore.Current.GearFile = path;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageDialog.Error("This file could not be opened", $"{Path.GetFileName(path)}: {exception.Message}");
        }
    }

    private async void OnSave(object? sender, RoutedEventArgs e) => await SaveAsync();

    private async Task<bool> SaveAsync() => Editor is { } editor && await editor.SaveAsync(
        (title, text, accept) => MessageDialog.ConfirmAsync(this, title, text, accept, MessageType.Warning));

    /// <summary>Returns false when the file must stay open.</summary>
    private async Task<bool> ConfirmLeavingFileAsync() =>
        Editor is not { IsModified: true } || await MessageDialog.AskToSaveAsync(this, ["gear.toml"]) switch
        {
            SaveChoice.Save => await SaveAsync(),
            SaveChoice.Discard => true,
            _ => false
        };

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _isClosingConfirmed || Editor is not { IsModified: true })
        {
            return;
        }
        // The question is answered after this event, so the window closes in a second attempt.
        e.Cancel = true;
        if (await ConfirmLeavingFileAsync())
        {
            _isClosingConfirmed = true;
            Close();
        }
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Editor is not { } editor || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Z when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
            case Key.Y:
                e.Handled = true;
                editor.Redo();
                break;
            case Key.Z:
                e.Handled = true;
                editor.Undo();
                break;
            case Key.S:
                e.Handled = true;
                await SaveAsync();
                break;
            case Key.O:
                e.Handled = true;
                await ChooseFileAsync();
                break;
        }
    }

    private void OnUndo(object? sender, RoutedEventArgs e) => Editor?.Undo();
    private void OnRedo(object? sender, RoutedEventArgs e) => Editor?.Redo();
    private void OnNewPiece(object? sender, RoutedEventArgs e) => Editor?.StartPiece();
    private void OnApplyPiece(object? sender, RoutedEventArgs e) => Editor?.ApplyPiece();
    private void OnRemovePiece(object? sender, RoutedEventArgs e) => Editor?.RemovePiece();
    private void OnApplyColor(object? sender, RoutedEventArgs e) => Editor?.ApplyColor();
    private void OnRemoveColor(object? sender, RoutedEventArgs e) => Editor?.RemoveColor();
    private void OnCancelForm(object? sender, RoutedEventArgs e) => Editor?.Cancel();
    private void OnRemoveCamos(object? sender, RoutedEventArgs e) => Editor?.RemoveCamos();
    private void OnAddCamo(object? sender, RoutedEventArgs e) => Editor?.AddCamo();
    private void OnAddSkin(object? sender, RoutedEventArgs e) => Editor?.AddSkin();
    private void OnRemoveLastCamo(object? sender, RoutedEventArgs e) => Editor?.RemoveLastCamo();
    private void OnRemoveLastSkin(object? sender, RoutedEventArgs e) => Editor?.RemoveLastSkin();

    private async void OnNewColor(object? sender, RoutedEventArgs e)
    {
        if (Editor is { } editor)
        {
            await editor.StartColorAsync();
        }
    }

    private async void OnAddCamos(object? sender, RoutedEventArgs e)
    {
        if (Editor is { } editor)
        {
            await editor.AddCamosAsync();
        }
    }
}

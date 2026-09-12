using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using HavenStudio.Editors.Navigation;
using HavenStudio.Extensions;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;

namespace HavenStudio.Views;

public partial class NavigationEditorView : UserControl
{
    public NavigationEditorView() => InitializeComponent();
    private NavigationEditorViewModel? ViewModel => DataContext as NavigationEditorViewModel;
    private void OnApply(object? sender, RoutedEventArgs e) => ViewModel?.ApplyNode();
    private void OnConnect(object? sender, RoutedEventArgs e) => ViewModel?.SetLink(false);
    private void OnDisconnect(object? sender, RoutedEventArgs e) => ViewModel?.SetLink(true);
    private void OnLocate(object? sender, RoutedEventArgs e) => ViewModel?.LocateInNv2();
    private void OnRoute(object? sender, RoutedEventArgs e) => ViewModel?.PreviewRoute();
    private void OnIsolate(object? sender, RoutedEventArgs e) => ViewModel?.IsolateSelection();
    private void OnAll(object? sender, RoutedEventArgs e) => ViewModel?.ClearFilter();
    private void OnFilter(object? sender, RoutedEventArgs e) => ViewModel?.ApplyHeightFilter();
    private void OnFocus(object? sender, RoutedEventArgs e) => ViewModel?.Focus();
    private void OnDiscard(object? sender, RoutedEventArgs e) => ViewModel?.Discard();
    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        try { if (ViewModel is { } vm) await vm.OpenCandidateAsync(); }
        catch (Exception exception) { MessageDialog.Error("Navigation Open", exception.Message); }
    }
    private async void OnGenerate(object? sender, RoutedEventArgs e)
    {
        try { if (ViewModel is { } vm) await vm.GenerateNavigationAsync(); }
        catch (Exception exception) { MessageDialog.Error("Navigation Generate", exception.Message); }
    }
    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        try { if (ViewModel is { } vm) await vm.SaveAsync(); }
        catch (Exception exception) { MessageDialog.Error("Navigation Save", exception.Message); }
    }
    private async void OnSaveAs(object? sender, RoutedEventArgs e) => await SaveCopyAsync(null);
    private async void OnExportLittle(object? sender, RoutedEventArgs e) => await SaveCopyAsync(Endianness.Little);
    private async void OnExportBig(object? sender, RoutedEventArgs e) => await SaveCopyAsync(Endianness.Big);
    private async System.Threading.Tasks.Task SaveCopyAsync(Endianness? conversion)
    {
        if (ViewModel is not { } vm || vm.SelectedExtension is not { } extension || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = conversion == null ? "Save navigation as a new file" : $"Export {conversion}-endian navigation", DefaultExtension = extension.TrimStart('.'),
                SuggestedFileName = "navigation" + extension,
                FileTypeChoices = [new FilePickerFileType("Navigation") { Patterns = ["*" + extension] }]
            });
            if (file?.TryGetLocalPath() is { } path)
            {
                var destination = WorkspacePath.Physical(path);
                if (conversion is { } endian) await vm.ExportConvertedAsync(destination, endian);
                else await vm.SaveSelectedAsAsync(destination);
            }
        }
        catch (Exception exception) { MessageDialog.Error("Navigation Save As", exception.Message); }
    }
}

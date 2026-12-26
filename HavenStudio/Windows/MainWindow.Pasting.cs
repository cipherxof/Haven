using System.Threading.Tasks;
using Avalonia;
using Avalonia.Interactivity;
using HavenStudio.Editors;

namespace HavenStudio.Windows;

/// <summary>Copying things on the map, also from one stage to another.</summary>
public partial class MainWindow
{
    private MapClip? _clip;

    internal bool CanPaste => _clip != null && _viewModel.HasStage;

    internal void CopySelection() => _clip = _viewModel.MapEditor.CopySelected() ?? _clip;

    /// <summary>Pastes where the pointer is, or else where the user clicked last or in the middle of the view.</summary>
    internal Task PasteAtPointerAsync() => PasteAsync(
        _lastViewportPointerPosition is { } point
            ? _viewModel.MapEditor.FindSurface(point, _viewModel.ViewportControl)
            : _viewModel.MapEditor.SpawnPosition);

    /// <summary>Pastes where the menu was opened.</summary>
    internal Task PasteHereAsync() => PasteAsync(_viewModel.MapEditor.SpawnPosition);

    /// <summary>Pastes where the things were when they were copied, which can be in another stage.</summary>
    internal Task PasteInPlaceAsync() => PasteAsync(place: null);

    private Task PasteAsync(OpenTK.Mathematics.Vector3? place) => _clip is { } clip && CanPaste
        ? RunGcxOperationAsync(token => _viewModel.MapEditor.PasteAsync(
            clip, place, _viewModel.Prefabs.TargetProcedure, cancellationToken: token))
        : Task.CompletedTask;

    private void OnCopySelection(object? sender, RoutedEventArgs e) => CopySelection();
    private async void OnPaste(object? sender, RoutedEventArgs e) => await PasteHereAsync();
    private async void OnPasteInPlace(object? sender, RoutedEventArgs e) => await PasteInPlaceAsync();
}

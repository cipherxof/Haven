using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Interactivity;
using HavenStudio.Editors;
using HavenStudio.Services.Workspace;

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
        ? RunWithGameAsync(async token =>
        {
            var stage = _viewModel.Workspace;
            if (await ConfirmFilesAsync(clip, token) is { } files && ReferenceEquals(stage, _viewModel.Workspace))
            {
                await _viewModel.MapEditor.PasteAsync(clip, place, _viewModel.Prefabs.Target.Procedure, files, token);
            }
        })
        : Task.CompletedTask;

    /// <summary>Objects bring their models along when they come from another stage.</summary>
    /// <returns>Null when the user does not want the copy.</returns>
    private async Task<IReadOnlyList<WorkspaceChange>?> ConfirmFilesAsync(MapClip clip, CancellationToken token)
    {
        // The parts of a model are only copied as they are, and the two byte orders cannot be mixed.
        if (clip.Objects.Count == 0 ||
            clip.Files is not { Snapshot: not null } source ||
            ReferenceEquals(source, _viewModel.Workspace) ||
            source.Endianness != _viewModel.Workspace?.Endianness)
        {
            return [];
        }
        return await ConfirmModelsAsync(
            source,
            clip.Objects.Select(item => item.ModelHash).ToHashSet(),
            clip.Objects is [var only] ? only.Title : $"the models of {clip.Objects.Count} objects",
            "Copy and paste",
            notes: null,
            warning: null,
            token);
    }

    private void OnCopySelection(object? sender, RoutedEventArgs e) => CopySelection();
    private async void OnPaste(object? sender, RoutedEventArgs e) => await PasteHereAsync();
    private async void OnPasteInPlace(object? sender, RoutedEventArgs e) => await PasteInPlaceAsync();
}

using System;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.GcxEditing;

namespace HavenStudio.Editors;

/// <summary>Shows the targets, goals, items and dolls of the game at their markers, where the files have them.</summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>What the script shows in all modes together.</summary>
    private EffectModels _scriptModels = EffectModels.Empty;
    private EffectModels _shownModels = EffectModels.Empty;
    private CancellationTokenSource? _gameModelLoading;

    public Task GameModelUpdateTask { get; private set; } = Task.CompletedTask;

    private void RefreshGameModels()
    {
        // One marker can have another model in another mode.
        var models = HasGameModes && SelectedGameMode.Mode is { } mode && _stageModes != null
            ? _stageModes.GetModels(mode, IsSmallRoom)
            : _scriptModels;
        if (models.IsSame(_shownModels))
        {
            return;
        }
        _shownModels = models;
        _gameModelLoading?.Cancel();
        _gameModelLoading = new CancellationTokenSource();
        GameModelUpdateTask = LoadGameModelsAsync(models, _gameModelLoading);
    }

    private async Task LoadGameModelsAsync(EffectModels models, CancellationTokenSource loading)
    {
        try
        {
            var loaded = await _gcxEditor.LoadEffectModelsAsync(models, loading.Token);
            if (loading.IsCancellationRequested || _disposed)
            {
                return;
            }
            _collisionEditor.SetGameModels(loaded);
            OutlineSelection();
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!loading.IsCancellationRequested && !_disposed)
            {
                SetManipulationStatus($"The models of the effects could not be loaded: {exception.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(_gameModelLoading, loading))
            {
                _gameModelLoading = null;
            }
            loading.Dispose();
        }
    }
}

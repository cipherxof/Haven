using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Rendering;
using HavenStudio.Editors.Lighting;
using HavenStudio.Formats.Lit;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>Draws a stage with the shaders of the game. Only stages with an lt3 file have what it needs.</summary>
public sealed partial class MapEditorViewModel
{
    private StageModelLights? _stageModelLights;
    private StageLook? _stageLook;
    private bool _showFog = true;

    /// <summary>The picture has a brightness that follows what the camera sees.</summary>
    public bool HasExposure => _sceneHost.Scene.StageLook is { HasLight: true };

    public bool LockExposure
    {
        get => _sceneHost.Scene.LockExposure;
        set
        {
            if (LockExposure == value)
            {
                return;
            }
            _sceneHost.Scene.LockExposure = value;
            _sceneHost.ViewportControl.RequestNextFrameRendering();
            OnPropertyChanged();
        }
    }

    public bool HasFog => _stageView == StageView.Game && _stageLook?.Fog != null;

    /// <summary>The fog of some stages is so thick that it hides them when the camera is far away.</summary>
    public bool ShowFog
    {
        get => _showFog;
        set
        {
            if (_showFog == value)
            {
                return;
            }
            _showFog = value;
            SetStageLook(_stageLook);
            _sceneHost.ViewportControl.RequestNextFrameRendering();
            OnPropertyChanged();
        }
    }

    private bool UsesStageLook => _gameLightingEnabled && PrimaryLightDocument is { HasStageLights: true };

    private void SetStageLook(StageLook? look)
    {
        var hadExposure = HasExposure;
        var hadFog = HasFog;
        _stageLook = look;
        _sceneHost.Scene.StageLook = look == null
            ? null
            : look with { View = _stageView, Fog = _showFog ? look.Fog : null };
        if (hadFog != HasFog)
        {
            OnPropertyChanged(nameof(HasFog));
        }
        if (hadExposure != HasExposure)
        {
            OnPropertyChanged(nameof(HasExposure));
            OnPropertyChanged(nameof(HasLooks));
        }
    }

    private void StartStageLook(IReadOnlyList<Model3D> models)
    {
        _stageModelLights = StageModelLights.Parse(_gcxEditor.StageScript.Commands);
        var look = ParseLook(CurrentLook.Commands);
        if (HasExposure)
        {
            // The light that the models have stays until the new one is ready.
            SetStageLook(_lookPreview ?? look);
        }

        LightObjects(models, look.Hemisphere);

        var files = new Dictionary<LitDocumentSession, LitFile>();
        var work = new List<(StageLightBaker.Input Input, LitFile File)>();
        foreach (var (input, session) in FindStageMeshes(models))
        {
            if (!files.TryGetValue(session, out var file))
            {
                // The baker works in the background, and the user can change the lights meanwhile.
                files[session] = file = session.Document.Clone();
            }
            work.Add((input, file));
        }

        var cancellation = new CancellationTokenSource();
        _lightingBakeCancellation = cancellation;
        _lightingUpdateTask = BakeStageLookAsync(work, look, ++_lightingBakeVersion, cancellation);
    }

    private async Task BakeStageLookAsync(
        IReadOnlyList<(StageLightBaker.Input Input, LitFile File)> work,
        StageLook look,
        int version,
        CancellationTokenSource cancellation)
    {
        try
        {
            var lights = new byte[work.Count][];
            await Task.Run(
                () => Parallel.For(
                    0,
                    work.Count,
                    new ParallelOptions
                    {
                        CancellationToken = cancellation.Token,
                        MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2)
                    },
                    index => lights[index] = StageLightBaker.Bake(work[index].File, work[index].Input, cancellation.Token)!),
                cancellation.Token);
            if (cancellation.IsCancellationRequested || version != _lightingBakeVersion || _disposed)
            {
                return;
            }

            for (var index = 0; index < work.Count; index++)
            {
                work[index].Input.Mesh.SetLight(lights[index]);
            }
            SetStageLook(_lookPreview ?? look);
            _sceneHost.ViewportControl.RequestNextFrameRendering();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!_disposed && version == _lightingBakeVersion)
            {
                SetManipulationStatus($"Lighting preview failed: {exception.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(_lightingBakeCancellation, cancellation))
            {
                _lightingBakeCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private void LightMovedModels(IReadOnlyCollection<Model3D> models)
    {
        if (_lightingBakeCancellation != null || !HasExposure)
        {
            // The light on its way is that of the place from before.
            ApplyGameLighting();
            return;
        }
        LightObjects(models, _stageLook!.Hemisphere);
        foreach (var (input, session) in FindStageMeshes(models))
        {
            input.Mesh.SetLight(StageLightBaker.Bake(session.Document, input));
        }
    }

    private IEnumerable<(StageLightBaker.Input Input, LitDocumentSession Session)> FindStageMeshes(IEnumerable<Model3D> models)
    {
        foreach (var model in models.Where(model => model.StageMesh != null).DistinctBy(model => model.StageMesh))
        {
            var session = PrimaryLightDocument!;
            var light = _stageModelLights?.Find(model.NameHash);
            if (light != null)
            {
                session = light.LightFile is { } name
                    ? _lightDocuments.FirstOrDefault(document => document.HasStageLights && document.NameHash == name) ?? session
                    : null;
            }
            if (session != null)
            {
                yield return (new(model.StageMesh!, model.GetModelMatrix(), light ?? new(Vector3.One, 0, null)), session);
            }
            else
            {
                model.StageMesh!.SetLight(null);
            }
        }
    }
}

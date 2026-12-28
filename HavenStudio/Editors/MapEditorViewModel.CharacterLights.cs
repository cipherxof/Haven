using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using Avalonia3DControl.Rendering;
using HavenStudio.Formats.Lit;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>The lights for characters and objects: boxes that say how something in them looks.</summary>
public sealed partial class MapEditorViewModel
{
    private IEnumerable<LitFile> CharacterLightFiles => _lightDocuments
        .Where(session => session.HasStageLights)
        .Select(session => session.Document);

    /// <summary>Gives the objects of the script the light of the boxes that they stand in.</summary>
    /// <param name="stage">The light where no box is.</param>
    private void LightObjects(IEnumerable<Model3D> models, StageHemisphere stage)
    {
        foreach (var model in models)
        {
            if (model.StageMaterial is { Shader: StageShader.Object } && _sceneHost.TryGetPlacement(model, out _))
            {
                model.Hemisphere = CharacterLightSampler.Sample(CharacterLightFiles, model.Position, stage);
            }
        }
    }
}

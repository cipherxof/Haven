using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;

namespace HavenStudio.Editors.GcxEditing;

/// <summary>A model at one marker.</summary>
/// <param name="Source">The model as it was loaded. It is only once in memory, with its textures.</param>
/// <param name="Models">Copies of the models of the source, in the same order.</param>
/// <param name="IsTurned">Whether it is turned like the marker.</param>
public sealed record EffectPart(MdnSceneBatch Source, IReadOnlyList<Model3D> Models, bool IsTurned);

/// <summary>What the game shows at the markers of a stage, loaded from its files.</summary>
public sealed class EffectModelSet(EffectModels effects, IReadOnlyDictionary<EffectModel, MdnSceneBatch?> sources)
{
    public static EffectModelSet Empty { get; } = new(EffectModels.Empty, new Dictionary<EffectModel, MdnSceneBatch?>());

    /// <summary>
    /// The models for one marker. Their height is part of their geometry, so all of them stand at the position of the
    /// marker. Empty when the game shows nothing there, or when one of the models is missing.
    /// </summary>
    public IReadOnlyList<EffectPart> Create(GeoEffect marker, GeoEffect? folder)
    {
        ArgumentNullException.ThrowIfNull(marker);
        var parts = new List<EffectPart>();
        foreach (var model in effects[marker, folder])
        {
            if (sources.GetValueOrDefault(model) is not { } source)
            {
                return [];
            }
            parts.Add(new EffectPart(source, source.Models.Select(original => original.Copy()).ToArray(), model.IsTurned));
        }
        return parts;
    }
}

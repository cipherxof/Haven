using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Rendering;

namespace HavenStudio.Editors;

/// <param name="ToolTip">What it helps to find.</param>
public sealed record InspectionView(ViewportShading Shading, string Name, string ToolTip);

/// <summary>Shows one part of the look of a stage at a time, to find out where a mistake comes from.</summary>
public sealed partial class MapEditorViewModel
{
    private static readonly InspectionView[] AllInspectionViews =
    [
        new(ViewportShading.Textures, "Textures", "The textures with their layers, without light"),
        new(ViewportShading.Normals, "Normals", "Where the surfaces point, with their normal maps. Surfaces with the same direction have the same color"),
        new(ViewportShading.VertexColors, "Vertex colors", "The shading that is painted on the models. White where a model has none"),
        new(ViewportShading.Light, "Light", "The lights, the sun and the shadows on gray surfaces")
    ];

    private StageView _stageView;
    private InspectionView _inspectionView = AllInspectionViews[0];

    /// <summary>Only an lt3 file has the light that can be shown alone.</summary>
    public IReadOnlyList<InspectionView> InspectionViews => PrimaryLightDocument is { HasStageLights: true }
        ? AllInspectionViews
        : AllInspectionViews.Where(view => view.Shading != ViewportShading.Light).ToArray();

    public bool IsInspecting
    {
        get => AllInspectionViews.Any(view => view.Shading == Shading);
        set => SetShading(InspectionViews.Contains(_inspectionView) ? _inspectionView.Shading : AllInspectionViews[0].Shading, value);
    }

    /// <summary>The view that is shown, or that will be shown next.</summary>
    public InspectionView? InspectionView
    {
        get => _inspectionView;
        set
        {
            // The list of the window has no choice for a moment when its entries change.
            if (value != null)
            {
                Shading = value.Shading;
            }
        }
    }

    /// <summary>These views need no lights, so they also work for stages without any.</summary>
    private bool ShowsUnlitPart => _stageView is StageView.Textures or StageView.Normals or StageView.VertexColors;

    private static StageView GetStageView(ViewportShading shading) => shading switch
    {
        ViewportShading.Textures => StageView.Textures,
        ViewportShading.Normals => StageView.Normals,
        ViewportShading.VertexColors => StageView.VertexColors,
        ViewportShading.Light => StageView.Light,
        _ => StageView.Game
    };

    /// <returns>Whether the picture has to be made again.</returns>
    private bool SetStageView(StageView view)
    {
        if (_stageView == view)
        {
            return false;
        }
        _stageView = view;
        _inspectionView = AllInspectionViews.FirstOrDefault(entry => GetStageView(entry.Shading) == view) ?? _inspectionView;
        return true;
    }
}

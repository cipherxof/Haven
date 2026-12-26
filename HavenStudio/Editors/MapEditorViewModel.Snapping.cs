using System.Collections.Generic;
using HavenStudio.Rendering;

namespace HavenStudio.Editors;

/// <summary>Moving and turning in steps.</summary>
public sealed partial class MapEditorViewModel
{
    public static IReadOnlyList<int> SnapSteps { get; } = [10, 50, 100, 250, 500, 1000];

    /// <summary>Whether a drag moves in steps of <see cref="SnapStep"/> and turns in large steps.</summary>
    public bool IsSnapping
    {
        get => SettingsStore.Current.IsSnapping;
        set
        {
            if (IsSnapping != value)
            {
                SettingsStore.Current.IsSnapping = value;
                OnPropertyChanged(nameof(IsSnapping));
            }
        }
    }

    public int SnapStep
    {
        get => SettingsStore.Current.SnapStep;
        set
        {
            // An empty choice of the list arrives as 0.
            if (value > 0 && SnapStep != value)
            {
                SettingsStore.Current.SnapStep = value;
                OnPropertyChanged(nameof(SnapStep));
            }
        }
    }

    public string SnapToolTip =>
        $"Move in steps and turn by {MapManipulationController.CoarseTurnStep}° (N). Hold Ctrl during a drag to switch this for a moment.";

    private int GetDragStep(bool isSwitched) => IsSnapping != isSwitched ? SnapStep : 0;
}

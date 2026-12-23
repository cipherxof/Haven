using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia3DControl.Rendering;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Editors.Lighting;
using HavenStudio.Rendering;

namespace HavenStudio.Editors;

/// <summary>Edits the look of the stage: its sun, sky, fog and picture.</summary>
public sealed partial class MapEditorViewModel : ILookEditor
{
    /// <summary>A look with a value that is not in the script yet, while the user drags it.</summary>
    private StageLook? _lookPreview;

    /// <summary>The values of <see cref="SelectedLook"/>.</summary>
    public StageLookEntity LookSettings { get; }

    /// <summary>Selects the settings of the look, so that the inspector shows them.</summary>
    public void SelectLookSettings()
    {
        if (LookSettings.IsAvailable)
        {
            SelectedOutlineItem = LookSettings;
        }
    }

    void ILookEditor.Preview(LookSetting setting, IReadOnlyList<int> numbers)
    {
        // Without the shaders of the game the sun is part of the baked colors, which take too long to follow.
        if (!HasExposure)
        {
            return;
        }
        var commands = CurrentLook.Commands.ToArray();
        var index = Array.FindIndex(commands, command => command.Kind == setting.Command);
        commands[index] = commands[index].WithNumbers(setting.Option, numbers);
        _lookPreview = ParseLook(commands);
        SetStageLook(_lookPreview);
        _sceneHost.ViewportControl.RequestNextFrameRendering();
    }

    void ILookEditor.Change(LookSetting setting, IReadOnlyList<int> numbers) =>
        ChangeLook(LookSettings.Describe(setting), [new LookChange(setting.Command, setting.Option, numbers)]);

    /// <summary>Gives <see cref="SelectedLook"/> values of another look, as one step that can be undone.</summary>
    /// <param name="stage">The name of the stage that the other look is from.</param>
    /// <param name="sections">The titles of the sections to take.</param>
    public void LoadLook(string stage, StageLookEntity look, IReadOnlyCollection<string> sections)
    {
        ArgumentNullException.ThrowIfNull(look);
        ArgumentNullException.ThrowIfNull(sections);
        var changes = LookSettings.FindChanges(look, sections);
        if (changes.Count == 0)
        {
            SetManipulationStatus($"This map already has the light settings of {stage}.");
            return;
        }
        SetManipulationStatus(string.Empty);
        ChangeLook($"load light settings of {stage}", changes);
    }

    private void ChangeLook(string description, IReadOnlyList<LookChange> changes)
    {
        try
        {
            using var step = _history.BeginGroup(description);
            foreach (var (before, after) in _gcxEditor.UpdateLook(CurrentLook.Name, changes))
            {
                _history.RecordApplied(
                    description, () => ReturnToScript(after, before), () => ReturnToScript(before, after));
            }
            step.Complete();
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
        {
            SetManipulationStatus(exception.Message);
            RefreshLookSettings();
            ApplyGameLighting();
        }
    }

    private StageLook ParseLook(IReadOnlyList<ScriptCommand> commands) =>
        StageLookParser.Parse(commands, PrimaryLightDocument?.Document);

    private void RefreshLookSettings()
    {
        _lookPreview = null;
        var wasAvailable = LookSettings.IsAvailable;
        LookSettings.Read(
            CurrentLook.Commands,
            ParseLook(CurrentLook.Commands),
            Looks.Count > 1 ? CurrentLook.Name : "Set by the script of the stage");
        if (LookSettings.IsAvailable == wasAvailable)
        {
            return;
        }
        if (!LookSettings.IsAvailable && _selectedEntity is StageLookEntity)
        {
            SetSelectedEntity(null, null);
        }
        RefreshLightOutline();
    }
}

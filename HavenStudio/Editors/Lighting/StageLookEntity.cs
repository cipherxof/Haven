using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia3DControl.Rendering;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.Lighting;

/// <summary>The settings of one script command. A stage without the command does not have them.</summary>
public sealed class LookSection(string title, uint[] kinds, params LookSetting[] settings) : INotifyPropertyChanged
{
    public string Title { get; } = title;
    public IReadOnlyList<LookSetting> Settings { get; } = settings;
    public bool IsAvailable { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Read(IReadOnlyList<ScriptCommand> commands, StageLook look)
    {
        // The first command of a kind counts, like when the look is drawn.
        var command = kinds
            .Select(kind => commands.FirstOrDefault(command => command.Kind == kind))
            .FirstOrDefault(command => command != null);
        foreach (var setting in Settings)
        {
            setting.Read(command, look);
        }
        IsAvailable = command != null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAvailable)));
    }
}

/// <summary>The look that the map shows: its sun, sky, fog and picture. All of it is in the script of the stage.</summary>
public sealed record StageLookEntity : MapEntity, INotifyPropertyChanged
{
    private const int Thousand = 1000;
    private const int Hundred = 100;

    public StageLookEntity(ILookEditor editor)
        : base("Sun, sky and fog")
    {
        Sections =
        [
            new LookSection("Sun", [StageLookParser.SunCommand],
                new LookDirection(editor, "Direction", "Where the sunlight goes.", "dir", isVector: true,
                    look => look.Sun.Direction),
                new LookColor(editor, "Color", "The sunlight on the stage.", "color", Thousand,
                    look => look.Sun.Color),
                new LookColor(editor, "On objects", "The sunlight on objects and characters.", "chara_color", Thousand,
                    look => look.Sun.ObjectColor) { FollowsAnother = true }),
            new LookSection("Light around objects", [StageLookParser.SunCommand],
                new LookDirection(editor, "Direction", "Where the light of the front color goes.", "hemispherelight_rot",
                    isVector: false, look => look.Hemisphere.Direction),
                new LookColor(editor, "Front", "On the sides of objects that face this light.",
                    "hemispherelight_frontcolor", Thousand, look => look.Hemisphere.FrontColor),
                new LookColor(editor, "Back", "On the sides of objects that face away from it.",
                    "hemispherelight_backcolor", Thousand, look => look.Hemisphere.BackColor)),
            new LookSection("Sky", [StageScript.SkyCommand],
                new LookColor(editor, "Color", "Multiplies the colors of the sky.", "adjust_color", Thousand,
                    look => look.Sky.Color),
                new LookNumber(editor, "Fog", "How much of the fog the sky has. 1000 is all of it.", "fog", 1, 0,
                    look => look.Sky.FogCover is { } cover ? [cover * Thousand] : null)),
            new LookSection("Fog", [StageLookParser.FogCommand, StageLookParser.FogObjectCommand],
                new LookColor(editor, "Color", "The color of the fog.", "rgb", Thousand,
                    look => look.Fog!.Color),
                new LookNumber(editor, "Starts at", "The distance from the camera where the fog starts.", "near", 1, 0,
                    look => [look.Fog!.Near]),
                new LookNumber(editor, "Full at", "The distance from the camera where the fog would cover everything without its limits.", "far", 1, 0,
                    look => [look.Fog!.Far]),
                new LookNumber(editor, "Least", "The fog covers at least this much. 1000 is everything.", "limit", 2, 0,
                    ReadFogLimit),
                new LookNumber(editor, "Most", "The fog covers at most this much. 1000 is everything.", "limit", 2, 1,
                    ReadFogLimit)),
            new LookSection("Exposure", [StageLookParser.ExposureCommand],
                new LookNumber(editor, "Brightness", "The brightness that the picture is brought to.", "middle_gray", 1, 0,
                    look => [look.Exposure.Key * Hundred]),
                new LookNumber(editor, "Offset", "Makes the picture brighter by this many hundredths of a stop.",
                    "ev_offset", 1, 0, look => [look.Exposure.OffsetStops * Hundred]),
                new LookNumber(editor, "White, least",
                    "The brightest place counts as at least this bright, in hundredths of a stop.", "min_ae", 1, 0,
                    look => [look.Exposure.LeastStops * Hundred]),
                new LookNumber(editor, "White, most",
                    "The brightest place counts as at most this bright, in hundredths of a stop.", "max_ae", 1, 0,
                    look => [look.Exposure.MostStops * Hundred])),
            new LookSection("Glow", [StageLookParser.BloomCommand],
                new LookNumber(editor, "Starts at", "Places that are brighter than this glow. 1000 is white.", "threshold",
                    1, 0, look => [look.Bloom.Threshold * Thousand]),
                new LookNumber(editor, "Strength", "How strong the glow is. 1000 is the usual strength.", "scale", 1, 0,
                    look => [look.Bloom.Scale * Thousand])),
            new LookSection("Color filter", [StageLookParser.ColorFilterCommand],
                new LookColor(editor, "Color", "Multiplies the colors of the picture.", "scale", Hundred,
                    look => look.ColorFilter.Scale),
                new LookNumber(editor, "Gray", "How much of the color goes, in percent.", "mono", 1, 0,
                    look => [look.ColorFilter.Gray * Hundred]),
                new LookNumber(editor, "Brightness", "Added to the picture, in percent.", "bright", 1, 0,
                    look => [look.ColorFilter.Brightness * Hundred]),
                new LookNumber(editor, "Contrast", "0 changes nothing.", "contrast", 1, 0,
                    look => [look.ColorFilter.Contrast * Hundred]))
        ];
    }

    public IReadOnlyList<LookSection> Sections { get; }

    /// <summary>The conditions of the look, for a script with several.</summary>
    public string Subtitle { get; private set; } = string.Empty;

    /// <summary>Whether the script sets anything that can be edited.</summary>
    public bool IsAvailable => Sections.Any(section => section.IsAvailable);

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Read(IReadOnlyList<ScriptCommand> commands, StageLook look, string subtitle)
    {
        foreach (var section in Sections)
        {
            section.Read(commands, look);
        }
        Subtitle = subtitle;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    /// <summary>What an edit of a setting is called in the undo history.</summary>
    internal string Describe(LookSetting setting) =>
        $"change {Sections.First(section => section.Settings.Contains(setting)).Title} {setting.Label}".ToLowerInvariant();

    /// <summary>What gives this look the values of another one.</summary>
    /// <param name="titles">The sections to take.</param>
    internal IReadOnlyList<LookChange> FindChanges(StageLookEntity other, IReadOnlyCollection<string> titles) =>
        PairWith(other)
            .Where(pair => titles.Contains(pair.Section.Title))
            .Select(pair => pair.Mine.FindChange(pair.Theirs))
            .OfType<LookChange>()
            // The two limits of the fog are one option.
            .DistinctBy(change => (change.Command, change.Option))
            .ToArray();

    /// <summary>The sections with at least one value that can come from another look.</summary>
    internal IReadOnlyList<string> FindShared(StageLookEntity other) =>
        PairWith(other)
            .Where(pair => pair.Mine.CanEdit && pair.Theirs.IsAvailable)
            .Select(pair => pair.Section.Title)
            .Distinct()
            .ToArray();

    /// <summary>The values that this look has and another one does not, such as the sky of an indoor map.</summary>
    internal IReadOnlyList<string> FindMissingIn(StageLookEntity other) =>
        PairWith(other)
            .Where(pair => pair.Mine.IsAvailable && !pair.Theirs.IsAvailable)
            .GroupBy(pair => pair.Section)
            .SelectMany(group => group.Count() == group.Key.Settings.Count
                ? [group.Key.Title]
                : group.Select(pair => $"{group.Key.Title} {pair.Mine.Label}"))
            .Select(name => name.ToLowerInvariant())
            .ToArray();

    // Every look has the same settings in the same order.
    private IEnumerable<(LookSection Section, LookSetting Mine, LookSetting Theirs)> PairWith(StageLookEntity other) =>
        Sections.Zip(other.Sections).SelectMany(sections => sections.First.Settings
            .Zip(sections.Second.Settings, (mine, theirs) => (sections.First, mine, theirs)));

    private static float[] ReadFogLimit(StageLook look) =>
        [look.Fog!.LeastCover * Thousand, look.Fog.MostCover * Thousand];
}

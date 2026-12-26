using System.Collections.Generic;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Editors.MapCheck;
using HavenStudio.Formats.Zon;

namespace HavenStudio.Editors.MapChanges;

/// <summary>What changed, in the order of the list.</summary>
public enum ChangedThing
{
    Object,
    Effect,
    Light,
    Camera,
    Navigation,
    Collision,
    Script,
    File
}

public enum ChangeKind
{
    Added,
    Moved,
    Turned,
    Changed,
    Deleted
}

/// <param name="Text">What happened to it.</param>
/// <param name="Target">Where it is, or where it was before it was deleted. Null when it has no place.</param>
/// <param name="Original">What it was before. Null when it cannot be given back on its own.</param>
public sealed record MapChange(
    ChangedThing Thing,
    ChangeKind Kind,
    string Name,
    string Text,
    MapTarget? Target = null,
    OriginalState? Original = null)
{
    public bool CanTakeBack => Original != null;
}

/// <param name="Skipped">The parts of the stage that could not be compared.</param>
public sealed record MapChangesReport(IReadOnlyList<MapChange> Changes, IReadOnlyList<SkippedCheck> Skipped);

/// <summary>
/// What a changed thing was before, and what it was when the list was made. It is only given back when the user did not
/// change it again since.
/// </summary>
public abstract record OriginalState;

/// <param name="Before">The object of the original script, with its command.</param>
public sealed record OriginalObject(
    ObjectTarget Target, ObjectState Now, PlacedModelReference Before) : OriginalState;

public sealed record OriginalEffect(MarkerTarget Target, EffectState Before, EffectState Now) : OriginalState;

public sealed record OriginalLight(MapTarget Target, LightState Before, LightState Now) : OriginalState;

public sealed record OriginalCamera(int Index, StageCamera Before, StageCamera Now) : OriginalState;

public sealed record OriginalNode(int Zone, int Node, ZonNode Before, ZonNode Now) : OriginalState;

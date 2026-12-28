using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Formats.Lit;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.MapChanges;

internal sealed partial class StageComparer
{
    private static IEnumerable<MapChange> CompareLights(LightDocument document, byte[] bytes)
    {
        var file = document.Path.FileName;
        var (before, now) = (LightFile.Read(LitFile.Read(new MemoryStream(bytes))), document.Lights);
        if (before.Global.State != now.Global.State)
        {
            yield return Describe($"The global light of {file}", before.Global, now.Global);
        }
        var lights = ListMatcher.FindChanges(
            before.Lights, now.Lights, item => item.State.Kind, item => item.State, GetPlace);
        foreach (var (old, light) in lights.SelectMany(Separate))
        {
            var name = $"A {LightEntity.KindName((light ?? old)!.State.Kind).ToLowerInvariant()} light of {file}";
            yield return (old, light) switch
            {
                (null, _) => new MapChange(ChangedThing.Light, ChangeKind.Added, name, "was added", light!.Target),
                (_, null) => new MapChange(
                    ChangedThing.Light, ChangeKind.Deleted, name, "was deleted", WhereItWas(GetPlace(old))),
                _ => Describe(name, old, light)
            };
        }
        // The groups of lights that were added or deleted are clear from their lights.
        foreach (var (old, group) in ListMatcher.FindChanges(
                     before.Groups, now.Groups, item => item.Type, item => (item.FollowsLights ? default : item.Bounds, item.Pad), item => (item.Bounds.Min.Xyz + item.Bounds.Max.Xyz) / 2))
        {
            if (old != null && group != null)
            {
                yield return new MapChange(
                    ChangedThing.Light, ChangeKind.Changed, $"Light group {group.Index} of {file}",
                    old.Pad == group.Pad ? "was given other bounds" : $"was put into layer {group.Pad} instead of {old.Pad}",
                    group.Target);
            }
        }
    }

    /// <summary>A parallel light shines everywhere in its box and has no position.</summary>
    private static Vector3? GetPlace(LightItem item) =>
        item.State.Position ?? (item.State.Box is { } box ? (box.Min + box.Max) / 2 : null);

    /// <summary>
    /// Lights have no names. One that shines somewhere else, in another color and with another reach, has nothing left
    /// of the old one, so that one was deleted and this one added.
    /// </summary>
    private static IEnumerable<(LightItem? Before, LightItem? Now)> Separate((LightItem? Before, LightItem? Now) change) =>
        change is ({ State: var old }, { State: var state }) &&
        old.Position is { } from && state.Position is { } to &&
        Vector3.Distance(from, to) > Math.Max(old.Range, state.Range) &&
        old.Color != state.Color && old.Range != state.Range
            ? [(change.Before, null), (null, change.Now)]
            : [change];

    /// <summary>The bounds of a box and its place are clear from where the light is.</summary>
    private static bool HasSameShape(LitCharacterArea? before, LitCharacterArea? now) =>
        (before?.HalfSize, before?.FadeMin, before?.FadeMax, before?.Rotation) ==
        (now?.HalfSize, now?.FadeMin, now?.FadeMax, now?.Rotation);

    private static MapChange Describe(string name, LightItem before, LightItem now)
    {
        var (old, state) = (before.State, now.State);
        // The box goes where the light goes.
        var others = new[]
        {
            old.Color != state.Color || old.Ambient != state.Ambient ? "given another color" : null,
            (old.Range, old.Length, old.Umbra, old.Penumbra, old.Force) != (state.Range, state.Length, state.Umbra, state.Penumbra, state.Force)
                ? "given another reach or strength"
                : null,
            old.BoxRange != state.BoxRange || old.Box != state.Box || !HasSameShape(old.Area, state.Area) ? "given another box" : null,
            old.Rest != state.Rest ? "given other flags" : null
        };
        var (kind, text) = Describe(
            old.Position != state.Position ? Moved(old.Position ?? Vector3.Zero, state.Position ?? Vector3.Zero) : null,
            old.Direction != state.Direction,
            others.OfType<string>());
        return new MapChange(
            ChangedThing.Light, kind, name, text, now.Target,
            old.Rest == state.Rest ? new OriginalLight(now.Target, old, state) : null);
    }
}

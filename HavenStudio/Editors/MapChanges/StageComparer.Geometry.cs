using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HavenStudio.Formats.Geo;
using HavenStudio.Utils;

namespace HavenStudio.Editors.MapChanges;

internal sealed partial class StageComparer
{
    private IEnumerable<MapChange> CompareGeometry(byte[] bytes)
    {
        var before = new GeomFile(new MemoryStream(bytes), _before.Endianness);
        var now = _now.Map.Geometry ?? throw new InvalidDataException("No GEOM is open.");
        _geometryBefore = before;
        // The script does not place an object any more when its marker is gone, so that needs the old markers.
        var models = _now.ModelsOnMarkers
            .Concat(_now.Map.Script is { } script ? EditedStage.FindModelsOnMarkers(FindObjects(script, before)) : [])
            .Distinct()
            .ToLookup(item => item.Marker, item => item.Model);
        return
        [
            .. CompareEffects(EffectItem.ReadAll(before.GeoEffects), _now.Effects, models),
            .. CompareCollision(before, now)
        ];
    }

    /// <param name="models">The objects on the markers.</param>
    private IEnumerable<MapChange> CompareEffects(
        IReadOnlyList<EffectItem> before, IReadOnlyList<EffectItem> now, ILookup<uint, uint> models)
    {
        var changes = ListMatcher.FindChanges(
            before,
            now,
            item => (item.State.Folder, item.State.Name),
            item => item.State,
            item => item.State.HasPosition ? item.State.Position : null);
        // Its place tells which marker has a new name. A folder has none.
        changes = ListMatcher.PairAgain(
            changes, item => item.State.HasPosition ? item.State with { Name = 0 } : null, mustBeOnly: true);
        changes = ListMatcher.PairAgain(changes, item => item.State with { Folder = string.Empty }, mustBeOnly: true);
        return changes.Select(change => Describe(change.Before, change.Now, NameEffect((change.Now ?? change.Before)!.State.Name)));

        // Most objects of a map stand on a marker without a known name.
        string NameEffect(uint name) => models[name].Any()
            ? $"{string.Join(", ", models[name].Select(_now.Map.NameModel))} on {NameHash(name)}"
            : NameHash(name);
    }

    private static MapChange Describe(EffectItem? before, EffectItem? now, string name)
    {
        if (before == null)
        {
            return new MapChange(ChangedThing.Effect, ChangeKind.Added, name, "was added", new MarkerTarget(now!.Marker));
        }
        if (now == null)
        {
            return new MapChange(
                ChangedThing.Effect, ChangeKind.Deleted, name, "was deleted",
                WhereItWas(before.State.HasPosition ? before.State.Position : null));
        }
        var (old, state) = (before.State, now.State);
        // Haven gives a marker room for a rotation when it is turned for the first time.
        var hasSameLayout = old.Layout == state.Layout || GeoEffectLayout.WithRotationSlot(old.Layout) == state.Layout;
        var others = new List<string>();
        if (old.Name != state.Name)
        {
            others.Add($"called {NameHash(old.Name)} before");
        }
        if (old.Folder != state.Folder)
        {
            others.Add("put into another folder");
        }
        if (!hasSameLayout || old.Fourth != state.Fourth)
        {
            others.Add("given other values");
        }
        var (kind, text) = Describe(
            old.Position != state.Position ? Moved(old.Position, state.Position) : null, old.Rotation != state.Rotation, others);
        var target = new MarkerTarget(now.Marker);
        return new MapChange(
            ChangedThing.Effect, kind, name, text, target,
            others.Count == 0 && state.HasPosition ? new OriginalEffect(target, old, state) : null);
    }

    private static IEnumerable<MapChange> CompareCollision(GeomFile before, GeomFile now)
    {
        var (old, ground) = (ReadGround(before), ReadGround(now));
        if (DescribeCollision(old, ground) is { } text)
        {
            yield return new MapChange(
                ChangedThing.Collision,
                ChangeKind.Changed,
                "The ground and walls",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"were changed: {text}. They have {Count(ground.Polygons.Count, "polygon")} in {Count(ground.Blocks, "block")} now instead of {old.Polygons.Count:N0} in {old.Blocks:N0}."));
        }

        var (meshesBefore, meshesNow) = (ReadMeshes(before), ReadMeshes(now));
        foreach (var (hash, mesh) in meshesNow)
        {
            var name = NameMesh(hash);
            if (!meshesBefore.Remove(hash, out var other))
            {
                yield return new MapChange(ChangedThing.Collision, ChangeKind.Added, name, "was added");
            }
            else if (DescribeCollision(other, mesh) is { } change)
            {
                yield return new MapChange(ChangedThing.Collision, ChangeKind.Changed, name, $"was changed: {change}");
            }
        }
        foreach (var hash in meshesBefore.Keys)
        {
            yield return new MapChange(ChangedThing.Collision, ChangeKind.Deleted, NameMesh(hash), "was deleted");
        }

        static string NameMesh(uint hash) => $"The collision mesh {NameHash(hash)}";
    }

    private static string NameHash(uint hash) =>
        DictionaryFile.TryGetLookupName(hash, out var name) ? name : $"0x{hash:X6}";

    private static string? DescribeCollision(CollisionParts before, CollisionParts now)
    {
        var polygons = CollisionParts.Count(before.Polygons, now.Polygons);
        var shapes = CollisionParts.Count(before.Shapes, now.Shapes);
        var parts = new (int Count, string Noun, string End)[]
        {
            (polygons.OnlyNow, "polygon", "new or changed"),
            (polygons.OnlyBefore, "polygon", "gone or changed"),
            (shapes.OnlyNow, "other shape", "new or changed"),
            (shapes.OnlyBefore, "other shape", "gone or changed")
        };
        var text = parts
            .Where(part => part.Count > 0)
            .Select(part => $"{Count(part.Count, part.Noun)} {(part.Count == 1 ? "is" : "are")} {part.End}")
            .ToArray();
        return text.Length == 0 ? null : string.Join(", ", text);
    }

    private static CollisionParts ReadGround(GeomFile geometry) => CollisionParts.Read(
        geometry, geometry.GeomBlocks.Except(geometry.GeomRefBlocks.Values.SelectMany(blocks => blocks)));

    private static Dictionary<uint, CollisionParts> ReadMeshes(GeomFile geometry) => geometry.GeomRefBlocks
        .GroupBy(mesh => mesh.Key.Hash)
        .ToDictionary(group => group.Key, group => CollisionParts.Read(geometry, group.SelectMany(mesh => mesh.Value)));

    private static string Count(int count, string noun) => string.Create(
        CultureInfo.InvariantCulture, $"{count:N0} {noun}{(count == 1 ? string.Empty : "s")}");
}

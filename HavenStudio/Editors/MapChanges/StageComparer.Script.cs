using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.MapChanges;

internal sealed partial class StageComparer
{
    private const string MainScript = "main";

    /// <param name="Index">Its place in the list of the script.</param>
    private sealed record CameraItem(int Index, StageCamera Camera);

    /// <param name="Contents">A hash of everything but the objects and cameras, which are compared on their own.</param>
    private sealed record ProcedureItem(string Name, int Index, string Contents);

    private IEnumerable<MapChange> CompareScript(byte[] bytes)
    {
        var before = GcxFile.Read(new MemoryStream(bytes));
        var now = _now.Map.Script ?? throw new InvalidDataException("No script is open.");
        // The markers tell where the objects on them were.
        var geometry = _geometryBefore ??
            (_now.Geometry is { } path && _compared.Contains(path) ? _now.Map.Geometry : null);
        var objectsBefore = ObjectItem.ReadAll(FindObjects(before, geometry));

        // Procedures only have a number. When one is added or deleted, those behind it get another one.
        var isRenumbered = before.ScriptDefinitions.Count != now.ScriptDefinitions.Count;
        // The scripts with changed objects of a loop. All others are left out when the rest of a script is compared.
        var explained = new HashSet<string>();
        var changes = new List<MapChange>();
        foreach (var (old, item) in PairObjects(objectsBefore, _now.Objects, isRenumbered))
        {
            if (isRenumbered && old != null && item != null && WithoutScript(old.State) == WithoutScript(item.State))
            {
                continue;
            }
            changes.Add(Describe(old, item, isRenumbered));
            explained.UnionWith(new[] { old, item }.OfType<ObjectItem>()
                .Where(side => !side.HasOwnCommand)
                .Select(side => side.State.Key.Script));
        }
        var (camerasBefore, camerasNow) = (FindCameras(before), FindCameras(now));
        changes.AddRange(CompareCameras(camerasBefore?.Cameras ?? [], camerasNow?.Cameras ?? []));
        changes.AddRange(CompareProcedures(
            ReadProcedures(before, objectsBefore, camerasBefore),
            ReadProcedures(now, _now.Objects, camerasNow),
            isRenumbered,
            explained));
        if (!ReadTexts(before).SequenceEqual(ReadTexts(now)))
        {
            changes.Add(new MapChange(ChangedThing.Script, ChangeKind.Changed, "The texts of the script", "were changed"));
        }
        return changes;

        StageCameraList? FindCameras(Gcx script) =>
            _now.IsMgs3 ? null : StageCameraList.Find(StageScript.Read(script, _now.Names, _cancellation));
    }

    private IReadOnlyList<PlacedModelReference> FindObjects(Gcx script, GeomFile? geometry) => new GcxModelReferenceScanner()
        .Scan(script, geometry, _now.IsMgs3, _cancellation, _now.Names).PlacedModels;

    private static IReadOnlyList<(ObjectItem? Before, ObjectItem? Now)> PairObjects(
        IReadOnlyList<ObjectItem> before, IReadOnlyList<ObjectItem> now, bool isRenumbered)
    {
        // Only its place tells that an object has another model or name now, so nothing else may be there.
        var others = now.ToLookup(GetPlace);
        var replaced = before
            .GroupBy(GetPlace)
            .Where(group => group.Count() == 1 && others[group.Key].Count() == 1)
            .Select(group => (Before: group.Single(), Now: others[group.Key].Single()))
            .Where(pair => pair.Before.State.Key.Model != pair.Now.State.Key.Model ^ pair.Before.State.Rest != pair.Now.State.Rest)
            .ToArray();
        var changes = ListMatcher.FindChanges(
            before.Except(replaced.Select(pair => pair.Before)).ToArray(),
            now.Except(replaced.Select(pair => pair.Now)).ToArray(),
            item => (item.State.Key, item.State.Rest),
            item => item.State,
            item => item.State.Position);
        changes = ListMatcher.PairAgain(changes, item => WithoutScript(item.State), mustBeOnly: false);
        if (isRenumbered)
        {
            // One that also moved is still known by its name, if it is the only one that has it.
            var names = FindOnly(before).Intersect(FindOnly(now)).ToHashSet();
            changes = ListMatcher.PairAgain(
                changes, item => names.Contains(GetName(item)) ? GetName(item) : null, mustBeOnly: true);
        }
        return [.. changes, .. replaced];

        static IEnumerable<object> FindOnly(IEnumerable<ObjectItem> items) =>
            items.GroupBy(GetName).Where(group => group.Count() == 1).Select(group => group.Key);

        static object GetName(ObjectItem item) => (WithoutScript(item.State).Key, item.State.Rest);

        static object GetPlace(ObjectItem item) =>
            (item.State.Key with { Model = 0 }, item.State.Position, item.State.Rotation);
    }

    private static ObjectState WithoutScript(ObjectState state) =>
        state with { Key = state.Key with { Script = string.Empty } };

    private MapChange Describe(ObjectItem? before, ObjectItem? now, bool isRenumbered)
    {
        if (before == null || now == null)
        {
            var only = (now ?? before)!;
            var name = NameModel(only.State.Key.Model);
            return now != null
                ? new MapChange(ChangedThing.Object, ChangeKind.Added, name, "was added", now.Target)
                : new MapChange(ChangedThing.Object, ChangeKind.Deleted, name, "was deleted", WhereItWas(only.Position));
        }
        var (old, state) = (before.State, now.State);
        var others = new List<string>();
        if (old.Key.Script != state.Key.Script && !isRenumbered)
        {
            others.Add($"put into {state.Key.Script} instead of {old.Key.Script}");
        }
        if (old.Key.Model != state.Key.Model)
        {
            others.Add($"given this model instead of {NameModel(old.Key.Model)}");
        }
        if (old.Collision != state.Collision)
        {
            others.Add((old.Collision, state.Collision) switch
            {
                (0, _) => "given a collision mesh",
                (_, 0) => "left without its collision mesh",
                _ => "given another collision mesh"
            });
        }
        if (old.Rest != state.Rest)
        {
            others.Add("given other options in the script");
        }
        var (kind, text) = Describe(
            old.Position != state.Position ? Moved(old.Position ?? default, state.Position ?? default) : null,
            old.Rotation != state.Rotation,
            others);
        return new MapChange(
            ChangedThing.Object, kind, NameModel(state.Key.Model), text, now.Target,
            CanGiveBack(before, now, isRenumbered) ? new OriginalObject(now.Target, state, before.Placement) : null);
    }

    /// <summary>Its old command can take the place of the new one, as long as nobody rewrote what else is in it.</summary>
    private static bool CanGiveBack(ObjectItem before, ObjectItem now, bool isRenumbered) =>
        before.HasOwnCommand && now.HasOwnCommand && before.State.Rest == now.State.Rest &&
        (isRenumbered || before.State.Key.Script == now.State.Key.Script);

    private string NameModel(uint model) => model == 0 ? "An object without a model" : _now.Map.NameModel(model);

    private static IEnumerable<MapChange> CompareCameras(IReadOnlyList<StageCamera> before, IReadOnlyList<StageCamera> now)
    {
        var changes = ListMatcher.FindChanges(
            Number(before), Number(now), _ => 0, item => item.Camera, item => item.Camera.Position);
        foreach (var (old, item) in changes)
        {
            if (item == null)
            {
                yield return new MapChange(
                    ChangedThing.Camera, ChangeKind.Deleted, NameCamera(old!), "was deleted", WhereItWas(old!.Camera.Position));
            }
            else if (old == null)
            {
                yield return new MapChange(
                    ChangedThing.Camera, ChangeKind.Added, NameCamera(item), "was added", new CameraTarget(item.Index));
            }
            else
            {
                var (from, to) = (old.Camera, item.Camera);
                var (kind, text) = Describe(
                    from.Position != to.Position ? Moved(from.Position, to.Position) : null,
                    from.Target - from.Position != to.Target - to.Position,
                    from.Zoom != to.Zoom ? ["given another zoom"] : []);
                yield return new MapChange(
                    ChangedThing.Camera, kind, NameCamera(item), text, new CameraTarget(item.Index),
                    new OriginalCamera(item.Index, from, to));
            }
        }

        static CameraItem[] Number(IReadOnlyList<StageCamera> cameras) =>
            cameras.Select((camera, index) => new CameraItem(index, camera)).ToArray();

        static string NameCamera(CameraItem item) => $"Camera {item.Index + 1}";
    }

    private static IEnumerable<MapChange> CompareProcedures(
        IReadOnlyList<ProcedureItem> before,
        IReadOnlyList<ProcedureItem> now,
        bool isRenumbered,
        IReadOnlySet<string> explained)
    {
        // The number of a procedure is its place, as long as none was added or deleted before it.
        var changes = ListMatcher.FindChanges(
            before,
            now,
            item => item.Name == MainScript,
            item => item.Contents,
            item => isRenumbered ? null : new Vector3(item.Index, 0, 0));
        foreach (var (old, item) in changes)
        {
            yield return (old, item) switch
            {
                (null, _) => new MapChange(ChangedThing.Script, ChangeKind.Added, item!.Name, "was added"),
                (_, null) => new MapChange(ChangedThing.Script, ChangeKind.Deleted, old.Name, "was deleted"),
                _ => new MapChange(
                    ChangedThing.Script,
                    ChangeKind.Changed,
                    item.Name,
                    explained.Contains(old.Name) || explained.Contains(item.Name)
                        ? "was changed. That includes changes from the list above."
                        : "was changed")
            };
        }
    }

    private static IReadOnlyList<ProcedureItem> ReadProcedures(
        Gcx script, IReadOnlyList<ObjectItem> objects, StageCameraList? cameras)
    {
        var commands = objects
            .Where(item => item.HasOwnCommand)
            .ToLookup(item => item.State.Key.Script, item => item.Site!.CommandOffset);
        return script.ScriptDefinitions
            .Select((definition, index) => Read($"proc{index + 1}", index, definition.Script?.Bytes ?? []))
            .Prepend(Read(MainScript, 0, script.MainScript.Bytes))
            .ToArray();

        ProcedureItem Read(string name, int index, byte[] bytes)
        {
            var known = commands[name].Distinct().ToDictionary(offset => offset, _ => (GclNode?)null);
            if (cameras?.Command.Script == name)
            {
                known[cameras.Command.Node.Offset] = cameras.Write([new StageCamera(default, default, 0)]);
            }
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            try
            {
                Add(hash, new GclBytecodeReader(bytes, 0, GclDialect.Mgs4).ReadSequence(bytes.Length), known);
            }
            catch (GclException exception)
            {
                // Then a changed object also counts as a change of the procedure.
                Log.Warning(exception, "Could not read {Script} to compare it", name);
                hash.AppendData(bytes);
            }
            return new ProcedureItem(name, index, Convert.ToHexString(hash.GetHashAndReset()));
        }
    }

    /// <summary>
    /// Adds values and commands without the sizes of their blocks, which change with every object in them.
    /// </summary>
    /// <param name="known">What to add instead of a command, by its offset. Null for nothing.</param>
    private static void Add(IncrementalHash hash, List<GclNode> nodes, IReadOnlyDictionary<int, GclNode?> known)
    {
        foreach (var item in nodes)
        {
            var node = item;
            if (node.Kind == GclKind.Command && known.TryGetValue(node.Offset, out var other))
            {
                if (other == null)
                {
                    continue;
                }
                node = other;
            }
            hash.AppendData(Encoding.ASCII.GetBytes(
                $"{node.Kind} {node.Type} {node.Value} {node.Letter} {node.Arguments.Count} {Convert.ToHexString(node.Data)} ("));
            Add(hash, node.Arguments, known);
            Add(hash, node.Body, known);
            hash.AppendData(")"u8);
        }
    }

    private static IEnumerable<string> ReadTexts(Gcx script) =>
        script.StringDefinitions.Select(text => $"{text.Type} {Convert.ToHexString(text.Data)}");
}

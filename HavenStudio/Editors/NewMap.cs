using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Editors.Lighting;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;
using Serilog;

namespace HavenStudio.Editors;

/// <summary>A map that starts as a copy of a stage.</summary>
/// <param name="Source">The folder of the stage.</param>
/// <param name="Folder">The folder that gets the folder of the map.</param>
/// <param name="RemovesEffects">Only together with the objects, because the effects are those that only they use.</param>
public sealed record NewMapOptions(
    string Source,
    string Folder,
    string Name,
    bool RemovesObjects,
    bool RemovesEffects,
    bool RemovesLights,
    bool RemovesNavigation);

/// <param name="Folder">The folder of the map.</param>
/// <param name="Text">What was removed and what had to stay, for the user.</param>
public sealed record NewMapResult(string Folder, string Text);

/// <summary>
/// Makes a new map from a stage. What the game needs to start a map stays: the script with its spawns and goals, the
/// sky, the models that the stage is built of, and every file that the script names.
/// </summary>
public static class NewMap
{
    private static readonly ILogger Log = Serilog.Log.ForContext(typeof(NewMap));

    /// <summary>
    /// Commands that put up the stage itself. Some of them say where, for example to lower the sky, and look like the
    /// command of an object then.
    /// </summary>
    private static readonly HashSet<uint> StageCommands =
    [
        StageScript.SkyCommand,
        0x7187BE, // clouds
        0x7E641F // NewPutStageModelSet
    ];

    /// <summary>Has to run on the thread of the editors, but does its work on others.</summary>
    /// <exception cref="InvalidDataException">A file of the stage could not be read. Nothing was made.</exception>
    public static async Task<NewMapResult> CreateAsync(
        NewMapOptions options,
        Endianness byteOrder,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var text = string.Empty;
        var folder = await StageCopier.CopyAsync(
            options.Source,
            options.Folder,
            options.Name,
            async copy => text = await RemoveAsync(copy, options, byteOrder, progress, cancellationToken),
            progress,
            cancellationToken);
        return new NewMapResult(folder, text);
    }

    private static async Task<string> RemoveAsync(
        string folder,
        NewMapOptions options,
        Endianness byteOrder,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report("Reading the copy…");
        // Without a store for the originals, because the copy has none.
        var stage = new WorkspaceCatalog(folder, byteOrder);
        var files = await stage.ScanAsync(cancellationToken);
        var geometry = files.WithExtension(".geom").FirstOrDefault()?.Path;
        var script = files.WithExtension(".gcx").FirstOrDefault()?.Path;
        var changes = new List<WorkspaceChange>();
        var removed = new List<string>();
        var notes = new List<string>();

        if (options.RemovesObjects && script != null)
        {
            progress?.Report("Removing objects…");
            var shape = geometry == null ? null : await Task.Run(() => ReadGeometry(stage, geometry), cancellationToken);
            using var editor = new GcxEditorViewModel(new SceneHost());
            // The models are not needed, so it gets a list without files to look for them.
            editor.SetWorkspace(stage, new WorkspaceSnapshot(folder, [], []));
            editor.SetGeomFile(shape);
            await editor.LoadFromWorkspacePathAsync(script);
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Run(() =>
            {
                var before = options.RemovesEffects && shape != null ? ReadNames(stage.ReadAllBytes(script)) : null;
                var objects = CountObjects(editor.Placements);
                RemoveObjects(editor, cancellationToken);
                var edited = editor.CopyDocument();
                // Counted in the new script, because an object that cannot be removed alone can go with another one.
                var kept = CountObjects(Scan(edited, shape, cancellationToken));
                objects -= kept;
                if (objects > 0)
                {
                    changes.Add(new WorkspaceChange(script, edited));
                }
                removed.Add(Count(objects, "object"));
                if (kept > 0)
                {
                    notes.Add($"{Count(kept, "object")} stayed, because of how the script places {(kept == 1 ? "it" : "them")}. " +
                              "Delete what you do not need in Scripting.");
                }
                if (before != null && ReadNames(edited) is { } after)
                {
                    var effects = RemoveEffects(shape!, before, after);
                    if (effects > 0)
                    {
                        changes.Add(new WorkspaceChange(geometry!, WriteGeometry(shape!)));
                    }
                    removed.Add(Count(effects, "effect"));
                }
                else if (options.RemovesEffects && shape != null)
                {
                    notes.Add("The effects stayed, because a part of the script could not be read to see what it uses.");
                }
            }, cancellationToken);
        }
        await Task.Run(() =>
        {
            if (options.RemovesLights)
            {
                progress?.Report("Removing lights…");
                removed.Add(Count(RemoveLights(stage, geometry ?? script, changes, notes), "light"));
            }
            if (options.RemovesNavigation && RemoveNavigation(stage, changes, notes))
            {
                removed.Add("the navigation of bots");
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (changes.Count > 0)
            {
                progress?.Report("Saving the map…");
                stage.Apply(changes);
            }
        }, cancellationToken);
        return string.Join("\n\n", removed.Count > 0 ? notes.Prepend($"Removed: {string.Join(", ", removed)}.") : notes);
    }

    private static void RemoveObjects(GcxEditorViewModel script, CancellationToken cancellationToken)
    {
        foreach (var placement in script.Placements.Where(IsObject).ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            // One line of the script can place several objects, and they go together.
            if (!script.Placements.Contains(placement, ReferenceEqualityComparer.Instance))
            {
                continue;
            }
            try
            {
                script.RemovePlacement(placement);
            }
            catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
            {
                // The user hears about the objects that are still there.
                Log.Information(exception, "Could not remove an object with the model {Model:X6}", placement.ModelHash);
            }
        }
    }

    private static int CountObjects(IEnumerable<PlacedModelReference> placements) => placements.Count(IsObject);

    private static bool IsObject(PlacedModelReference placement) =>
        placement.Binding is not { } binding || !StageCommands.Contains(binding.Site.CommandHash);

    private static IReadOnlyList<PlacedModelReference> Scan(
        byte[] script, GeomFile? geometry, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(script, writable: false);
        return new GcxModelReferenceScanner()
            .Scan(GcxFile.Read(stream), geometry, SettingsStore.Current.IsMgs3, cancellationToken)
            .PlacedModels;
    }

    /// <summary>
    /// Removes the effects that the script named before and does not name any more. Effects that it never named stay,
    /// because the game knows some of them by itself, such as the goals of Rescue Mission.
    /// </summary>
    /// <returns>How many effects were removed, with those inside of others.</returns>
    private static int RemoveEffects(GeomFile geometry, IReadOnlySet<uint> before, IReadOnlySet<uint> after)
    {
        if (geometry.GetChunkFromType(GeoChunkType.PROPS) == null)
        {
            return 0;
        }
        var layout = GeoEffectChunkBuilder.Capture(
            geometry.GeomChunk6, geometry.GeoEffects, geometry.Reader.Endianness);
        var removed = Visit(geometry.GeoEffects);
        if (removed > 0)
        {
            geometry.GeomChunk6 = layout.Rebuild(geometry.GeoEffects);
        }
        return removed;

        int Visit(List<GeoEffect> effects)
        {
            var count = 0;
            foreach (var effect in effects.Where(effect => !after.Contains(NameOf(effect))).ToArray())
            {
                var all = TreeTraversal.Flatten([effect], child => child.Children).ToArray();
                if (before.Contains(NameOf(effect)) && !all.Any(child => after.Contains(NameOf(child))))
                {
                    effects.Remove(effect);
                    count += all.Length;
                }
                else
                {
                    count += Visit(effect.Children);
                }
            }
            return count;
        }

        static uint NameOf(GeoEffect effect) => unchecked((uint)effect.Name);
    }

    /// <summary>
    /// The files stay without lights, because the models of the stage name them. The sun is part of a file and stays, as
    /// do the lights of the sky.
    /// </summary>
    private static int RemoveLights(
        IWorkspaceCatalog stage, WorkspacePath? document, List<WorkspaceChange> changes, List<string> notes)
    {
        var removed = 0;
        foreach (var path in MapEditorViewModel.FindLightFiles(
                     stage.Snapshot!, Path.GetFileNameWithoutExtension(document?.FileName)))
        {
            try
            {
                var lights = LitDocumentSession.Load(stage, path);
                var count = lights.Document.Groups.Sum(group => group.Lights.Count);
                if (count == 0 || lights.IsSkyPass)
                {
                    continue;
                }
                lights.Document.Groups.Clear();
                changes.Add(new WorkspaceChange(path, lights.Document.ToArray()));
                removed += count;
            }
            catch (InvalidDataException exception)
            {
                notes.Add($"The lights of {path.FileName} stayed, because it could not be read: {exception.Message}");
            }
        }
        return removed;
    }

    /// <summary>Many stages of the game have no navigation, so the files can go as a whole.</summary>
    private static bool RemoveNavigation(IWorkspaceCatalog stage, List<WorkspaceChange> changes, List<string> notes)
    {
        var files = stage.Snapshot!.WithExtension(".zon")
            .Concat(stage.Snapshot.WithExtension(".nv2"))
            .Select(file => file.Path)
            .ToArray();
        changes.AddRange(files.Select(path => new WorkspaceChange(path, null)));
        if (StageManifest.Change(stage, [], files, notes) is { } manifest)
        {
            changes.Add(manifest);
        }
        return files.Length > 0;
    }

    private static GeomFile ReadGeometry(IWorkspaceCatalog stage, WorkspacePath path)
    {
        try
        {
            return new GeomFile(new MemoryStream(stage.ReadAllBytes(path), writable: false), stage.Endianness);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException($"{path.FileName} could not be read: {exception.Message}", exception);
        }
    }

    private static byte[] WriteGeometry(GeomFile geometry)
    {
        using var stream = new MemoryStream();
        geometry.Save(stream, geometry.Reader.Endianness);
        return stream.ToArray();
    }

    /// <returns>
    /// Every name in the scripts and in their lists of names, wherever it is used. Null when a script cannot be read.
    /// </returns>
    private static IReadOnlySet<uint>? ReadNames(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        var document = GcxFile.Read(stream);
        var names = new HashSet<uint>();
        try
        {
            foreach (var script in document.ScriptDefinitions.Select(definition => definition.Script).Append(document.MainScript))
            {
                if (script?.Bytes is { Length: > 0 } bytes)
                {
                    Visit(new GclBytecodeReader(bytes, 0, GclDialect.Mgs4).ReadSequence(bytes.Length));
                }
            }
        }
        catch (GclException exception)
        {
            Log.Warning(exception, "Could not read all names of a script");
            return null;
        }
        foreach (var bytes in document.StringDefinitions.Select(definition => definition.Script?.Bytes).OfType<byte[]>())
        {
            // Some lists are in the byte order of the other game, see StageModes.
            foreach (var name in MemoryMarshal.Cast<byte, uint>(bytes))
            {
                names.Add(name);
                names.Add(BinaryPrimitives.ReverseEndianness(name));
            }
        }
        return names;

        void Visit(IEnumerable<GclNode> nodes)
        {
            foreach (var node in nodes)
            {
                names.Add(ScriptWalker.GetHash(node));
                Visit(node.Arguments);
                Visit(node.Body);
            }
        }
    }

    private static string Count(int number, string noun) => number == 1 ? $"1 {noun}" : $"{number:N0} {noun}s";
}

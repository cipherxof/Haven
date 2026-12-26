using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcx;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>A script at one point in time, with the objects that it places.</summary>
public sealed record ScriptState(
    ScriptSource Source,
    byte[] Bytes,
    GcxModelReferences References,
    IReadOnlyList<PlacementState> Placements);

public sealed record PlacementState(
    PlacedModelReference Placement,
    GcxPlacementBinding Binding,
    Vector3? Position,
    Vector3? Rotation,
    uint ModelHash,
    uint? CollisionReferenceHash);

/// <summary>An object that was added to a script.</summary>
/// <param name="Placement">Null when the script does not show the new command as an object.</param>
/// <param name="Change">Undoes it. Null when all objects had to be loaded again.</param>
public sealed record AddedPlacement(PlacedModelReference? Placement, ScriptChange? Change);

/// <param name="Added">The objects that are new in the script.</param>
public sealed record ScriptChange(ScriptState Before, ScriptState After, IReadOnlySet<PlacedModelReference> Added);

/// <summary>Changes the commands that place objects.</summary>
public sealed partial class GcxEditorViewModel
{
    private const string ChangedScript =
        "The script was changed in the meantime. Remove or add the object in Scripting instead.";

    public string? UpdatePlacementPosition(PlacedModelReference placement, Vector3 position) =>
        EditPlacement(placement, binding =>
        {
            var stored = new Vector3(MathF.Round(position.X), MathF.Round(position.Y), MathF.Round(position.Z));
            StoreScript(binding.Source, GcxPlacementWriter.WritePosition(binding.Script.Bytes, binding.Site, stored).Bytes);
            placement.Position = stored;
        });

    /// <param name="rotation">In radians. Null removes the direction from the script.</param>
    public string? UpdatePlacementRotation(PlacedModelReference placement, Vector3? rotation) =>
        EditPlacement(placement, binding =>
        {
            StoreScript(binding.Source, GcxPlacementWriter.WriteDirection(binding.Script.Bytes, binding.Site, rotation).Bytes);
            placement.Rotation = rotation is { } exact ? GcxPlacementWriter.RoundRotation(exact) : null;
        });

    /// <summary>Gives objects another model, and those that take it from the same place in the script.</summary>
    /// <returns>Why some of them keep their model.</returns>
    public IReadOnlyList<string> UpdatePlacementModelHashes(IReadOnlyList<PlacedModelReference> placements, uint modelHash)
    {
        ArgumentNullException.ThrowIfNull(placements);
        var affected = new HashSet<PlacedModelReference>();
        var problems = new List<string>();
        foreach (var placement in placements.Where(placement => placement.ModelHash != modelHash))
        {
            // One before it can have changed this one, too.
            if (affected.Contains(placement))
            {
                continue;
            }
            var problem = EditPlacement(placement, binding =>
            {
                var sharing = FindSharing(placement, binding, candidate => candidate.ModelSite);
                StoreScript(binding.Source, GcxPlacementWriter.WriteModelHash(binding.Script.Bytes, binding.ModelSite, modelHash).Bytes);
                foreach (var changed in sharing)
                {
                    changed.ModelHash = modelHash;
                }
                affected.UnionWith(sharing);
            });
            if (problem != null)
            {
                problems.Add(problem);
            }
        }
        if (affected.Count > 0)
        {
            _ = RefreshPlacementModelsSafelyAsync(affected);
        }
        return problems;
    }

    public string? UpdatePlacementCollisionReference(PlacedModelReference placement, uint? collisionReferenceHash) =>
        EditPlacement(placement, binding =>
        {
            var hash = collisionReferenceHash is > 0 ? collisionReferenceHash : null;
            var affected = FindSharing(placement, binding, candidate => candidate.CollisionReferenceSite);
            var bytes = binding.Script.Bytes;
            // In a loop, the reference can be a value of its data.
            var isData = binding.CollisionReferenceSite is { } site &&
                site.ValueOffset != binding.Site.CollisionReference?.ValueOffset;
            StoreScript(binding.Source, isData
                ? GcxPlacementWriter.WriteCollisionReference(bytes, binding.CollisionReferenceSite!, hash ?? 0).Bytes
                : GcxPlacementWriter.WriteCollisionReference(bytes, binding.Site, hash).Bytes);
            foreach (var changed in affected)
            {
                changed.CollisionReferenceHash = hash;
            }
        });

    /// <summary>Deletes the command or the row of data that places an object.</summary>
    /// <returns>The object, and others that the same line of the script placed.</returns>
    /// <exception cref="InvalidOperationException">The script does not allow it.</exception>
    /// <exception cref="InvalidDataException">The script is not what it was when the object was found.</exception>
    public IReadOnlySet<PlacedModelReference> RemovePlacement(PlacedModelReference placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var source = placement.Binding ?? throw new InvalidOperationException(
            "The command that places this object was not found. Delete it in Scripting.");
        var removed = Placements
            .Where(candidate => candidate.Binding is { } binding && IsRemovedWith(binding, source))
            .Append(placement)
            .ToHashSet();
        StoreScript(
            source.Source,
            GcxPlacementWriter.DeletePlacement(source.Script.Bytes, source.Site, source.ForeachRowIndex).Bytes,
            source);
        ForgetPlacements(removed);
        NotifyScriptChanged();
        return removed;
    }

    /// <summary>Adds a command to the end of a script. Returns null when there is no such script.</summary>
    public async Task<AddedPlacement?> AddObjectAsync(
        byte[] command,
        string scriptName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var added = await InsertAsync(
            () => ScriptItems.FirstOrDefault(node => node.Name.Equals(scriptName, StringComparison.OrdinalIgnoreCase)),
            node =>
            {
                _scriptEditor.Select(node);
                return _scriptEditor.InsertCommandBytes(command);
            },
            cancellationToken);
        return added == null ? null : new AddedPlacement(
            // Without a change nothing tells the new object from the others, but its command is the last one.
            (added.Value.Change?.Added ?? Placements.AsEnumerable())
                .Where(placement => ReferenceEquals(placement.Binding?.Script, added.Value.Script))
                .MaxBy(placement => placement.Binding!.Site.CommandOffset),
            added.Value.Change);
    }

    /// <summary>Adds a copy of an object directly behind it.</summary>
    /// <param name="replacementTransformHash">The marker of the copy.</param>
    public async Task<AddedPlacement?> DuplicatePlacementAsync(
        PlacedModelReference placement,
        uint? replacementTransformHash = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(placement);
        if (placement.Binding == null)
        {
            throw new InvalidOperationException("This placement has no writable GCX source site.");
        }
        GcxPlacementBinding source = placement.Binding;
        var headerLength = GcxScriptEditor.GetHeaderLength(source.Script.Bytes);
        var added = await InsertAsync(
            () => ScriptItems.FirstOrDefault(node => ReferenceEquals(node.Script, source.Script)),
            node =>
            {
                var copy = GcxPlacementWriter.DuplicatePlacement(
                    source.Script.Bytes,
                    source.Site,
                    source.ForeachRowIndex,
                    source.TransformSourceSite,
                    replacementTransformHash);
                _scriptEditor.Select(node);
                _scriptEditor.ReplaceScriptBytes(source.Script, copy.Bytes);
                _documentSession.MarkDirty();
                return true;
            },
            cancellationToken);
        // The size at the start of the script can need another byte now.
        var shift = GcxScriptEditor.GetHeaderLength(source.Script.Bytes) - headerLength;
        return added == null ? null : new AddedPlacement(
            Placements.FirstOrDefault(candidate =>
                candidate.Binding is { } binding &&
                ReferenceEquals(binding.Script, source.Script) &&
                binding.Site.CommandHash == source.Site.CommandHash &&
                candidate.ModelHash == placement.ModelHash &&
                (source is { ForeachRowIndex: { } row, Site.Foreach: { } loop }
                    ? binding.ForeachRowIndex == row + 1 && binding.Site.Foreach?.CommandOffset == loop.CommandOffset + shift
                    : binding.Site.CommandOffset == source.Site.CommandOffset + source.Site.CommandLength + shift)),
            added.Value.Change);
    }

    /// <summary>
    /// Runs an edit that adds to a script and shows the new objects. The others stay as they are, because loading all
    /// models of a stage takes a while.
    /// </summary>
    private async Task<(GcxScript Script, ScriptChange? Change)?> InsertAsync(
        Func<GcxScriptNode?> findScript,
        Func<GcxScriptNode, bool> insert,
        CancellationToken cancellationToken)
    {
        if (!_isSceneCurrent)
        {
            await RefreshProjectModelsSafelyAsync();
        }
        if (_documentSession.Document is not { } document || findScript() is not { } node)
        {
            return null;
        }

        BeginProgress("Adding map object...", indeterminate: true);
        try
        {
            var source = new ScriptSource(node.Script, node.Name);
            var before = CaptureScript(source);
            if (!insert(node))
            {
                return null;
            }
            NotifyScriptChanged();
            if (await FindNewPlacementsAsync(document, cancellationToken) is not { } added)
            {
                return (node.Script, null);
            }
            var after = CaptureScript(source);
            await LoadNewPlacementsAsync(added);
            return (node.Script, new ScriptChange(before, after, added));
        }
        finally
        {
            EndProgress();
        }
    }

    /// <summary>Shows the objects that the scripts place at new markers.</summary>
    /// <returns>The new objects, or null when all objects had to be loaded again.</returns>
    public async Task<IReadOnlySet<PlacedModelReference>?> ShowNewPlacementsAsync(
        CancellationToken cancellationToken = default)
    {
        if (_documentSession.Document is not { } document)
        {
            return null;
        }
        BeginProgress("Adding map object...", indeterminate: true);
        try
        {
            var added = await FindNewPlacementsAsync(document, cancellationToken);
            if (added != null)
            {
                await LoadNewPlacementsAsync(added);
            }
            return added;
        }
        finally
        {
            EndProgress();
        }
    }

    /// <summary>Scans the scripts again.</summary>
    /// <returns>The new objects, or null when all objects had to be loaded again.</returns>
    private async Task<IReadOnlySet<PlacedModelReference>?> FindNewPlacementsAsync(
        Gcx document,
        CancellationToken cancellationToken)
    {
        // Until the new objects are known, everything has to be loaded again.
        var wasCurrent = _isSceneCurrent;
        _isSceneCurrent = false;
        var isMgs3 = SettingsStore.Current.IsMgs3;
        var found = await Task.Run(
            () => _modelReferenceScanner.Scan(document, _geometry, isMgs3, cancellationToken, Names), cancellationToken);
        if (!wasCurrent || KeepKnownPlacements(found) is not { } added)
        {
            await LoadProjectModelsAsync(found, cancellationToken);
            return null;
        }
        _isSceneCurrent = true;
        return added;
    }

    private async Task LoadNewPlacementsAsync(IReadOnlySet<PlacedModelReference> added)
    {
        // A model that was just copied to the stage can be the one that other objects were waiting for.
        var incomplete = Placements
            .Where(placement => added.Contains(placement) || MissingModels.Contains(placement.ModelHash))
            .ToArray();
        if (incomplete.Length > 0)
        {
            await RefreshPlacementModelsSafelyAsync(incomplete);
        }
    }

    /// <summary>
    /// Takes over a new scan, but keeps the objects that are known already, because the map and the undo history use
    /// them.
    /// </summary>
    /// <returns>The new objects, or null when known ones are not where they were.</returns>
    private IReadOnlySet<PlacedModelReference>? KeepKnownPlacements(GcxModelReferences found)
    {
        var known = Placements;
        var added = new HashSet<PlacedModelReference>();
        var kept = new List<(PlacedModelReference Placement, GcxPlacementBinding? Binding)>();
        var placements = new List<PlacedModelReference>(found.PlacedModels.Count);
        foreach (var placement in found.PlacedModels)
        {
            if (kept.Count < known.Count && IsSamePlacement(known[kept.Count], placement))
            {
                placements.Add(known[kept.Count]);
                kept.Add((known[kept.Count], placement.Binding));
            }
            else
            {
                placements.Add(placement);
                added.Add(placement);
            }
        }
        if (kept.Count < known.Count || !_projectReferences.StageModelHashes.SetEquals(found.StageModelHashes))
        {
            return null;
        }

        foreach (var (placement, binding) in kept)
        {
            placement.Binding = binding;
        }
        _projectReferences = found.With(placements);
        OnPropertyChanged(nameof(StageScript));
        return added;
    }

    private static bool IsSamePlacement(PlacedModelReference left, PlacedModelReference right) =>
        ReferenceEquals(left.Binding?.Script, right.Binding?.Script) &&
        left.Binding?.Site.CommandHash == right.Binding?.Site.CommandHash &&
        ReferenceEquals(left.SourceEffect, right.SourceEffect) &&
        left.ModelHash == right.ModelHash &&
        left.EffectHash == right.EffectHash &&
        left.PropertyPositionHash == right.PropertyPositionHash &&
        left.CollisionReferenceHash.GetValueOrDefault() == right.CollisionReferenceHash.GetValueOrDefault() &&
        left.Position == right.Position &&
        IsSameRotation(left.Rotation, right.Rotation) &&
        left.AdditionalModelHashes.SequenceEqual(right.AdditionalModelHashes);

    private static bool IsSameRotation(Vector3? left, Vector3? right) =>
        // Half of the smallest angle that a script can store.
        left is { } from && right is { } to ? (from - to).Length < MathF.PI / 65536 : left == right;

    /// <summary>The objects that the script places, whether or not their models could be loaded.</summary>
    public IReadOnlyList<PlacedModelReference> Placements => _projectReferences.PlacedModels;

    /// <summary>Drops objects that are not placed any more, for example because their marker in the GEOM is gone.</summary>
    /// <returns>The list from before, for <see cref="RestorePlacements"/>.</returns>
    public GcxModelReferences ForgetPlacements(IReadOnlySet<PlacedModelReference> placements)
    {
        var before = _projectReferences;
        _projectReferences = before.With(
            before.PlacedModels.Where(candidate => !placements.Contains(candidate)).ToArray());
        return before;
    }

    public void RestorePlacements(GcxModelReferences references) => _projectReferences = references;

    /// <summary>Remembers a script, so that an edit can be undone to the same bytes.</summary>
    public ScriptState CaptureScript(ScriptSource source)
    {
        return new ScriptState(source, source.Script.Bytes, _projectReferences, Placements
            .Where(placement => ReferenceEquals(placement.Binding?.Script, source.Script))
            .Select(placement => new PlacementState(
                placement,
                placement.Binding!,
                placement.Position,
                placement.Rotation,
                placement.ModelHash,
                placement.CollisionReferenceHash))
            .ToArray());
    }

    /// <summary>Returns a script to an earlier or later state.</summary>
    /// <param name="expected">The state that it should have now.</param>
    /// <exception cref="InvalidOperationException">The script was changed since then.</exception>
    public void RestoreScript(ScriptState expected, ScriptState state)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(state);
        if (Text.HasPendingEdits || !state.Source.Script.Bytes.AsSpan().SequenceEqual(expected.Bytes))
        {
            throw new InvalidOperationException(ChangedScript);
        }
        ReplaceScript(state.Source, state.Bytes);
        var otherModels = new List<PlacedModelReference>();
        foreach (var item in state.Placements)
        {
            var placement = item.Placement;
            if (placement.ModelHash != item.ModelHash)
            {
                otherModels.Add(placement);
            }
            placement.Binding = item.Binding;
            placement.Position = item.Position;
            placement.Rotation = item.Rotation;
            placement.ModelHash = item.ModelHash;
            placement.CollisionReferenceHash = item.CollisionReferenceHash;
        }
        var script = StageScript;
        _projectReferences = state.References;
        NotifyScriptChanged();
        if (!ReferenceEquals(StageScript, script))
        {
            OnPropertyChanged(nameof(StageScript));
        }
        if (otherModels.Count > 0)
        {
            _ = RefreshPlacementModelsSafelyAsync(otherModels);
        }
    }

    /// <summary>Runs an edit and returns why it was not possible.</summary>
    private string? EditPlacement(PlacedModelReference placement, Action<GcxPlacementBinding> edit)
    {
        ArgumentNullException.ThrowIfNull(placement);
        if (placement.Binding is not { } binding)
        {
            return "This placement has no writable GCX source site.";
        }
        try
        {
            edit(binding);
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or OverflowException)
        {
            return exception.Message;
        }
        NotifyScriptChanged();
        return null;
    }

    /// <summary>
    /// Stores the new bytes of a script. All commands after the change have moved, so the objects of the script are
    /// connected with their commands again.
    /// </summary>
    /// <param name="removed">The object whose command or row of data is not in the new bytes.</param>
    private void StoreScript(ScriptSource edited, byte[] bytes, GcxPlacementBinding? removed = null)
    {
        var before = new List<GcxPlacementSite>();
        Decompile(edited, edited.Script.Bytes, before);
        var after = new List<GcxPlacementSite>();
        Decompile(edited, bytes, after);
        // Other commands, such as the sun, are listed too once they get a direction. No object belongs to them.
        before.RemoveAll(site => !site.IsModelPlacement);
        after.RemoveAll(site => !site.IsModelPlacement);
        var kept = removed == null ? before : before.Where(site => !IsDeleted(site, removed)).ToList();
        if (!kept.Select(site => site.CommandHash).SequenceEqual(after.Select(site => site.CommandHash)))
        {
            throw new InvalidDataException("The rewritten placement could not be found in the GCX script.");
        }

        var sites = kept.Zip(after).ToDictionary(pair => pair.First.CommandOffset, pair => pair.Second);
        ReplaceScript(edited, bytes);
        foreach (var placement in Placements)
        {
            if (placement.Binding is { } binding &&
                ReferenceEquals(binding.Script, edited.Script) &&
                sites.TryGetValue(binding.Site.CommandOffset, out var site))
            {
                placement.Binding = Move(binding, site);
            }
        }

        GcxPlacementBinding Move(GcxPlacementBinding binding, GcxPlacementSite site)
        {
            if (binding.ForeachRowIndex is not { } row)
            {
                return new GcxPlacementBinding(binding.Script, binding.ScriptName, site);
            }
            var isAfterRemoved = removed?.ForeachRowIndex < row &&
                removed.Site.Foreach?.CommandOffset == binding.Site.Foreach?.CommandOffset;
            return GcxPlacementBinding.ForRow(binding.Script, binding.ScriptName, site, isAfterRemoved ? row - 1 : row);
        }
    }

    private void ReplaceScript(ScriptSource source, byte[] bytes)
    {
        if (!ScriptItems.Any(node => ReferenceEquals(node.Script, source.Script)))
        {
            throw new InvalidOperationException("The script was opened again. Select the object once more.");
        }
        _scriptEditor.ReplaceScriptBytes(source.Script, bytes);
        _documentSession.MarkDirty();
    }

    private void NotifyScriptChanged()
    {
        UpdateMetadata();
        PublishSelection();
        OnPropertyChanged(nameof(IsDirty));
    }

    private static string Decompile(ScriptSource source, byte[] bytes, List<GcxPlacementSite> sites) =>
        GcxDecompiler.Decompile(bytes, source.Name, SettingsStore.Current.IsMgs3, sites);

    /// <summary>Whether deleting an object deletes this one, too.</summary>
    private static bool IsRemovedWith(GcxPlacementBinding binding, GcxPlacementBinding removed) =>
        binding.SharesSource(removed) ||
        ReferenceEquals(binding.Script, removed.Script) && IsDeleted(binding.Site, removed);

    /// <summary>Whether a whole command goes, because it or a command around it is deleted.</summary>
    private static bool IsDeleted(GcxPlacementSite site, GcxPlacementBinding removed)
    {
        var (offset, length) = (removed.Site.CommandOffset, removed.Site.CommandLength);
        if (removed.ForeachRowIndex != null && removed.Site.Foreach is { } loop)
        {
            if (loop.Rows.Count > 1)
            {
                return false;
            }
            (offset, length) = (loop.CommandOffset, loop.CommandLength);
        }
        return site.CommandOffset >= offset && site.CommandOffset < offset + length;
    }

    /// <summary>Lists the objects that use the same value in the script.</summary>
    private IReadOnlyList<PlacedModelReference> FindSharing(
        PlacedModelReference placement,
        GcxPlacementBinding binding,
        Func<GcxPlacementBinding, GcxStringCodeSite?> getSite) =>
        Placements
            .Where(candidate => candidate.Binding is { } other &&
                (other.SharesSource(binding) ||
                 ReferenceEquals(other.Script, binding.Script) &&
                 getSite(binding) is { } site &&
                 getSite(other)?.ValueOffset == site.ValueOffset))
            .Append(placement)
            .Distinct()
            .ToArray();
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcx;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>A script at one point in time, with the objects that it places.</summary>
public sealed record ScriptState(
    GcxPlacementBinding Source,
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

/// <summary>Changes the commands that place objects.</summary>
public sealed partial class GcxEditorViewModel
{
    private const string ChangedScript =
        "The script was changed in the meantime. Remove or add the object in Scripting instead.";

    public string? UpdatePlacementPosition(PlacedModelReference placement, Vector3 position) =>
        EditPlacement(placement, binding =>
        {
            var stored = new Vector3(MathF.Round(position.X), MathF.Round(position.Y), MathF.Round(position.Z));
            StoreScript(binding, GcxPlacementWriter.WritePosition(binding.Script.Bytes, binding.Site, stored).Bytes);
            placement.Position = stored;
        });

    /// <param name="rotation">In radians. Null removes the direction from the script.</param>
    public string? UpdatePlacementRotation(PlacedModelReference placement, Vector3? rotation) =>
        EditPlacement(placement, binding =>
        {
            StoreScript(binding, GcxPlacementWriter.WriteDirection(binding.Script.Bytes, binding.Site, rotation).Bytes);
            placement.Rotation = rotation is { } exact ? GcxPlacementWriter.RoundRotation(exact) : null;
        });

    public string? UpdatePlacementModelHash(PlacedModelReference placement, uint modelHash) =>
        EditPlacement(placement, binding =>
        {
            var affected = FindSharing(placement, binding, candidate => candidate.ModelSite);
            StoreScript(binding, GcxPlacementWriter.WriteModelHash(binding.Script.Bytes, binding.ModelSite, modelHash).Bytes);
            foreach (var changed in affected)
            {
                changed.ModelHash = modelHash;
            }
            _ = RefreshPlacementModelsSafelyAsync(affected);
        });

    public string? UpdatePlacementCollisionReference(PlacedModelReference placement, uint? collisionReferenceHash) =>
        EditPlacement(placement, binding =>
        {
            var hash = collisionReferenceHash is > 0 ? collisionReferenceHash : null;
            var affected = FindSharing(placement, binding, candidate => candidate.CollisionReferenceSite);
            var bytes = binding.Script.Bytes;
            // In a loop, the reference can be a value of its data.
            var isData = binding.CollisionReferenceSite is { } site &&
                site.ValueOffset != binding.Site.CollisionReference?.ValueOffset;
            StoreScript(binding, isData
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
            source,
            GcxPlacementWriter.DeletePlacement(source.Script.Bytes, source.Site, source.ForeachRowIndex).Bytes,
            source);
        ForgetPlacements(removed);
        NotifyScriptChanged();
        return removed;
    }

    /// <summary>The objects that the script places, whether or not their models could be loaded.</summary>
    public IReadOnlyList<PlacedModelReference> Placements => _projectReferences.PlacedModels;

    /// <summary>Drops objects that are not placed any more, for example because their marker in the GEOM is gone.</summary>
    /// <returns>The list from before, for <see cref="RestorePlacements"/>.</returns>
    public GcxModelReferences ForgetPlacements(IReadOnlySet<PlacedModelReference> placements)
    {
        var before = _projectReferences;
        _projectReferences = new GcxModelReferences(
            before.StageModelHashes,
            before.PlacedModels.Where(candidate => !placements.Contains(candidate)).ToArray());
        return before;
    }

    public void RestorePlacements(GcxModelReferences references) => _projectReferences = references;

    /// <summary>Remembers a script, so that an edit can be undone to the same bytes.</summary>
    public ScriptState CaptureScript(GcxPlacementBinding source)
    {
        ArgumentNullException.ThrowIfNull(source);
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
        ReplaceScript(state.Source, state.Bytes, Decompile(state.Source, state.Bytes, []));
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
        _projectReferences = state.References;
        NotifyScriptChanged();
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
    private void StoreScript(GcxPlacementBinding edited, byte[] bytes, GcxPlacementBinding? removed = null)
    {
        var before = new List<GcxPlacementSite>();
        Decompile(edited, edited.Script.Bytes, before);
        var after = new List<GcxPlacementSite>();
        var text = Decompile(edited, bytes, after);
        var kept = removed == null ? before : before.Where(site => !IsDeleted(site, removed)).ToList();
        if (!kept.Select(site => site.CommandHash).SequenceEqual(after.Select(site => site.CommandHash)))
        {
            throw new InvalidDataException("The rewritten placement could not be found in the GCX script.");
        }

        var sites = kept.Zip(after).ToDictionary(pair => pair.First.CommandOffset, pair => pair.Second);
        ReplaceScript(edited, bytes, text);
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

    private void ReplaceScript(GcxPlacementBinding binding, byte[] bytes, string text)
    {
        if (!ScriptItems.Any(node => ReferenceEquals(node.Script, binding.Script)))
        {
            throw new InvalidOperationException("The script was opened again. Select the object once more.");
        }
        _scriptEditor.ReplaceScriptBytes(binding.Script, bytes);
        _decompiledScripts[binding.ScriptName] = text;
        _documentSession.MarkDirty();
    }

    private void NotifyScriptChanged()
    {
        UpdateMetadata();
        PublishSelection();
        OnPropertyChanged(nameof(IsDirty));
    }

    private static string Decompile(GcxPlacementBinding binding, byte[] bytes, List<GcxPlacementSite> sites) =>
        GcxDecompiler.Decompile(bytes, binding.ScriptName, SettingsStore.Current.IsMgs3, sites);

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

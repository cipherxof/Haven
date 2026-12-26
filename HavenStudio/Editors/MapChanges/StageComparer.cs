using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using HavenStudio.Editors.MapCheck;
using HavenStudio.Formats.Geo;
using HavenStudio.Services.Workspace;
using OpenTK.Mathematics;
using Serilog;

namespace HavenStudio.Editors.MapChanges;

/// <summary>
/// Finds what is different between the open stage and an earlier or another copy of it. Files that Haven can edit are
/// compared by what is in them, all others as a whole.
/// </summary>
internal sealed partial class StageComparer
{
    private const float Meter = 1000;

    private static readonly ILogger Log = Serilog.Log.ForContext<StageComparer>();

    private readonly EditedStage _now;
    private readonly IWorkspaceCatalog _before;
    private readonly CancellationToken _cancellation;
    private readonly List<MapChange> _changes = [];
    private readonly List<SkippedCheck> _skipped = [];
    /// <summary>The files, of both sides, that need no comparison as a whole.</summary>
    private readonly HashSet<WorkspacePath> _compared = [];
    /// <summary>Null when the GEOM has no changes, or cannot be read.</summary>
    private GeomFile? _geometryBefore;

    private StageComparer(EditedStage now, IWorkspaceCatalog before, CancellationToken cancellation)
    {
        _now = now;
        _before = before;
        _cancellation = cancellation;
    }

    /// <param name="before">Was scanned already.</param>
    public static MapChangesReport Compare(
        EditedStage now, IWorkspaceCatalog before, CancellationToken cancellation = default) =>
        new StageComparer(now, before, cancellation).Run();

    private MapChangesReport Run()
    {
        if (_now.Map.PendingText is { } reason)
        {
            _skipped.Add(new SkippedCheck("Script text", $"The last edits were not applied. {reason}".TrimEnd()));
        }
        CompareContents(_now.Geometry, CompareGeometry);
        CompareContents(_now.Script, CompareScript);
        foreach (var file in _now.Lights)
        {
            CompareContents(file.Path, before => CompareLights(file, before));
        }
        CompareContents(_now.Navigation, CompareNavigation);
        CompareFiles();
        return new MapChangesReport(
            _changes.OrderBy(change => change.Thing).ThenBy(change => change.Kind).ToArray(), _skipped);
    }

    /// <summary>Compares what is in a file. Without a partner, or when that fails, it is only listed as a file.</summary>
    private void CompareContents(WorkspacePath? path, Func<byte[], IEnumerable<MapChange>> compare)
    {
        _cancellation.ThrowIfCancellationRequested();
        if (path == null || !_now.Map.Listing.TryGetFile(path, out var file) || FindBefore(file) is not { } partner)
        {
            return;
        }
        if (!IsSameFile(file, partner))
        {
            var before = _before.ReadAllBytes(partner.Path);
            if (!before.AsSpan().SequenceEqual(_now.Read(path)))
            {
                try
                {
                    var found = compare(before).ToArray();
                    _changes.AddRange(found.Length > 0
                        ? found
                        : [new MapChange(ChangedThing.File, ChangeKind.Changed, path.FileName, "was changed, but in nothing that this list knows")]);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException
                                                      or NotSupportedException or ArgumentException or OverflowException)
                {
                    Log.Error(exception, "Failed to compare {File} with {Before}", path, partner.Path);
                    _skipped.Add(new SkippedCheck(path.FileName, $"It could not be compared: {exception.Message}"));
                    return;
                }
            }
        }
        _compared.Add(path);
        _compared.Add(partner.Path);
    }

    private void CompareFiles()
    {
        var before = _before.Snapshot!.Files.Where(IsListed).GroupBy(GetKey).ToDictionary(group => group.Key, group => group.First());
        foreach (var file in _now.Map.Listing.Files.Where(IsListed))
        {
            _cancellation.ThrowIfCancellationRequested();
            if (!before.Remove(GetKey(file), out var partner))
            {
                Add(file, ChangeKind.Added, "was added", FindModel(file));
            }
            else if (!IsSameFile(file, partner) &&
                     _before.ReadAllBytes(partner.Path) is var old && _now.Read(file.Path) is var now &&
                     !old.AsSpan().SequenceEqual(now))
            {
                Add(
                    file,
                    ChangeKind.Changed,
                    old.Length == now.Length
                        ? "was changed"
                        : string.Create(CultureInfo.InvariantCulture, $"was changed and has {now.Length:N0} bytes instead of {old.Length:N0}"),
                    FindModel(file));
            }
        }
        foreach (var file in before.Values)
        {
            Add(file, ChangeKind.Deleted, "was deleted", target: null);
        }

        // An archive is compared by the files in it.
        bool IsListed(WorkspaceFile file) => !file.IsArchiveContainer && !_compared.Contains(file.Path);

        void Add(WorkspaceFile file, ChangeKind kind, string text, MapTarget? target) => _changes.Add(new MapChange(
            ChangedThing.File,
            kind,
            file.IsArchiveEntry ? $"{file.Name} in {Path.GetFileName(file.Path.PhysicalPath)}" : file.Name,
            text,
            target));
    }

    private MapTarget? FindModel(WorkspaceFile file) => file.Extension == ".mdn"
        ? _now.Map.FindModel(Utils.String.HashString(Path.GetFileNameWithoutExtension(file.Name)))
        : null;

    /// <summary>The same file before. In another copy of the stage, the script can have another name.</summary>
    private WorkspaceFile? FindBefore(WorkspaceFile file)
    {
        var key = GetKey(file);
        var files = _before.Snapshot!.Files;
        return files.FirstOrDefault(other => GetKey(other) == key) ??
               (file.Path == _now.Script || file.Path == _now.Geometry
                   ? files.FirstOrDefault(other => other.Extension == file.Extension)
                   : null);
    }

    /// <summary>Two catalogs of one folder have the same file as long as neither changed it in memory.</summary>
    private bool IsSameFile(WorkspaceFile now, WorkspaceFile before) =>
        now.Path == before.Path && before.Revision == 0 && !_now.HasEdits(now);

    private static (string File, string? Entry) GetKey(WorkspaceFile file) =>
        (file.RelativePath.ToUpperInvariant(), file.Path.ArchiveEntryName);

    private static MapTarget? WhereItWas(Vector3? position) => position is { } place ? new PlaceTarget(place) : null;

    private static string Moved(Vector3 before, Vector3 now)
    {
        var distance = Vector3.Distance(before, now) / Meter;
        return distance < 0.01f
            ? "moved by less than 0.01 m"
            : string.Create(CultureInfo.InvariantCulture, $"moved by {distance:0.##} m");
    }

    /// <summary>What happened to a thing that is still there, as one sentence.</summary>
    /// <param name="others">What else changed, in words that follow "was".</param>
    private static (ChangeKind Kind, string Text) Describe(string? moved, bool isTurned, IEnumerable<string> others)
    {
        var parts = new[] { moved, isTurned ? "turned" : null }.OfType<string>().Concat(others).ToArray();
        var kind = moved != null ? ChangeKind.Moved : isTurned ? ChangeKind.Turned : ChangeKind.Changed;
        return (kind, parts switch
        {
            [] => "was changed",
            [var only] => $"was {only}",
            _ => $"was {string.Join(", ", parts[..^1])} and {parts[^1]}"
        });
    }
}

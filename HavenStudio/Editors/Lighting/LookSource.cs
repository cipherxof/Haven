using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Lit;
using HavenStudio.Rendering;
using HavenStudio.Services.Scripting;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Editors.Lighting;

/// <summary>The looks that a stage can lend to another one.</summary>
/// <param name="Lights">The file with the sun of the stage. Null when the script does not use it.</param>
public sealed record LookSource(IReadOnlyList<StageLookOption> Looks, LitFile? Lights)
{
    private static readonly ILogger Log = Serilog.Log.ForContext<LookSource>();

    /// <param name="stage">A stage whose files are known. It does not have to be the one that is open.</param>
    /// <exception cref="InvalidDataException">The script or the sun of the stage is missing or cannot be read.</exception>
    public static LookSource Read(IWorkspaceCatalog stage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stage);
        var files = stage.Snapshot ?? throw new InvalidOperationException("The files of the stage are not known yet.");
        var script = files.WithExtension(".gcx").FirstOrDefault()?.Path ??
            throw new InvalidDataException("This stage has no script, so it has no light settings.");
        using var stream = new MemoryStream(stage.ReadAllBytes(script), writable: false);
        var looks = StageScript.Read(GcxFile.Read(stream), GclLanguageStore.Current.Names, cancellationToken).Looks;
        if (!looks.Any(look => look.Commands.Any(StageLookParser.TakesSunFromLights)))
        {
            return new LookSource(looks, null);
        }
        // Without the file, the sun would be black.
        return new LookSource(looks, ReadLights(stage, files, script, cancellationToken) ??
            throw new InvalidDataException("The sun of this stage is in its light file, which is missing or cannot be read."));
    }

    private static LitFile? ReadLights(
        IWorkspaceCatalog stage, WorkspaceSnapshot files, WorkspacePath script, CancellationToken cancellationToken)
    {
        var name = files.WithExtension(".geom").FirstOrDefault()?.Name ?? script.FileName;
        LitFile? sky = null;
        foreach (var path in MapEditorViewModel.FindLightFiles(files, Path.GetFileNameWithoutExtension(name)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var session = LitDocumentSession.Load(stage, path);
                if (!session.IsSkyPass)
                {
                    return session.Document;
                }
                sky ??= session.Document;
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException)
            {
                // The map editor skips it too and takes the next one.
                Log.Warning(exception, "Skipped the damaged light file {Path}", path);
            }
        }
        return sky;
    }
}

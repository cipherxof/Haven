using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcl;

namespace HavenStudio.Editors;

/// <summary>Changes the list of cameras that spectators can switch to.</summary>
public sealed partial class GcxEditorViewModel
{
    /// <returns>The changed script, before and after.</returns>
    /// <exception cref="InvalidOperationException">The script has no list of cameras.</exception>
    /// <exception cref="InvalidDataException">The script cannot hold the new list.</exception>
    public (ScriptState Before, ScriptState After) UpdateCameras(IReadOnlyList<StageCamera> cameras)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        if (_documentSession.Document is not { } document || FindCameraList() is not { } list)
        {
            throw new InvalidOperationException("The script of this stage has no list of cameras that can be changed here.");
        }

        var node = ScriptItems.First(item => item.Name == list.Command.Script);
        var source = new ScriptSource(node.Script, node.Name);
        var bytes = GcxScriptSplicer.ReplaceCommands(
            node.Script.Bytes, new Dictionary<int, GclNode> { [list.Command.Node.Offset] = list.Write(cameras) });
        var before = CaptureScript(source);
        StoreScript(source, bytes);
        _projectReferences = _projectReferences.With(StageScript.Read(document, Names));
        var after = CaptureScript(source);
        NotifyScriptChanged();
        OnPropertyChanged(nameof(StageScript));
        return (before, after);
    }

    /// <summary>The list as it is now, because edits of objects move the commands behind them.</summary>
    public StageCameraList? FindCameraList() => _documentSession.Document is { } document
        ? StageCameraList.Find(StageScript.Read(document, Names))
        : null;
}

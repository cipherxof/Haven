using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using HavenStudio.Extensions;
using HavenStudio.Services.Game;
using HavenStudio.Utils;

namespace HavenStudio.Windows;

/// <summary>Models that the user made.</summary>
public partial class MainWindow
{
    private const string ModelExtension = ".mdn";

    /// <summary>Adds an .mdn file with its .dds files to the open stage, so that it can be placed.</summary>
    internal async Task ImportModelFileAsync()
    {
        if (_viewModel.Workspace is not { Snapshot: not null } stage)
        {
            MessageDialog.Info("No stage open", "Open the stage that should get the model first.");
            return;
        }
        var chosen = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a model (.mdn) together with its textures (.dds)",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Model and textures") { Patterns = ["*.mdn", "*.dds"] }
            ]
        });
        if (chosen.Count == 0)
        {
            return;
        }
        var files = chosen.Select(file => file.Path.LocalPath)
            .ToLookup(file => Path.GetExtension(file).Equals(ModelExtension, StringComparison.OrdinalIgnoreCase));
        if (files[true].Count() != 1)
        {
            MessageDialog.Info(
                "Choose one model",
                "Choose one .mdn file. Its textures are .dds files that you choose together with it, with Ctrl+click.");
            return;
        }

        await RunWithGameAsync(async token =>
        {
            var shared = await _viewModel.Library.OpenSharedAsync(EndianBinaryReader.DefaultEndianness, token);
            var import = await Task.Run(
                () => ModelFileImport.Prepare(stage, files[true].Single(), files[false].ToArray(), shared, token), token);
            if (!await MessageDialog.ConfirmAsync(
                    this,
                    import.IsReplacement
                        ? $"Replace {import.Name} in {_viewModel.StageName}?"
                        : $"Add {import.Name} to {_viewModel.StageName}?",
                    DescribeImport(import),
                    import.IsReplacement ? "Replace" : "Add",
                    import.Warnings.Count > 0 ? MessageType.Warning : MessageType.Info))
            {
                return;
            }
            var changes = await Task.Run(import.BuildChanges, token);
            if (!ReferenceEquals(stage, _viewModel.Workspace))
            {
                throw new InvalidOperationException("Another stage was opened in the meantime.");
            }
            if (changes.Count > 0)
            {
                await _viewModel.MapEditor.EditFilesAsync($"import {import.Name}", changes, token);
            }
            _viewModel.IsPrefabTrayShown = true;
            _viewModel.Prefabs.Show(import.Hash);
            _viewModel.MapEditor.ReportAddObjectStatus(changes.Count > 0
                ? $"{import.Name} is now part of this stage. Drag it from the list into the view to place it. Save the map to keep it."
                : $"This stage has exactly this {import.Name} already.");
        });
    }

    private static string DescribeImport(ModelFileImport import)
    {
        var text = $"The model goes into {import.FileName} ({FileSize.Format(import.AddedBytes)} with its textures).";
        if (import.IsConverted)
        {
            text += " It was made for the other version of the game, so it gets the byte order of this one.";
        }
        text += (import.NewTextures, import.ReplacedTextures) switch
        {
            (0, 0) => " No textures are added.",
            (var added, 0) => $" {CountTextures(added)} {(added == 1 ? "is" : "are")} added.",
            (var added, var replaced) =>
                $" {(added > 0 ? $"{CountTextures(added)} {(added == 1 ? "is" : "are")} added. " : string.Empty)}" +
                $"{CountTextures(replaced)} that the stage has already {(replaced == 1 ? "is" : "are")} replaced, also for other models that use {(replaced == 1 ? "it" : "them")}."
        };
        IEnumerable<string> parts =
        [
            text, .. import.Warnings.Count > 0 ? [string.Join("\n", import.Warnings)] : Array.Empty<string>(),
            "It is written when you save the map."
        ];
        return string.Join("\n\n", parts);
    }

    private static string CountTextures(int count) => count == 1 ? "1 texture" : $"{count} textures";
}

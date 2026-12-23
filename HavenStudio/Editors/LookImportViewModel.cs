using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Editors.Lighting;
using HavenStudio.Rendering;
using Serilog;

namespace HavenStudio.Editors;

/// <summary>A part of a look that can be loaded without the others.</summary>
public sealed class LookPart(string title) : INotifyPropertyChanged
{
    private bool _isChosen = true;
    private bool _isAvailable;

    public string Title { get; } = title;

    public bool IsChosen
    {
        get => _isChosen;
        set
        {
            _isChosen = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChosen)));
        }
    }

    /// <summary>Whether both looks have it.</summary>
    public bool IsAvailable
    {
        get => _isAvailable;
        internal set
        {
            _isAvailable = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAvailable)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Loads the light settings of another stage: first choose the stage, then what to take from it.</summary>
public sealed class LookImportViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<LookImportViewModel>();

    private readonly MapEditorViewModel _map;
    private readonly Func<string, CancellationToken, Task<LookSource>> _read;
    private CancellationTokenSource? _reading;
    private LookSource? _source;
    private StageLookEntity? _look;
    private StageLookOption? _selectedLook;

    /// <param name="stages">A list of its own, because its search and selection belong to this choice.</param>
    /// <param name="read">Reads the looks of the stage in a folder.</param>
    public LookImportViewModel(
        MapEditorViewModel map, StageSelectorViewModel stages, Func<string, CancellationToken, Task<LookSource>> read)
    {
        _map = map;
        _read = read;
        Stages = stages;
        Parts = map.LookSettings.Sections.Select(section => new LookPart(section.Title)).ToArray();
        foreach (var part in Parts)
        {
            part.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CanLoad));
        }
    }

    public StageSelectorViewModel Stages { get; }

    /// <summary>The name of the chosen stage. Empty while there is none.</summary>
    public string StageTitle { get; private set; } = string.Empty;
    public bool HasStage => StageTitle.Length > 0;

    public IReadOnlyList<StageLookOption> Looks => _source?.Looks ?? [];
    public bool HasLooks => Looks.Count > 1;
    public IReadOnlyList<LookPart> Parts { get; }
    public string Message { get; private set; } = string.Empty;
    public bool HasMessage => Message.Length > 0;
    public bool CanLoad => _look != null && Parts.Any(part => part is { IsAvailable: true, IsChosen: true });

    public StageLookOption? SelectedLook
    {
        get => _selectedLook;
        set
        {
            // The list of looks clears its selection while its entries are replaced.
            if (value != null && _source is { } source && !ReferenceEquals(value, _selectedLook))
            {
                _selectedLook = value;
                ShowLook(source, value);
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Starts with the list of stages.</summary>
    public void Open()
    {
        Clear();
        Stages.Open();
    }

    /// <summary>Forgets the chosen stage. One that is still being read is not shown any more.</summary>
    public void Clear()
    {
        _reading?.Cancel();
        _reading = null;
        Show(string.Empty, null, string.Empty);
    }

    public async Task ChooseAsync(StageRow stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        if (stage.Folder is not { } folder)
        {
            return;
        }
        Clear();
        if (stage.IsOpen)
        {
            // Its other looks can be of use too, with the edits that are not saved yet.
            Show(stage.Title, new LookSource(_map.Looks, _map.PrimaryLightDocument?.Document), string.Empty);
            return;
        }

        using var reading = new CancellationTokenSource();
        _reading = reading;
        Show(stage.Title, null, "Reading the stage…");
        try
        {
            var source = await _read(folder, reading.Token);
            if (_reading == reading)
            {
                Show(stage.Title, source, string.Empty);
            }
        }
        catch (OperationCanceledException) when (reading.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException
                                              or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Error(exception, "Failed to read the light settings of {Stage}", folder);
            if (_reading == reading)
            {
                Show(stage.Title, null, exception.Message);
            }
        }
        finally
        {
            if (_reading == reading)
            {
                _reading = null;
            }
        }
    }

    public void Load()
    {
        if (CanLoad)
        {
            _map.LoadLook(
                StageTitle, _look!, Parts.Where(part => part is { IsAvailable: true, IsChosen: true }).Select(part => part.Title).ToArray());
        }
    }

    private void Show(string title, LookSource? source, string message)
    {
        StageTitle = title;
        _source = source;
        _look = null;
        _selectedLook = source?.Looks[0];
        Message = message;
        foreach (var part in Parts)
        {
            part.IsAvailable = false;
        }
        if (source != null)
        {
            ShowLook(source, source.Looks[0]);
        }
        else
        {
            OnPropertyChanged(string.Empty);
        }
    }

    private void ShowLook(LookSource source, StageLookOption look)
    {
        _look = new StageLookEntity(_map);
        _look.Read(look.Commands, StageLookParser.Parse(look.Commands, source.Lights), look.Name);

        var mine = _map.LookSettings;
        var shared = mine.FindShared(_look);
        foreach (var part in Parts)
        {
            part.IsAvailable = shared.Contains(part.Title);
        }
        Message = string.Join("\n", new[]
        {
            Describe($"{StageTitle} does not set these, so this map keeps its own", mine.FindMissingIn(_look)),
            Describe("The script of this map does not set these, so they cannot be loaded", _look.FindMissingIn(mine))
        }.OfType<string>());
        OnPropertyChanged(string.Empty);

        static string? Describe(string reason, IReadOnlyList<string> names) =>
            names.Count > 0 ? $"{reason}: {string.Join(", ", names)}." : null;
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        _reading?.Cancel();
        Stages.Dispose();
    }
}

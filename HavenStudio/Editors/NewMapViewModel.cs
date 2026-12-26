using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Extensions;
using HavenStudio.Services.Game;
using Serilog;

namespace HavenStudio.Editors;

/// <summary>What the user chooses for a new map.</summary>
public sealed class NewMapViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<NewMapViewModel>();

    private readonly Endianness _byteOrder;
    private readonly CancellationTokenSource _work = new();
    private StageRow? _source;
    private string _name = string.Empty;
    private string _folder = string.Empty;
    private bool _removesObjects = true;
    private bool _removesEffects = true;
    private bool _removesLights;
    private bool _removesNavigation = true;
    private bool _isBusy;
    private string _status = string.Empty;
    private string? _failure;

    /// <param name="openStage">The folder of the open stage, which is offered first when it is one of the game.</param>
    public NewMapViewModel(GameLibrary library, GameType game, string? openStage, Endianness byteOrder)
    {
        ArgumentNullException.ThrowIfNull(library);
        _byteOrder = byteOrder;
        Sources = library.Stages
            .Where(stage => !stage.IsShared && library.Index!.HasMap(stage))
            .Select(stage => StageTitles.Find(game, stage.Name) is { } title
                ? new StageRow(title, stage.Name, stage.Folder)
                : new StageRow(stage.Name, stage.Location, stage.Folder))
            .ToArray();
        _source = Sources.FirstOrDefault(row => row.Folder == openStage) ?? Sources.FirstOrDefault();
    }

    public IReadOnlyList<StageRow> Sources { get; }
    public StageRow? Source { get => _source; set => Set(ref _source, value); }
    public string Name { get => _name; set => Set(ref _name, value?.Trim() ?? string.Empty); }
    public string Folder { get => _folder; set => Set(ref _folder, value?.Trim() ?? string.Empty); }
    public bool RemovesObjects { get => _removesObjects; set => Set(ref _removesObjects, value); }
    public bool RemovesEffects { get => _removesEffects; set => Set(ref _removesEffects, value); }
    public bool RemovesLights { get => _removesLights; set => Set(ref _removesLights, value); }
    public bool RemovesNavigation { get => _removesNavigation; set => Set(ref _removesNavigation, value); }

    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }

    /// <summary>Why the map cannot be made yet. Null when it can.</summary>
    public string? Problem => Source?.Folder is not { } source
        ? "No stage with a map was found in the game folder."
        : StageCopier.FindError(source, Folder, Name);

    /// <summary>What is missing, what is being done, or what went wrong.</summary>
    public string Message => IsBusy ? _status : Problem ?? _failure ?? string.Empty;

    public bool CanCreate => !IsBusy && Problem == null;

    /// <returns>Null when it failed. <see cref="Message"/> says why then.</returns>
    /// <exception cref="OperationCanceledException"><see cref="Cancel"/> was called.</exception>
    public async Task<NewMapResult?> CreateAsync()
    {
        var source = Source!.Folder!;
        var progress = new Progress<string>(text =>
        {
            _status = text;
            OnPropertyChanged(nameof(Message));
        });
        IsBusy = true;
        try
        {
            return await NewMap.CreateAsync(
                new NewMapOptions(
                    source,
                    Folder,
                    Name,
                    RemovesObjects,
                    RemovesObjects && RemovesEffects,
                    RemovesLights,
                    RemovesNavigation),
                _byteOrder,
                progress,
                _work.Token);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException
                                              or UnauthorizedAccessException)
        {
            Log.Error(exception, "Failed to make a new map from {Stage}", source);
            _failure = $"The map could not be made, and nothing was left behind. {exception.Message}";
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Cancel() => _work.Cancel();

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }
        field = value;
        if (propertyName != nameof(IsBusy))
        {
            _failure = null;
        }
        OnPropertyChanged(propertyName);
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(CanCreate));
    }

    private void OnPropertyChanged(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose() => _work.Dispose();
}

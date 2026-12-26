using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gear;
using HavenStudio.Services;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Editors.Gear;

/// <summary>
/// Edits gear.toml of mgo-plugin: the pieces, colors, camos and weapon skins that SaveMGO adds to MGO2. Shows them with
/// those of the game, and builds gear.bin.
/// </summary>
public sealed partial class GearEditorViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<GearEditorViewModel>();

    private readonly StockGear _stock;
    private readonly EditHistory _history = new();
    private readonly CancellationTokenSource _lifetime = new();
    private GearLibrary? _library;
    private GearPictures? _pictures;
    private GearToml? _source;
    private GearToml? _saved;
    private GearCompiler.Result? _result;
    private GearCatalog? _catalog;
    private IReadOnlyDictionary<string, long> _largestTextures = new Dictionary<string, long>();
    private string _filter = string.Empty;
    private GearPlace? _place;
    private bool _showsOnlyNew;
    private bool _isLoading;
    private GearGender _gender;
    private GearPieceItem? _selected;
    private GearColorItem? _selectedColor;

    public GearEditorViewModel(StockGear? stock = null)
    {
        _stock = stock ?? StockGear.Current;
        _history.Changed += Raise;
        Places = [new GearChoice<GearPlace?>(null, "All places"), .. GearPlace.All.Select(place => new GearChoice<GearPlace?>(place, place.Name))];
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Where gear.toml is. Null until one is opened.</summary>
    public string? FilePath { get; private set; }
    public bool HasFile => _source != null;
    public string Title => FilePath == null ? "Gear" : $"Gear — {Path.GetFileName(FilePath)}{(IsModified ? " *" : string.Empty)}";
    public bool IsModified => _source != null && _source.Text != _saved?.Text;

    /// <summary>What happened last, or why something did not work.</summary>
    public string Message { get; private set; } = string.Empty;
    public bool HasMessage => Message.Length > 0;
    /// <summary>Why there are no pictures and sizes. Empty when there are.</summary>
    public string GameProblem { get; private set; } = "Reading the game…";
    /// <summary>Whether the game is being read. Until then, there are no models to choose from.</summary>
    public bool IsLoading => _isLoading;
    public bool CanAddPiece => HasFile && !_isLoading && _selected != null;

    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;
    public string UndoText => _history.UndoDescription is { } name ? $"Undo {name} (Ctrl+Z)" : "Undo (Ctrl+Z)";
    public string RedoText => _history.RedoDescription is { } name ? $"Redo {name} (Ctrl+Y)" : "Redo (Ctrl+Y)";

    public IReadOnlyList<GearProblem> Problems => _result?.Problems ?? [];
    public bool HasProblems => Problems.Count > 0;
    public string ProblemText => (Problems.Count(problem => problem.IsError), Problems.Count(problem => !problem.IsError)) switch
    {
        (0, 0) => "No problems",
        (0, var warnings) => warnings == 1 ? "1 warning" : $"{warnings} warnings",
        (var errors, _) => errors == 1 ? "1 error" : $"{errors} errors"
    };
    public bool HasErrors => _result?.HasErrors == true;

    /// <summary>The room that both games have for the rows of gear.bin.</summary>
    public IReadOnlyList<GearRoomBar> Room { get; private set; } = [];

    public GearPictures? Pictures => _pictures;

    // --- The list ----------------------------------------------------------------------------------------------------

    public IReadOnlyList<GearChoice<GearPlace?>> Places { get; }
    public IReadOnlyList<GearPieceItem> Pieces { get; private set; } = [];
    public string CountText => Pieces.Count == 1 ? "1 piece" : $"{Pieces.Count} pieces";

    public string Filter
    {
        get => _filter;
        set
        {
            _filter = value ?? string.Empty;
            ShowPieces(keepForms: true);
        }
    }

    public GearChoice<GearPlace?> Place
    {
        get => Places.First(choice => choice.Value == _place);
        set
        {
            _place = value?.Value;
            ShowPieces(keepForms: true);
        }
    }

    public bool ShowsOnlyNew
    {
        get => _showsOnlyNew;
        set
        {
            _showsOnlyNew = value;
            ShowPieces(keepForms: true);
        }
    }

    public bool ShowsFemale
    {
        get => _gender == GearGender.Female;
        set
        {
            var gender = value ? GearGender.Female : GearGender.Male;
            if (_gender != gender)
            {
                _gender = gender;
                ShowPieces(keepForms: true);
            }
        }
    }

    public bool ShowsMale { get => !ShowsFemale; set => ShowsFemale = !value; }

    // --- The selection -----------------------------------------------------------------------------------------------

    public GearPieceItem? Selected
    {
        get => _selected;
        set
        {
            // The list has no selection for a moment while its rows are replaced.
            if (value != null && value != _selected)
            {
                Select(value, color: null);
            }
        }
    }

    public bool HasSelection => _selected != null;
    public IReadOnlyList<GearColorItem> Colors { get; private set; } = [];

    public GearColorItem? SelectedColor
    {
        get => _selectedColor;
        set
        {
            if (value != null && value != _selectedColor)
            {
                _selectedColor = value;
                OpenColorForm();
                Raise();
            }
        }
    }

    /// <summary>What the large picture shows. It includes changes that are not applied yet.</summary>
    public GearView? Preview { get; private set; }
    public string PreviewText { get; private set; } = string.Empty;
    /// <summary>Why the preview does not look as expected.</summary>
    public string PreviewProblem { get; private set; } = string.Empty;
    public bool HasPreviewProblem => PreviewProblem.Length > 0;
    public IReadOnlyList<GearRoomBar> Memory { get; private set; } = [];

    public NewPieceForm? PieceForm { get; private set; }
    public ColorForm? ColorForm { get; private set; }
    public bool HasPieceForm => PieceForm != null;
    public bool HasColorForm => ColorForm != null;
    public bool CanRemovePiece => PieceForm is { IsNew: false };
    public bool CanRemoveColor => ColorForm is { IsNew: false };
    public bool CanAddColor => _selected != null && _source != null && !_isLoading && KindOf(_selected.Number) is GearColorKind.Texture or GearColorKind.Tint;

    public bool CanWearCamos => _source != null && _selected != null && CamoRow != null;
    /// <summary>Whether the piece could get the camos.</summary>
    public bool CanGetCamos => _source != null && _library != null && _selected != null && CamoRow == null &&
                               KindOf(_selected.Number) == GearColorKind.Texture && _selected.Place != GearPlace.Face;
    public string CamoText => CamoRow is { } row
        ? $"Wears all {_source!.Camos.Count} camos, as the colors 0x{row.Row.FirstColor:X2} to 0x{row.Row.FirstColor + _source.Camos.Count - 1:X2}."
        : "Does not wear the camos.";
    private Placed<CamoPieceRow>? CamoRow => _source?.CamoPieces.FirstOrDefault(placed => placed.Row.Piece == _selected?.Number);

    /// <summary>The patterns that many pieces can wear, in the order of their colors.</summary>
    public IReadOnlyList<GearTextureItem> Camos { get; private set; } = [];
    /// <summary>The colors of weapon skins, by the numbers that players have saved.</summary>
    public IReadOnlyList<GearTextureItem> Skins { get; private set; } = [];

    public string NewCamoName { get; set; } = string.Empty;
    public string NewCamoTexture { get; set; } = string.Empty;
    public string NewSkinName { get; set; } = string.Empty;
    public string NewSkinTexture { get; set; } = string.Empty;

    // --- Opening and saving ------------------------------------------------------------------------------------------

    /// <summary>Reads the models and textures of the game, for the pictures and sizes.</summary>
    public async Task LoadGameAsync(GameLibrary game, Endianness byteOrder)
    {
        _isLoading = true;
        try
        {
            var shared = await game.OpenSharedAsync(byteOrder, _lifetime.Token);
            if (game.Index is not { } index)
            {
                ShowGameProblem("Choose the folder of MGO2 or of the native PC version in the preferences to see pictures and sizes.");
                return;
            }
            var library = await Task.Run(() => GearLibrary.Open(index, shared, byteOrder), _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if (!library.HasPages)
            {
                ShowGameProblem("The folder of the open game has no gear of MGO2. Choose MGO2 or the native PC version in the preferences.");
                return;
            }
            await UseAsync(library);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error(exception, "Failed to read the gear of the game");
            ShowGameProblem($"The gear of the game could not be read: {exception.Message}");
        }
        finally
        {
            _isLoading = false;
            Raise();
        }
    }

    internal async Task UseAsync(GearLibrary library)
    {
        _ = Task.Run(library.PrepareSharedTextures, _lifetime.Token);
        // Reads all pages here, so that the window finds their sizes at once. The largest page of each file says how much
        // the game itself needs at most.
        _largestTextures = await Task.Run(() => GearPlace.All
            .SelectMany(place => new[] { place.PageFile, place.ColorFile }).OfType<string>().Distinct()
            .ToDictionary(file => file, file =>
            {
                library.GetPages(file);
                return FindStockPages(file).Select(page => library.GetPage(file, page)?.VideoMemory ?? 0).DefaultIfEmpty().Max();
            }), _lifetime.Token);
        _library = library;
        _pictures?.Dispose();
        _pictures = new GearPictures(library);
        GameProblem = string.Empty;
        _isLoading = false;
        ShowPieces();
    }

    private IEnumerable<int> FindStockPages(string file) => new[] { GearGender.Male, GearGender.Female }
        .SelectMany(gender => _stock.GetPieces(gender).Values.Select(piece => (gender, piece, Place: GearPlace.Of(piece.Number))))
        .SelectMany(entry => entry.Place?.PageFile == file
            ? [entry.piece.Page]
            : entry.Place?.ColorFile == file
                ? _stock.GetColors(entry.gender, entry.piece.Number).Select(color => color.Page)
                : Enumerable.Empty<int>())
        .Distinct();

    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="InvalidDataException">The file is not a gear.toml.</exception>
    public async Task OpenAsync(string path)
    {
        var source = GearToml.Read(await File.ReadAllTextAsync(path, _lifetime.Token));
        FilePath = path;
        _history.Clear();
        _source = _saved = source;
        Message = string.Empty;
        Compile();
        ShowPieces();
    }

    /// <summary>Writes gear.toml, and with it gear.bin and the copy in the source code of the plugin.</summary>
    /// <param name="confirm">Asks with a title, a text and the name of the button that goes on.</param>
    public async Task<bool> SaveAsync(Func<string, string, string, Task<bool>> confirm)
    {
        if (_source is not { } source || FilePath is not { } path || _result is not { } result)
        {
            return false;
        }
        if (result.HasErrors)
        {
            Show("Nothing was saved, because gear.bin cannot be built. Fix the errors first.");
            return false;
        }
        try
        {
            if (File.Exists(path) && await File.ReadAllTextAsync(path) is var now && now != _saved?.Text && now != source.Text &&
                !await confirm("Another program changed this file", $"{Path.GetFileName(path)} is not the same as when Haven opened it. " +
                    "Saving replaces those changes with yours.", "Replace"))
            {
                return false;
            }
            var folder = Path.GetDirectoryName(path)!;
            var binary = Path.Combine(folder, "gear.bin");
            var old = File.Exists(binary) ? GearBin.Read(await File.ReadAllBytesAsync(binary)) : null;
            if (old != null && GearCompiler.FindBreakingChanges(old, result.Bin) is { Count: > 0 } changes &&
                !await confirm(
                    "This changes outfits that players have saved",
                    "Saved outfits and the shop have only numbers, so a number has to keep its meaning.\n\n" +
                    string.Join('\n', changes.Take(8)) + (changes.Count > 8 ? $"\nand {changes.Count - 8} more" : string.Empty),
                    "Save anyway"))
            {
                return false;
            }

            var revision = old?.Revision ?? 1;
            var data = GearCompiler.Compile(source, _stock, revision).Bin.Build();
            if (old != null && !data.AsSpan().SequenceEqual(old.Build()))
            {
                data = GearCompiler.Compile(source, _stock, ++revision).Bin.Build();
            }
            await File.WriteAllTextAsync(path, source.Text);
            await File.WriteAllBytesAsync(binary, data);
            var code = Path.GetFullPath(Path.Combine(folder, "..", "src", "SaveMGO", "Game", "Gear", "GearFileDefault.inl"));
            var hasCode = Directory.Exists(Path.GetDirectoryName(code));
            if (hasCode)
            {
                await File.WriteAllTextAsync(code, GearBin.ToSourceCode(data));
            }
            _saved = source;
            Show($"Saved gear.toml and gear.bin, revision {revision}" + (hasCode ? ", and GearFileDefault.inl." : "."));
            return true;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error(exception, "Failed to save the gear");
            Show($"The gear could not be saved: {exception.Message}");
            return false;
        }
    }

    public void Undo() => _history.Undo();
    public void Redo() => _history.Redo();

    /// <summary>Tells which textures of the shown color are missing in the game.</summary>
    public void ReportMissing(IReadOnlyList<uint> textures)
    {
        PreviewProblem = textures.Count == 0
            ? string.Empty
            : $"The game does not load {string.Join(", ", textures.Select(texture => $"0x{texture:X6}"))} for this color, so it shows " +
              "another texture. Is the page right?";
        Raise();
    }

    private void Compile()
    {
        _result = GearCompiler.Compile(_source!, _stock);
        _catalog = new GearCatalog(_stock, _source!, _result.Bin);
        Room = _result.Room.Select(room => new GearRoomBar(room.Name, new MemoryBar(
            $"{room.Used:N0} / {room.Limit:N0}", (double)room.Used / room.Limit,
            room.Used > room.Limit ? MemoryLevel.Danger : room.Used > room.Limit * 0.9 ? MemoryLevel.Caution : MemoryLevel.Good,
            room.Details))).ToArray();
        Camos = _source!.Camos.Select((camo, index) => new GearTextureItem($"{index + 1}", camo.Row.Name, camo.Row.Texture)).ToArray();
        Skins = _source.SkinColors.Select((skin, index) => new GearTextureItem(
            $"{index + 1}", skin.Note.TrimStart("0123456789 ".ToCharArray()) is { Length: > 0 } name ? name : "Weapon skin", skin.Row)).ToArray();
    }

    /// <returns>Whether the file changed. If not, the message says why.</returns>
    private bool Edit(string description, Func<GearToml, GearToml> change)
    {
        if (_source is not { } before)
        {
            return false;
        }
        GearToml after;
        try
        {
            after = change(before);
        }
        catch (InvalidDataException exception)
        {
            Show($"This could not be written to gear.toml: {exception.Message}");
            return false;
        }
        Message = string.Empty;
        if (after.Text == before.Text)
        {
            ShowPieces();
            return true;
        }
        _history.Execute(description, () => Use(after), () => Use(before));
        return true;

        void Use(GearToml source)
        {
            _source = source;
            Compile();
            ShowPieces();
        }
    }

    private void Show(string message)
    {
        Message = message;
        Raise();
    }

    private void ShowGameProblem(string problem)
    {
        GameProblem = problem;
        Raise();
    }

    private void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public void Dispose()
    {
        _lifetime.Cancel();
        _pictures?.Dispose();
    }
}

/// <summary>A bar with a name.</summary>
public sealed record GearRoomBar(string Name, MemoryBar Bar);

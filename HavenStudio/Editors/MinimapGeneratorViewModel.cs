using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Formats.Geo;
using HavenStudio.Navigation;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using OpenTK.Mathematics;
using Serilog;

namespace HavenStudio.Editors;

/// <summary>A picture in four bytes for every pixel, from the top left.</summary>
public sealed record MinimapPicture(int Width, int Height, byte[] Rgba);

/// <summary>One of the pictures that the game lays over each other to a map.</summary>
public sealed class MinimapFloor : INotifyPropertyChanged
{
    private float _from;
    private float _to;
    private bool _isWritten;

    /// <param name="isNew">Whether the map does not have the picture yet.</param>
    internal MinimapFloor(MinimapService.MinimapTexture texture, bool isNew)
    {
        Texture = texture;
        Storey = MinimapFloors.GetStorey(texture.Label);
        CanStay = !isNew;
        // The game shows these for few players. They are cut by hand.
        _isWritten = isNew || !texture.Label.Contains("mini", StringComparison.OrdinalIgnoreCase);
    }

    internal MinimapService.MinimapTexture Texture { get; }
    internal byte[] Generated { get; set; } = [];
    public string Name => Texture.Label;
    public int Storey { get; }
    public string Title => Storey < 0 ? $"Basement {-Storey}" : $"Floor {Storey}";

    /// <summary>The heights that the picture shows.</summary>
    public float From { get => _from; set => Set(ref _from, value); }
    public float To { get => _to; set => Set(ref _to, value); }

    /// <summary>Whether the map has a picture that can be kept.</summary>
    public bool CanStay { get; }

    /// <summary>Whether the map gets the new picture.</summary>
    public bool IsWritten { get => _isWritten; set => Set(ref _isWritten, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}

/// <summary>Draws the minimap of a stage from its collision, and lets the user choose the floors.</summary>
public sealed class MinimapGeneratorViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<MinimapGeneratorViewModel>();
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(120);

    /// <summary>Smaller parts, such as the roofs of cars, are not offered.</summary>
    private const int SmallestOffer = 1500;
    private static readonly (byte Red, byte Green, byte Blue) Background = (0x2C, 0x3A, 0x44);
    private static readonly (byte Red, byte Green, byte Blue) LeftOut = (0x7A, 0x3B, 0x3B);

    private readonly IWorkspaceCatalog _stage;
    private readonly IReadOnlyList<NavTriangle> _collision;
    private readonly IReadOnlyList<GeoEffect> _effects;
    private readonly Func<IReadOnlyList<WorkspaceChange>, Task> _apply;
    private readonly HashSet<MinimapArea> _areas = [];
    private MinimapGround? _ground;
    private CancellationTokenSource? _work;
    private MinimapFloor? _selectedFloor;
    private MinimapSet? _set;
    private MinimapProjection? _gameScale;
    private IReadOnlyList<Vector3> _spawns = [];
    private MinimapProjection _projection;
    private bool _isBusy = true;
    private bool _showsCurrent;
    private bool _isSettingFloors;
    private string _message = string.Empty;

    /// <param name="apply">Gives the new files to the map.</param>
    public MinimapGeneratorViewModel(
        IWorkspaceCatalog stage,
        IReadOnlyList<NavTriangle> collision,
        IReadOnlyList<GeoEffect> effects,
        Func<IReadOnlyList<WorkspaceChange>, Task> apply)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(collision);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(apply);
        (_stage, _collision, _effects, _apply) = (stage, collision, effects, apply);
    }

    public IReadOnlyList<MinimapFloor> Floors { get; private set; } = [];

    /// <summary>Whether the stage has no minimap yet, so that it gets the files for one.</summary>
    public bool IsNew => _set != null;

    /// <summary>The sets of pictures that a new minimap can have.</summary>
    public IReadOnlyList<MinimapSet> Sets { get; private set; } = [];
    public bool HasChoice => Sets.Count > 1;

    public MinimapSet? SelectedSet
    {
        get => _set;
        set
        {
            if (value != null && value != _set && IsNew && !_isBusy)
            {
                _ = ShowAsync(value);
            }
        }
    }

    public MinimapFloor? SelectedFloor
    {
        get => _selectedFloor;
        set
        {
            if (value != null && _selectedFloor != value)
            {
                _selectedFloor = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Picture));
            }
        }
    }

    /// <summary>The lowest and highest ground, for the sliders.</summary>
    public float Lowest { get; private set; }
    public float Highest { get; private set; } = 1;

    /// <summary>Whether the picture that the map has now is shown instead.</summary>
    public bool ShowsCurrent
    {
        get => _showsCurrent;
        set
        {
            _showsCurrent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Picture));
        }
    }

    public MinimapPicture? Picture => _selectedFloor is { } floor ? Compose(floor) : null;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            _isBusy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanApply));
        }
    }

    public bool CanApply => !_isBusy && _ground != null && Floors.Any(floor => floor.IsWritten);

    public string Message
    {
        get => _message;
        private set
        {
            _message = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasMessage));
        }
    }

    public bool HasMessage => _message.Length > 0;

    /// <summary>Whether the values are those that the game has for the stage.</summary>
    public bool IsScaleKnown => _projection == _gameScale;

    /// <summary>Whether the user can return to the values of the game.</summary>
    public bool CanUseGameScale => _gameScale != null && !IsScaleKnown;

    public string ScaleText => IsScaleKnown
        ? MinimapFit.IsOnPicture(_spawns, MinimapSpawns.GetPlane(_effects, _projection))
            ? "The game has these values for this map, so it needs no change."
            : "The game has these values for this stage, but they belong to another map. Yours is not on the picture with them."
        : _gameScale != null
            ? "The values that the game has for this stage belong to another map. These fit yours. The game needs them too, see below the picture."
            : "The game has no values for this stage. These fit the map. The game needs them too, see below the picture.";

    /// <summary>What has to be in the code of the game, or null while the game has the values already.</summary>
    public MinimapCode? Code { get; private set; }
    public bool HasCode => Code != null;

    /// <summary>How the map lies on the picture. These are the values of the game.</summary>
    public double ScaleX { get => _projection.ScaleX; set => SetProjection(_projection with { ScaleX = value }); }
    public double ScaleZ { get => _projection.ScaleZ; set => SetProjection(_projection with { ScaleZ = value }); }
    public double OffsetX { get => _projection.OffsetX; set => SetProjection(_projection with { OffsetX = value }); }
    public double OffsetZ { get => _projection.OffsetZ; set => SetProjection(_projection with { OffsetZ = value }); }

    /// <summary>What is calculated right now.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task LoadAsync()
    {
        try
        {
            var textures = await Task.Run(() => MinimapService.Load(_stage, withEmpty: true));
            if (textures.Count == 0)
            {
                Sets = MinimapSet.Find(MinimapService.GetStageName(_stage)) is { } set ? [set] : MinimapSet.Choices;
                OnPropertyChanged(nameof(Sets));
                OnPropertyChanged(nameof(HasChoice));
                await ShowAsync(Sets[0]);
                return;
            }
            await ShowAsync(textures);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Failed to read the minimap of {Stage}", _stage.RootPath);
            IsBusy = false;
            Message = $"The minimap of this stage could not be read: {exception.Message}";
        }
    }

    /// <summary>Starts a minimap that the stage does not have yet.</summary>
    private Task ShowAsync(MinimapSet set)
    {
        _set = set;
        OnPropertyChanged(nameof(IsNew));
        OnPropertyChanged(nameof(SelectedSet));
        return ShowAsync(MinimapService.CreateEmpty(MinimapService.GetStageName(_stage), set));
    }

    private async Task ShowAsync(IReadOnlyList<MinimapService.MinimapTexture> textures)
    {
        foreach (var floor in Floors)
        {
            floor.PropertyChanged -= OnFloorChanged;
        }
        Floors = textures
            .Where(texture => texture.Width == textures[0].Width && texture.Height == textures[0].Height)
            // The data of a picture can be missing although the list has it.
            .Select(texture => new MinimapFloor(texture, IsNew || texture.Rgba.All(value => value == 0)))
            .OrderBy(floor => floor.Storey)
            .ToArray();
        foreach (var floor in Floors)
        {
            floor.PropertyChanged += OnFloorChanged;
        }
        _ground = null;
        OnPropertyChanged(nameof(Floors));
        SelectedFloor = MainFloor;

        _spawns = MinimapGround.FindSpawns(_effects);
        var first = textures[0];
        _gameScale = MinimapService.FindGameScale(MinimapService.GetStageName(_stage));
        // A new map often has the stage of another one, and lies somewhere else.
        if (first.Projection is { } known && MinimapFit.IsOnPicture(_spawns, MinimapSpawns.GetPlane(_effects, known)))
        {
            _projection = known;
            NotifyProjection();
            await Start(FindGroundAsync);
        }
        else
        {
            await FitAsync();
        }
    }

    /// <summary>Makes the map as large as it fits on its picture.</summary>
    public Task FitAsync() => Floors.Count == 0 ? Task.CompletedTask : Start(async cancellationToken =>
    {
        var texture = MainFloor.Texture;
        // The game shows the picture of some maps larger than that of others.
        var canvas = _gameScale ?? new MinimapProjection(
            0, 0, 0, 0, MinimapProjection.UsualCanvas * texture.Width / texture.Height, MinimapProjection.UsualCanvas);
        var projection = await Task.Run(
            () => MinimapFit.Find(
                _collision, _effects, _spawns, texture.Width, texture.Height, canvas.CanvasWidth, canvas.CanvasHeight, cancellationToken),
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _projection = projection;
        NotifyProjection();
        await FindGroundAsync(cancellationToken);
    });

    public void UseGameScale()
    {
        if (_gameScale is { } scale)
        {
            SetProjection(scale);
        }
    }

    /// <summary>Sets the heights of all floors again.</summary>
    public void SuggestHeights()
    {
        if (_ground != null)
        {
            SetFloors();
            _ = Start(PaintAsync);
        }
    }

    /// <summary>Leaves out the part of the map at a place of the picture, or brings it back.</summary>
    /// <param name="u">From the left (0) to the right (1).</param>
    /// <param name="v">From the top (0) to the bottom (1).</param>
    public void ToggleArea(double u, double v)
    {
        if (_ground is not { } ground || _selectedFloor is not { } floor || _isBusy)
        {
            return;
        }
        var pixel = Math.Clamp((int)(v * ground.Height), 0, ground.Height - 1) * ground.Width +
            Math.Clamp((int)(u * ground.Width), 0, ground.Width - 1);
        var range = new MinimapRange(floor.From, floor.To);
        var area = ground.Areas
            .Where(area => _areas.Contains(area) || area.Cells.Count >= SmallestOffer)
            .Select(area => (Area: area, Height: area.Cells
                .Where(place => PixelOf(ground, place.Cell) == pixel)
                .Select(place => ground.HeightOf(place.Step))
                .Where(range.Contains)
                .DefaultIfEmpty(float.MinValue)
                .Max()))
            .Where(found => found.Height > float.MinValue)
            .OrderByDescending(found => found.Height)
            .Select(found => found.Area)
            .FirstOrDefault();
        if (area != null)
        {
            if (!_areas.Remove(area))
            {
                _areas.Add(area);
            }
            _ = Start(PaintAsync);
        }
    }

    /// <summary>Gives the new pictures to the map, as one step that can be undone.</summary>
    public async Task ApplyAsync()
    {
        if (!CanApply)
        {
            return;
        }
        var pictures = Floors.Where(floor => floor.IsWritten).ToDictionary(floor => floor.Texture.Id, floor => floor.Generated);
        IsBusy = true;
        Message = string.Empty;
        try
        {
            var set = _set;
            var (texture, projection) = (MainFloor.Texture, _projection);
            await _apply(await Task.Run(() =>
            {
                MinimapService.RememberScale(pictures.Values, texture.Width, texture.Height, projection);
                return MinimapService.BuildChanges(_stage, pictures, set);
            }));
            Message = "The map has the new minimap. Save the map to keep it.";
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Failed to write the minimap of {Stage}", _stage.RootPath);
            Message = $"The minimap could not be changed: {exception.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Dispose() => _work?.Cancel();

    private MinimapFloor MainFloor => Floors.FirstOrDefault(floor => floor.Storey > 0) ?? Floors[0];

    private void SetProjection(MinimapProjection projection)
    {
        if (projection == _projection || projection.ScaleX <= 0 || projection.ScaleZ <= 0)
        {
            return;
        }
        _projection = projection;
        NotifyProjection();
        _ = Start(FindGroundAsync);
    }

    private void NotifyProjection()
    {
        OnPropertyChanged(nameof(ScaleX));
        OnPropertyChanged(nameof(ScaleZ));
        OnPropertyChanged(nameof(OffsetX));
        OnPropertyChanged(nameof(OffsetZ));
        OnPropertyChanged(nameof(IsScaleKnown));
        OnPropertyChanged(nameof(CanUseGameScale));
        OnPropertyChanged(nameof(ScaleText));
    }

    private void UpdateCode()
    {
        Code = null;
        var set = _set ?? MinimapSet.FindByPicture(MainFloor.Name);
        if (!IsScaleKnown && set != null && _areas.Count > 0 && _ground is { } ground)
        {
            var size = MinimapSpawns.FindSize(_effects);
            var columns = _areas.SelectMany(area => area.Cells).Select(place => place.Cell % ground.Columns).ToArray();
            var rows = _areas.SelectMany(area => area.Cells).Select(place => place.Cell / ground.Columns).ToArray();
            var plane = MinimapSpawns.GetPlane(_effects, _projection);
            Code = MinimapCode.Create(
                MinimapService.GetStageName(_stage),
                set,
                _projection,
                size?.Size,
                size?.Centre,
                new Vector2(
                    (float)((columns.Max() - columns.Min() + 1) / (ground.Columns * plane.ScaleU)),
                    (float)((rows.Max() - rows.Min() + 1) / (ground.Rows * plane.ScaleV))),
                _areas.Min(area => area.Lowest),
                _areas.Max(area => area.Highest));
        }
        OnPropertyChanged(nameof(Code));
        OnPropertyChanged(nameof(HasCode));
    }

    private void OnFloorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MinimapFloor.IsWritten))
        {
            OnPropertyChanged(nameof(CanApply));
        }
        else if (!_isSettingFloors)
        {
            _ = Start(PaintAsync);
        }
    }

    /// <summary>Runs one calculation at a time. A newer one takes the place of the one before.</summary>
    private Task Start(Func<CancellationToken, Task> calculate)
    {
        _work?.Cancel();
        return Work = RunAsync();

        async Task RunAsync()
        {
            using var work = _work = new CancellationTokenSource();
            IsBusy = true;
            try
            {
                // While a slider moves, every value starts a calculation.
                await Task.Delay(Pause, work.Token);
                await calculate(work.Token);
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested)
            {
                // A newer calculation shows its own result.
            }
            finally
            {
                if (_work == work)
                {
                    _work = null;
                    IsBusy = false;
                }
            }
        }
    }

    private async Task FindGroundAsync(CancellationToken cancellationToken)
    {
        _ground = null;
        var texture = MainFloor.Texture;
        var plane = MinimapSpawns.GetPlane(_effects, _projection);
        var ground = await Task.Run(
            () => MinimapGround.Find(
                _collision, _spawns, plane, texture.Width, texture.Height, cancellationToken),
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _ground = ground;
        _areas.Clear();
        _areas.UnionWith(ground.Areas.Where(area => area.IsPlayable));
        Message = _areas.Count == 0
            ? "No ground with spawns was found on the picture. Check the scale, or click the parts that belong to the map."
            : string.Empty;
        SetFloors();
        await PaintAsync(cancellationToken);
    }

    private void SetFloors()
    {
        var storeys = Floors.Select(floor => floor.Storey).Distinct().ToArray();
        var ranges = MinimapFloors.Assign(_ground!, _areas, storeys.Length, Array.IndexOf(storeys, MainFloor.Storey));
        Lowest = ranges[0].From;
        Highest = Math.Max(Lowest + 1, ranges[^1].To);
        _isSettingFloors = true;
        // Before the floors, because sliders keep their values between these.
        OnPropertyChanged(nameof(Lowest));
        OnPropertyChanged(nameof(Highest));
        foreach (var floor in Floors)
        {
            (floor.From, floor.To) = ranges[Array.IndexOf(storeys, floor.Storey)];
        }
        _isSettingFloors = false;
    }

    private async Task PaintAsync(CancellationToken cancellationToken)
    {
        if (_ground is not { } ground)
        {
            // The scale was changed, and then a floor before the ground was found.
            await FindGroundAsync(cancellationToken);
            return;
        }
        var areas = _areas.ToArray();
        var main = MainFloor;
        var mainRange = new MinimapRange(main.From, main.To);
        var floors = Floors.Select(floor => (Floor: floor, Range: new MinimapRange(floor.From, floor.To))).ToArray();
        var pictures = await Task.Run(
            () => floors.Select(floor => MinimapPainter.Paint(
                ground,
                areas,
                floor.Range,
                MinimapFloors.FindLevel(ground, areas, mainRange, floor.Range),
                floor.Floor.Storey == main.Storey,
                cancellationToken)).ToArray(),
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var (floor, picture) in floors.Zip(pictures))
        {
            floor.Floor.Generated = picture;
        }
        UpdateCode();
        OnPropertyChanged(nameof(Picture));
    }

    /// <summary>Lays a picture over a dark ground. Parts of the floor that are left out are red.</summary>
    private MinimapPicture Compose(MinimapFloor floor)
    {
        var texture = floor.Texture;
        var rgba = new byte[texture.Width * texture.Height * 4];
        var leftOut = new bool[texture.Width * texture.Height];
        if (!_showsCurrent && _ground is { } ground)
        {
            var range = new MinimapRange(floor.From, floor.To);
            foreach (var (cell, step) in ground.Areas
                         .Where(area => !_areas.Contains(area) && area.Cells.Count >= SmallestOffer)
                         .SelectMany(area => area.Cells))
            {
                if (range.Contains(ground.HeightOf(step)))
                {
                    leftOut[PixelOf(ground, cell)] = true;
                }
            }
        }
        for (var pixel = 0; pixel < leftOut.Length; pixel++)
        {
            var alpha = _showsCurrent ? texture.Rgba[pixel * 4 + 3] : pixel < floor.Generated.Length ? floor.Generated[pixel] : 0;
            var (red, green, blue) = leftOut[pixel] ? LeftOut : Background;
            rgba[pixel * 4] = Blend(red);
            rgba[pixel * 4 + 1] = Blend(green);
            rgba[pixel * 4 + 2] = Blend(blue);
            rgba[pixel * 4 + 3] = 255;

            byte Blend(byte under) => (byte)(under + (255 - under) * alpha / 255);
        }
        return new MinimapPicture(texture.Width, texture.Height, rgba);
    }

    private static int PixelOf(MinimapGround ground, int cell)
    {
        var (row, column) = Math.DivRem(cell, ground.Columns);
        return row / ground.Detail * ground.Width + column / ground.Detail;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

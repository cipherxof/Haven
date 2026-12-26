using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using HavenStudio.Formats.Gear;

namespace HavenStudio.Editors.Gear;

/// <summary>Values that a user changes before they become part of gear.toml.</summary>
public abstract class GearForm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Raised after a value changed, so that the preview can show it.</summary>
    public event Action? Changed;

    /// <summary>What is wrong with the values, or empty.</summary>
    public string Problem => FindProblem() ?? string.Empty;
    public bool HasProblem => FindProblem() != null;
    public bool IsValid => !HasProblem;

    protected abstract string? FindProblem();

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }
        field = value;
        Raise();
    }

    /// <summary>Changes a value that no user typed, so the preview stays as it is.</summary>
    protected void Show<T>(ref T field, T value)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    protected void Raise()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        Changed?.Invoke();
    }

    protected static string Hash(uint hash) => hash == 0 ? string.Empty : $"0x{hash:X6}";
}

/// <summary>A model that the game has a page for.</summary>
public sealed record GearModelChoice(int Page, uint Model, string Title)
{
    public override string ToString() => Title;
}

/// <summary>A page with textures.</summary>
public sealed record GearTextureChoice(int Page, uint Texture, string Title)
{
    public override string ToString() => Title;
}

/// <summary>A value with the text that a list shows for it.</summary>
public sealed record GearChoice<T>(T Value, string Title)
{
    public override string ToString() => Title;
}

/// <summary>One gender of a new piece.</summary>
public sealed class NewPieceSideForm : GearForm
{
    private bool _isUsed;
    private string _model = string.Empty;
    private string _page = "0";
    private GearChoice<int?> _kind = Kinds[0];
    private bool _fits;
    private bool _canFit;

    public static readonly GearChoice<int?>[] Kinds =
    [
        new(null, "As the copied piece"), new(GearColorKind.None, "No colors"), new(GearColorKind.Texture, "Textures"),
        new(GearColorKind.Tint, "Tints")
    ];

    public required string Title { get; init; }
    public required IReadOnlyList<GearModelChoice> Models { get; init; }
    public IReadOnlyList<GearChoice<int?>> AllKinds => Kinds;
    public bool HasModels => Models.Count > 0;

    public bool IsUsed { get => _isUsed; set => Set(ref _isUsed, value); }
    public string Model { get => _model; set => Set(ref _model, value ?? string.Empty); }
    public string Page { get => _page; set => Set(ref _page, value ?? string.Empty); }
    public GearChoice<int?> Kind { get => _kind; set => Set(ref _kind, value ?? _kind); }
    /// <summary>Whether the body hides the same parts as below the copied piece.</summary>
    public bool Fits { get => _fits; set => Set(ref _fits, value); }
    /// <summary>Whether the copied piece hides anything.</summary>
    public bool CanFit
    {
        get => _canFit;
        internal set => Show(ref _canFit, value);
    }

    public GearModelChoice? Choice
    {
        get => Models.FirstOrDefault(choice => choice.Page == GearText.Number(Page, ushort.MaxValue) &&
                                               choice.Model == GearModelName.Parse(Model)?.Hash);
        set
        {
            if (value != null)
            {
                (_model, _page) = (Hash(value.Model), $"{value.Page}");
                _isUsed = true;
                Raise();
            }
        }
    }

    public NewPieceSide? ToSide() =>
        IsUsed && GearModelName.Parse(Model) is { } model && GearText.Number(Page, ushort.MaxValue) is { } page
            ? new NewPieceSide(model, (int)page, Kind.Value)
            : null;

    protected override string? FindProblem() =>
        !IsUsed ? null
        : GearModelName.Parse(Model) == null ? $"{Title}: enter the name of a model, or its hash such as 0xB09BA1."
        : GearText.Number(Page, ushort.MaxValue) == null ? $"{Title}: the page is a number."
        : null;
}

/// <summary>A new piece of gear.toml.</summary>
public sealed class NewPieceForm : GearForm
{
    private int _number;
    private GearChoice<int>? _like;
    private string _note = string.Empty;

    public NewPieceForm(NewPieceSideForm male, NewPieceSideForm female)
    {
        (Male, Female) = (male, female);
        male.Changed += Raise;
        female.Changed += Raise;
    }

    /// <summary>The row that is edited. Null for a piece that is not in the file yet.</summary>
    public Placed<NewPieceRow>? Row { get; init; }
    public required IReadOnlyList<GearChoice<int>> Numbers { get; init; }
    /// <summary>The pieces of the game that can be worn in the same place.</summary>
    public required IReadOnlyList<GearChoice<int>> Likes { get; init; }
    /// <summary>Whether the body hides something below a piece of the game.</summary>
    public required Func<GearGender, int, bool> HasFitRules { get; init; }
    public NewPieceSideForm Male { get; }
    public NewPieceSideForm Female { get; }
    public bool IsNew => Row == null;
    public string Title => IsNew ? "New piece" : "Piece";
    public string ApplyText => IsNew ? "Add piece" : "Apply";

    public GearChoice<int>? Number
    {
        get => Numbers.FirstOrDefault(choice => choice.Value == _number);
        set => Set(ref _number, value?.Value ?? _number);
    }

    public GearChoice<int>? Like
    {
        get => _like;
        set
        {
            var like = value ?? _like;
            Male.CanFit = like != null && HasFitRules(GearGender.Male, like.Value);
            Female.CanFit = like != null && HasFitRules(GearGender.Female, like.Value);
            Set(ref _like, like);
        }
    }

    public string Note { get => _note; set => Set(ref _note, value?.ReplaceLineEndings(" ") ?? string.Empty); }

    public NewPieceRow ToRow() => new(_number, Like?.Value ?? 0, Male.ToSide(), Female.ToSide());

    protected override string? FindProblem() =>
        Number == null ? "All numbers of this place are taken."
        : Like == null ? "Choose the piece that this one copies."
        : !Male.IsUsed && !Female.IsUsed ? "Choose a model for at least one gender."
        : Male.HasProblem ? Male.Problem
        : Female.HasProblem ? Female.Problem
        : null;
}

/// <summary>One gender of a color.</summary>
public sealed class ColorSideForm : GearForm
{
    private bool _isUsed;
    private string _page = string.Empty;
    private string _texture = string.Empty;
    private string _swap = string.Empty;
    private string _modelTexture = string.Empty;
    private int _hue;
    private int _shade;

    public required string Title { get; init; }
    /// <summary>A <see cref="GearColorKind"/>.</summary>
    public required int Kind { get; init; }
    public required IReadOnlyList<GearTextureChoice> Textures { get; init; }
    public bool IsTint => Kind == GearColorKind.Tint;
    public bool HasTextures => Textures.Count > 0 && !IsTint;
    /// <summary>Whether the gender can wear the piece at all.</summary>
    public required bool IsPossible { get; init; }

    public bool IsUsed { get => _isUsed; set => Set(ref _isUsed, value); }
    public string Page { get => _page; set => Set(ref _page, value ?? string.Empty); }
    public string Texture { get => _texture; set => Set(ref _texture, value ?? string.Empty); }
    /// <summary>More textures to replace, as from, to, from, to.</summary>
    public string Swap { get => _swap; set => Set(ref _swap, value ?? string.Empty); }
    /// <summary>What all colors of the piece replace or tint. They share it.</summary>
    public string ModelTexture { get => _modelTexture; set => Set(ref _modelTexture, value ?? string.Empty); }
    public int Hue { get => _hue; set => Set(ref _hue, Math.Clamp(value, 0, 1000)); }
    public int Shade { get => _shade; set => Set(ref _shade, Math.Clamp(value, 0, 1000)); }

    public GearTextureChoice? Choice
    {
        get => Textures.FirstOrDefault(choice => choice.Page == GearText.Number(Page, ushort.MaxValue) &&
                                                 choice.Texture == GearText.Number(Texture, GearToml.LargestHash));
        set
        {
            if (value != null)
            {
                (_page, _texture, _isUsed) = ($"{value.Page}", Hash(value.Texture), true);
                Raise();
            }
        }
    }

    public uint ModelTextureHash => GearText.Number(ModelTexture, GearToml.LargestHash) ?? 0;

    public ColorSide? ToSide()
    {
        if (!IsUsed)
        {
            return null;
        }
        if (IsTint)
        {
            return new ColorSide(Hue: Hue == 0 ? null : Hue, Shade: Shade == 0 ? null : Shade);
        }
        var swap = ReadSwap();
        return new ColorSide(
            (int?)GearText.Number(Page, ushort.MaxValue), GearText.Number(Texture, GearToml.LargestHash),
            swap is { Count: > 0 } ? swap : null);
    }

    public void Fill(ColorSide side)
    {
        _isUsed = true;
        _page = side.Page?.ToString() ?? string.Empty;
        _texture = Hash(side.Texture ?? 0);
        _swap = string.Join(", ", (side.Swap ?? []).Select(Hash));
        (_hue, _shade) = (side.Hue ?? 0, side.Shade ?? 0);
    }

    protected override string? FindProblem() =>
        !IsUsed || IsTint ? null
        : Page.Length > 0 && GearText.Number(Page, ushort.MaxValue) == null ? $"{Title}: the page is a number."
        : Texture.Length > 0 && GearText.Number(Texture, GearToml.LargestHash) == null
            ? $"{Title}: a texture is a hash such as 0x5262E6."
        : ReadSwap() == null ? $"{Title}: the other textures are two or four hashes with commas between them."
        : ModelTexture.Length > 0 && GearText.Number(ModelTexture, GearToml.LargestHash) == null
            ? $"{Title}: the texture of the model is a hash such as 0x3750D8."
        : null;

    private List<uint>? ReadSwap()
    {
        var parts = Swap.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        var hashes = parts.Select(part => GearText.Number(part, GearToml.LargestHash)).OfType<uint>().ToList();
        return hashes.Count == parts.Length && hashes.Count is 0 or 2 or 4 ? hashes : null;
    }
}

/// <summary>A color of gear.toml that belongs to one piece.</summary>
public sealed class ColorForm : GearForm
{
    private string _number = string.Empty;
    private string _name = string.Empty;
    private GearChoice<int>? _icon;
    private bool _usesIcon;

    public ColorForm(ColorSideForm male, ColorSideForm female)
    {
        (Male, Female) = (male, female);
        male.Changed += Raise;
        female.Changed += Raise;
    }

    public required int Piece { get; init; }
    public Placed<ColorRow>? Row { get; init; }
    /// <summary>The names that the game has for colors.</summary>
    public required IReadOnlyList<GearChoice<int>> Icons { get; init; }
    public ColorSideForm Male { get; }
    public ColorSideForm Female { get; }
    public bool IsNew => Row == null;
    public string Title => IsNew ? "New color" : "Color";
    public string ApplyText => IsNew ? "Add color" : "Apply";

    public string Number { get => _number; set => Set(ref _number, value ?? string.Empty); }
    public string Name { get => _name; set => Set(ref _name, value ?? string.Empty); }
    public GearChoice<int>? Icon { get => _icon; set => Set(ref _icon, value ?? _icon); }
    public bool UsesIcon { get => _usesIcon; set => Set(ref _usesIcon, value); }

    public ColorRow ToRow() => new(
        (int)(GearText.Number(Number, byte.MaxValue) ?? 0), UsesIcon ? null : Name, UsesIcon ? Icon?.Value : null,
        Male.ToSide(), Female.ToSide());

    protected override string? FindProblem() =>
        GearText.Number(Number, byte.MaxValue) == null ? "The number of the color is from 0x00 to 0xFF."
        : UsesIcon && Icon == null ? "Choose the name that the game has."
        : !UsesIcon && !GearToml.IsName(Name) ? $"A name has 1 to {GearCompiler.LongestName} plain characters."
        : !Male.IsUsed && !Female.IsUsed ? "Choose at least one gender."
        : Male.HasProblem ? Male.Problem
        : Female.HasProblem ? Female.Problem
        : null;
}

using System;
using System.ComponentModel;
using System.Globalization;
using HavenStudio.Formats.Gear;
using HavenStudio.Services.Game;

namespace HavenStudio.Editors.Gear;

/// <summary>A piece in the list.</summary>
public sealed class GearPieceItem(
    int number, string name, GearPlace place, bool isNew, GearView? view, GearPictures? pictures, bool hasMale, bool hasFemale)
    : INotifyPropertyChanged
{
    private MemoryBar? _memory;

    public int Number { get; } = number;
    public string Id { get; } = $"0x{number:X2}";
    public string Name { get; } = name;
    public GearPlace Place { get; } = place;
    /// <summary>Whether it comes from gear.toml.</summary>
    public bool IsNew { get; } = isNew;
    public GearView? View { get; } = view;
    public GearPictures? Pictures { get; } = pictures;
    public string Details { get; } = place.Name + (hasMale && hasFemale ? string.Empty : hasMale ? ", male" : ", female");

    /// <summary>How full the piece makes the buffer for its model. Null when the model is always loaded.</summary>
    public MemoryBar? Memory
    {
        get => _memory;
        set
        {
            _memory = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    public bool HasMemory => _memory != null;

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>A color of the selected piece.</summary>
public sealed record GearColorItem(GearColorEntry Entry, GearView? View, GearPictures? Pictures)
{
    public int Number => Entry.Color.Number;
    public string Id => $"0x{Entry.Color.Number:X2}";
    public string Name => Entry.Name.Length > 0 ? Entry.Name : "No name";
    public bool IsCustom => Entry.Origin == GearOrigin.Custom;
    public bool IsFromGame => Entry.Origin == GearOrigin.Game;
    public string Tip => $"{Name}\n" + Entry.Origin switch
    {
        GearOrigin.Game => "Comes with the game",
        GearOrigin.Camo => "Camo for many pieces",
        _ => "Color of SaveMGO"
    } + (Entry.IsHidden ? "\nNever shown, because the game has a color with this number" : string.Empty);
}

/// <summary>A row in the list of camos or weapon skins.</summary>
public sealed record GearTextureItem(string Id, string Name, uint Texture)
{
    public string TextureText => $"0x{Texture:X6}";
}

internal static class GearText
{
    public static string Kilobytes(long bytes) => (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>A bar for a limit that must not be exceeded, but may be reached.</summary>
    public static MemoryBar Bar(long used, long limit, string details, MemoryLevel over = MemoryLevel.Danger) => new(
        $"{Kilobytes(used)} / {Kilobytes(limit)} KB", limit == 0 ? 0 : (double)used / limit,
        used > limit ? over : MemoryLevel.Good, details);

    /// <summary>Reads what a user typed, such as 0x45 or 69.</summary>
    public static uint? Number(string? text, uint highest)
    {
        text = text?.Trim() ?? string.Empty;
        var isHex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return uint.TryParse(
                   isHex ? text[2..] : text, isHex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                   CultureInfo.InvariantCulture, out var number) && number <= highest
            ? number
            : null;
    }
}

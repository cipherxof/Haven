using System;
using System.Collections.Generic;
using System.Linq;

namespace HavenStudio.Formats.Gear;

/// <summary>What the rows of gear.toml need of the room that both games have for them.</summary>
public sealed record GearRoom(string Name, int Used, int Limit, string Details);

/// <summary>
/// Turns gear.toml into the rows of gear.bin and finds mistakes. This has to do the same as build_gear.py of
/// mgo-plugin, because both write the same file.
/// </summary>
public sealed class GearCompiler
{
    public const int LastMenuColor = 63;
    public const int LongestName = 63;
    /// <summary>The color of a weapon skin that turns it golden. It has no row.</summary>
    public const int GoldSkin = 255;

    private const int NewPieceLimit = 32;
    private const int FaceNameLimit = 32;
    private const int FitCopyLimit = 100;
    private const int SkinSlotLimit = 32;
    private const int SkinColorLimit = 254;
    private const int NameLimit = GearBin.LastIcon - GearBin.FirstIcon + 1;

    private static readonly GearGender[] Genders = [GearGender.Male, GearGender.Female];

    private readonly GearToml _source;
    private readonly StockGear _stock;
    private readonly GearBin _bin;
    private readonly List<GearProblem> _problems;
    private readonly Dictionary<string, int> _icons = [];
    private readonly Dictionary<GearGender, Dictionary<int, int>> _kinds;
    private readonly Dictionary<(GearGender Gender, int Piece, int Color), string> _used = [];
    private int _fitCopies;

    private GearCompiler(GearToml source, StockGear stock, uint revision)
    {
        _source = source;
        _stock = stock;
        _bin = new GearBin { Revision = revision };
        _problems = [.. source.Problems];
        _kinds = Genders.ToDictionary(
            gender => gender, gender => stock.GetPieces(gender).ToDictionary(piece => piece.Key, piece => piece.Value.Kind));
    }

    /// <param name="Bin">Only complete when there is no error among the problems.</param>
    public sealed record Result(GearBin Bin, IReadOnlyList<GearProblem> Problems, IReadOnlyList<GearRoom> Room)
    {
        public bool HasErrors => Problems.Any(problem => problem.IsError);
    }

    public static Result Compile(GearToml source, StockGear stock, uint revision = 1)
    {
        var compiler = new GearCompiler(source, stock, revision);
        // New pieces come first, because the colors can be for them. The camos have the first names.
        compiler.AddPieces();
        compiler.AddCamos();
        compiler.AddColors();
        compiler.AddNames();
        compiler.AddFitRules();
        compiler.AddSkins();
        return new Result(compiler._bin, compiler._problems, compiler.MeasureRoom());
    }

    private void AddPieces()
    {
        foreach (var (row, gender, side) in
                 from placed in _source.NewPieces
                 from gender in Genders
                 let side = placed.Row[gender]
                 where side != null
                 select (placed.Row, gender, side))
        {
            if (_kinds[gender].ContainsKey(row.Piece))
            {
                Error(row.Piece, $"New piece {Id(row.Piece)} ({Name(gender)}): this number is already taken.");
            }
            if (!_stock.GetPieces(gender).TryGetValue(row.Like, out var like))
            {
                Error(row.Piece, $"New piece {Id(row.Piece)} ({Name(gender)}): the game has no piece {Id(row.Like)} to copy.");
                continue;
            }
            _kinds[gender][row.Piece] = side.Kind ?? like.Kind;
            _bin[PiecesOf(gender)].Add(
            [
                (uint)row.Like, (uint)row.Piece, side.Model.Hash, (uint)side.Page, (uint?)side.Kind ?? GearBin.KeepKind
            ]);
        }
        foreach (var gender in Genders.Where(gender => _bin[PiecesOf(gender)].Count > NewPieceLimit))
        {
            Error(null, $"There are more than {NewPieceLimit} new pieces ({Name(gender)}).");
        }
    }

    private void AddCamos()
    {
        foreach (var camo in _source.Camos.Select(placed => placed.Row))
        {
            if (_icons.ContainsKey(camo.Name))
            {
                Error(null, $"There are two camos with the name {camo.Name}.");
            }
            _bin[GearSection.Camos].Add([camo.Texture, GetIcon(camo.Name)]);
        }

        var pieces = new HashSet<int>();
        foreach (var row in _source.CamoPieces.Select(placed => placed.Row))
        {
            var where = $"Camos of {Id(row.Piece)}";
            if (!pieces.Add(row.Piece))
            {
                Error(row.Piece, $"{where}: the piece is listed twice.");
            }
            var numbers = new List<uint> { (uint)row.Piece, (uint)row.FirstColor };
            foreach (var gender in Genders)
            {
                if (row[gender] is not { } side)
                {
                    numbers.AddRange(new uint[6]);
                    continue;
                }
                if (KindOf(gender, row.Piece) != GearColorKind.Texture)
                {
                    Error(row.Piece, $"{where} ({Name(gender)}): the textures of this piece cannot be changed.");
                }
                numbers.AddRange([(uint)side.Page, side.ModelTexture, .. Pad(side.Swap)]);
                for (var camo = 0; camo < _source.Camos.Count; camo++)
                {
                    Claim(gender, row.Piece, row.FirstColor + camo, _source.Camos[camo].Row.Name);
                }
            }
            if (row.FirstColor + _source.Camos.Count - 1 - LastMenuColor is > 0 and var hidden)
            {
                Warn(row.Piece, $"{where}: {hidden} of them have a color above {LastMenuColor}, which the menu does not list.");
            }
            _bin[GearSection.CamoPieces].Add(numbers.ToArray());
        }
    }

    private void AddColors()
    {
        var rows = Genders.ToDictionary(gender => gender, _ => new List<uint[]>());
        foreach (var (group, row) in _source.ColorGroups.SelectMany(group => group.Colors.Select(color => (group, color.Row))))
        {
            var where = $"Color {Id(row.Color)} of {Id(group.Piece)}";
            var isFace = IsFace(group.Piece);
            var icon = row.Name != null ? GetIcon(row.Name) : (uint)row.Icon!;
            if (row.Color > LastMenuColor)
            {
                Warn(group.Piece, $"{where}: the menu lists only colors up to {LastMenuColor}.");
            }
            if (isFace && icon >= GearBin.FirstIcon && _bin[GearSection.MenuFaces].All(face => face[0] != icon))
            {
                _bin[GearSection.MenuFaces].Add([icon]);
            }
            foreach (var gender in Genders)
            {
                if (row[gender] is not { } side)
                {
                    continue;
                }
                var kind = KindOf(gender, group.Piece);
                var hasTextures = side.Texture != null || side.Swap != null;
                if (!isFace && kind == null)
                {
                    Error(group.Piece, $"{where} ({Name(gender)}): there is no such piece.");
                }
                if (side.IsTint && hasTextures)
                {
                    Error(group.Piece, $"{where} ({Name(gender)}): a color is either a tint or a texture.");
                }
                if (side.IsTint && kind != GearColorKind.Tint)
                {
                    Error(group.Piece, $"{where} ({Name(gender)}): this piece cannot be tinted.");
                }
                if (hasTextures && !isFace && kind != GearColorKind.Texture)
                {
                    Error(group.Piece, $"{where} ({Name(gender)}): the textures of this piece cannot be changed.");
                }
                Claim(gender, group.Piece, row.Color, row.Name ?? $"icon {Id(row.Icon!.Value)}");
                rows[gender].Add(
                [
                    (uint)group.Piece, (uint)row.Color, icon, (uint)(side.Page ?? 0), group[gender], side.Texture ?? 0,
                    .. side.IsTint ? [(uint)(side.Hue ?? 0), (uint)(side.Shade ?? 0), 0, 0] : Pad(side.Swap ?? [])
                ]);
            }
        }

        foreach (var gender in Genders)
        {
            // The colors of a piece stay in the order of the file.
            var sorted = rows[gender].OrderBy(row => row[0]).ToList();
            _bin[ColorsOf(gender)].AddRange(sorted);
            CheckNames(gender, sorted);
        }
    }

    /// <summary>The games turn a name back into a color, so a piece cannot use one twice.</summary>
    private void CheckNames(GearGender gender, List<uint[]> colors)
    {
        foreach (var group in colors.Where(row => row[2] != 0).GroupBy(row => (Piece: (int)row[0], Icon: (int)row[2])))
        {
            if (group.Select(row => row[1]).Distinct().Count() > 1)
            {
                Error(group.Key.Piece, $"{Id(group.Key.Piece)} ({Name(gender)}): two colors have the name {NameOf(group.Key.Icon)}.");
            }
            if (_source.CamoPieces.Any(piece => piece.Row.Piece == group.Key.Piece) &&
                group.Key.Icon - GearBin.FirstIcon is >= 0 and var name && name < _bin[GearSection.Camos].Count)
            {
                Error(group.Key.Piece, $"{Id(group.Key.Piece)} ({Name(gender)}): a color has the name of the camo {NameOf(group.Key.Icon)}.");
            }
        }
    }

    private void AddNames()
    {
        if (_bin.Names.Count > NameLimit)
        {
            Error(null, $"There is room for {NameLimit} names of colors and camos, but there are {_bin.Names.Count}.");
        }
        if (_bin[GearSection.MenuFaces].Count > FaceNameLimit)
        {
            Error(null, $"There are more than {FaceNameLimit} names of face paints.");
        }
        _bin[GearSection.MenuColors].AddRange(_bin.Names.Select((_, index) => new[] { (uint)(GearBin.FirstIcon + index) }));
    }

    private void AddFitRules()
    {
        foreach (var rule in _source.FitRules.Select(placed => placed.Row))
        {
            if (!_stock.FitRules.TryGetValue(rule.Like.Hash, out var copies))
            {
                Error(null, $"The game has no fit rules for the model {rule.Like}.");
            }
            _fitCopies += copies;
            _bin[GearSection.FitRules].Add([rule.Like.Hash, rule.Model.Hash]);
        }
        if (_fitCopies > FitCopyLimit)
        {
            Error(null, $"The fit rules add {_fitCopies} rows, but there is room for {FitCopyLimit}.");
        }
    }

    private void AddSkins()
    {
        _bin[GearSection.SkinColors].Add([0]);
        _bin[GearSection.SkinColors].AddRange(_source.SkinColors.Select(color => new[] { color.Row }));
        if (_source.SkinColors.Count > SkinColorLimit)
        {
            Error(null, $"There are more than {SkinColorLimit} weapon skins.");
        }
        foreach (var slot in _source.SkinSlots.Select(placed => placed.Row))
        {
            if (slot is { Plain: not null, Base: null })
            {
                Error(null, "A weapon that has a plain texture also needs the base texture.");
            }
            _bin[GearSection.SkinSlots].Add([slot.Base ?? 0, slot.Plain ?? slot.Base ?? 0]);
        }
        if (_source.SkinSlots.Count > SkinSlotLimit)
        {
            Error(null, $"There are more than {SkinSlotLimit} weapons with skins.");
        }
        while (_bin[GearSection.SkinSlots].Count < SkinSlotLimit)
        {
            _bin[GearSection.SkinSlots].Add([0, 0]);
        }
    }

    private List<GearRoom> MeasureRoom() =>
    [
        new("Names", _bin.Names.Count, NameLimit, "The names of all colors and camos. Each needs an icon number, and there are no more of them."),
        new("New pieces", Genders.Max(gender => _bin[PiecesOf(gender)].Count), NewPieceLimit, "The new pieces of the gender that has more of them."),
        new("Fit rules", _fitCopies, FitCopyLimit, "The rows that the fit rules add to the table of the game."),
        new("Weapon skins", _source.SkinColors.Count, SkinColorLimit, "The colors of weapon skins. Number 255 is gold and needs no row."),
        new("gear.bin", _bin.Build().Length, GearBin.SizeLimit, "The size of the file in bytes. The plugin does not read a larger one.")
    ];

    /// <summary>
    /// What saved outfits lose. They have only numbers, so each number has to keep its meaning. A color can get another
    /// name or other textures, but with both at once it is another color.
    /// </summary>
    public static IReadOnlyList<string> FindBreakingChanges(GearBin old, GearBin now)
    {
        var after = Describe(now);
        var changes = new List<string>();
        foreach (var (key, was) in Describe(old))
        {
            if (!after.TryGetValue(key, out var found))
            {
                changes.Add($"{key} is gone. It was {was.Name}.");
            }
            else if (found.Name != was.Name && (was.Looks == null || found.Looks != was.Looks))
            {
                changes.Add($"{key} was {was.Name} and is now {found.Name}.");
            }
        }
        return changes;
    }

    private static Dictionary<string, (string Name, string? Looks)> Describe(GearBin bin)
    {
        var found = new Dictionary<string, (string, string?)>();
        foreach (var gender in Genders)
        {
            foreach (var row in bin[ColorsOf(gender)])
            {
                found[$"Color {Id((int)row[1])} of {Id((int)row[0])} ({Name(gender)})"] = (Label(row[2]), string.Join(' ', row.Skip(3)));
            }
            foreach (var row in bin[PiecesOf(gender)])
            {
                found[$"Piece {Id((int)row[1])} ({Name(gender)})"] = ($"the model 0x{row[2]:X6}", $"{row[3]}");
            }
            foreach (var row in bin[GearSection.CamoPieces].Where(row => row[2 + 6 * (int)gender + 1] != 0))
            {
                found[$"The first camo of {Id((int)row[0])} ({Name(gender)})"] = ($"color {Id((int)row[1])}", null);
            }
        }
        foreach (var (row, index) in bin[GearSection.Camos].Select((row, index) => (row, index)))
        {
            found[$"Camo {index + 1}"] = (Label(row[1]), $"{row[0]}");
        }
        foreach (var (row, index) in bin[GearSection.SkinColors].Select((row, index) => (row, index)))
        {
            found[$"Weapon skin {index}"] = ($"the texture 0x{row[0]:X6}", null);
        }
        foreach (var (row, index) in bin[GearSection.SkinSlots].Select((row, index) => (row, index)).Where(slot => slot.row[0] != 0))
        {
            found[$"Weapon {index} with skins"] = ($"the texture 0x{row[0]:X6}", $"{row[1]}");
        }
        return found;

        string Label(uint icon) => icon >= GearBin.FirstIcon ? bin.Names[(int)icon - GearBin.FirstIcon] : $"icon {Id((int)icon)}";
    }

    private uint GetIcon(string name)
    {
        if (!_icons.TryGetValue(name, out var icon))
        {
            _icons[name] = icon = GearBin.FirstIcon + _bin.Names.Count;
            _bin.Names.Add(name);
        }
        return (uint)icon;
    }

    private string NameOf(int icon) => icon >= GearBin.FirstIcon
        ? _bin.Names[icon - GearBin.FirstIcon]
        : _stock.ColorNames.GetValueOrDefault(icon, $"of icon {Id(icon)}");

    /// <summary>The colors of the game come first in both programs, so a new one can never replace them.</summary>
    private void Claim(GearGender gender, int piece, int color, string name)
    {
        if (!_used.TryAdd((gender, piece, color), name))
        {
            Error(piece, $"{name}: color {Id(color)} of {Id(piece)} ({Name(gender)}) is already {_used[(gender, piece, color)]}.");
        }
        if (_stock.HasColor(gender, piece, color))
        {
            Warn(piece, $"{name}: the game has a color {Id(color)} of {Id(piece)} ({Name(gender)}), so this one is never shown.");
        }
    }

    private int? KindOf(GearGender gender, int piece) => _kinds[gender].TryGetValue(piece, out var kind) ? kind : null;

    private void Error(int? piece, string text) => _problems.Add(new GearProblem(true, text, piece));
    private void Warn(int? piece, string text) => _problems.Add(new GearProblem(false, text, piece));

    private static uint[] Pad(IReadOnlyList<uint> swap) => [.. swap, .. new uint[4 - swap.Count]];
    /// <summary>Face paints name their texture for each of the first eight faces.</summary>
    private static bool IsFace(int piece) => piece < 8;
    private static GearSection PiecesOf(GearGender gender) => gender == GearGender.Male ? GearSection.PiecesMale : GearSection.PiecesFemale;
    private static GearSection ColorsOf(GearGender gender) => gender == GearGender.Male ? GearSection.ColorsMale : GearSection.ColorsFemale;
    private static string Id(int number) => $"0x{number:X2}";
    private static string Name(GearGender gender) => gender == GearGender.Male ? "male" : "female";
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HavenStudio.Formats.Gear;
using HavenStudio.Services.Game;

namespace HavenStudio.Editors.Gear;

public sealed partial class GearEditorViewModel
{
    /// <summary>What a color can change on a model, for the models that were asked for so far.</summary>
    private readonly Dictionary<uint, (uint Texture, uint Material)?> _patterns = [];

    // --- Pieces ------------------------------------------------------------------------------------------------------

    /// <summary>Starts a new piece for the place of the selected one. It is added when the form is applied.</summary>
    public void StartPiece()
    {
        if (!CanAddPiece || _selected is not { } selected)
        {
            return;
        }
        PieceForm = CreatePieceForm(selected.Place, row: null);
        ColorForm = null;
        ShowPreview();
        Raise();
    }

    private NewPieceForm CreatePieceForm(GearPlace place, Placed<NewPieceRow>? row)
    {
        var taken = _catalog!.Numbers.ToHashSet();
        // Colors and camos belong to a number, so a piece that has any keeps it.
        var isFixed = row != null && (HasCustomColors(row.Row.Piece) || _source!.CamoPieces.Any(camos => camos.Row.Piece == row.Row.Piece));
        var numbers = place.AllNumbers.Where(number => number == row?.Row.Piece || !isFixed && !taken.Contains(number))
            .Select(number => new GearChoice<int>(number, $"0x{number:X2}")).ToArray();
        var likes = Genders.SelectMany(gender => _stock.GetPieces(gender).Values)
            .Where(piece => GearPlace.Of(piece.Number) == place).DistinctBy(piece => piece.Number).OrderBy(piece => piece.Number)
            .Select(piece => new GearChoice<int>(piece.Number, $"0x{piece.Number:X2}  {piece.Name}")).ToArray();
        var models = FindModels(place);
        var form = new NewPieceForm(CreateSide(GearGender.Male), CreateSide(GearGender.Female))
        {
            Row = row, Numbers = numbers, Likes = likes,
            HasFitRules = (gender, like) => _stock.GetPieces(gender).GetValueOrDefault(like) is { } piece && _stock.FitRules.ContainsKey(piece.Model)
        };
        form.Number = numbers.FirstOrDefault(choice => row == null || choice.Value == row.Row.Piece);
        form.Like = likes.FirstOrDefault(choice => choice.Value == (row?.Row.Like ?? _selected?.Number)) ?? likes.FirstOrDefault();
        form.Note = row?.Note ?? string.Empty;
        form.Changed += OnFormChanged;
        return form;

        NewPieceSideForm CreateSide(GearGender gender)
        {
            var side = new NewPieceSideForm { Title = gender == GearGender.Male ? "Male" : "Female", Models = models };
            if (row?.Row[gender] is { } known)
            {
                side.Model = known.Model.ToString();
                side.Page = $"{known.Page}";
                side.Kind = NewPieceSideForm.Kinds.First(kind => kind.Value == known.Kind);
                side.IsUsed = true;
                side.Fits = FindFitRule(known.Model.Hash) != null;
            }
            return side;
        }
    }

    private Placed<FitRuleRow>? FindFitRule(uint model) => _source!.FitRules.FirstOrDefault(placed => placed.Row.Model.Hash == model);

    /// <summary>The models of the game for a place. Those that no piece uses yet come first.</summary>
    private IReadOnlyList<GearModelChoice> FindModels(GearPlace place)
    {
        if (place.PageFile == null || _library == null)
        {
            return [];
        }
        var users = Genders.SelectMany(gender => _catalog!.Numbers.Select(number => _catalog.GetPiece(gender, number)))
            .OfType<GearPiece>().GroupBy(piece => piece.Model).ToDictionary(group => group.Key, group => group.First());
        return _library.GetPages(place.PageFile)
            .SelectMany(page => page.Models.Select(model => (page, model)))
            .OrderBy(entry => users.ContainsKey(entry.model))
            .Select(entry => new GearModelChoice(entry.page.Number, entry.model,
                $"0x{entry.model:X6}  page {entry.page.Number}" +
                (users.TryGetValue(entry.model, out var user) ? $", {(user.Name.Length > 0 ? user.Name : $"0x{user.Number:X2}")}" : ", not used")))
            .ToArray();
    }

    public void ApplyPiece()
    {
        if (PieceForm is not { IsValid: true } form)
        {
            return;
        }
        var row = form.ToRow();
        if (!Edit(form.IsNew ? "add piece" : "change piece", source =>
        {
            var before = source;
            source = form.Row is { } old ? source.Replace(old, row, form.Note.Trim()) : source.Add(row, form.Note.Trim());
            return SetFitRules(source, before, form, row);
        }))
        {
            return;
        }
        if (_catalog!.Numbers.Contains(row.Piece))
        {
            _selected = ToItem(_catalog, row.Piece);
            ShowPieces();
        }
    }

    /// <summary>Lets the body hide the same parts below the models of a piece as below the piece that it copies.</summary>
    private GearToml SetFitRules(GearToml source, GearToml before, NewPieceForm form, NewPieceRow row)
    {
        var old = form.Row?.Row;
        // Both genders can have the same model, and then share its rule.
        var models = new[] { (Gender: GearGender.Male, form.Male), (Gender: GearGender.Female, form.Female) }
            .Where(entry => row[entry.Gender] != null)
            .GroupBy(entry => row[entry.Gender]!.Model.Hash)
            .Select(group => (
                Hash: group.Key, row[group.First().Gender]!.Model, Fits: group.Any(entry => entry.Item2.Fits),
                Like: _stock.GetPieces(group.First().Gender).GetValueOrDefault(row.Like)?.Model))
            .ToArray();
        foreach (var (hash, model, fits, like) in models)
        {
            var known = source.FitRules.FirstOrDefault(placed => placed.Row.Model.Hash == hash);
            var isUnchanged = old != null && old.Like == row.Like && fits == (known != null) &&
                              Genders.Any(gender => old[gender]?.Model.Hash == hash);
            if (isUnchanged || like == null)
            {
                continue;
            }
            if (!fits || !_stock.FitRules.ContainsKey(like.Value))
            {
                source = known == null ? source : source.Remove(known);
            }
            else if (known == null)
            {
                source = source.Add(new FitRuleRow(like.Value, model), string.Empty);
            }
            else if (known.Row.Like.Hash != like)
            {
                source = source.Replace(known, new FitRuleRow(like.Value, model));
            }
        }
        var gone = old == null ? [] : Genders.Select(gender => old[gender]?.Model.Hash).OfType<uint>().Except(models.Select(model => model.Hash));
        return RemoveUnusedFitRules(source, before, gone);
    }

    /// <summary>Removes the rules of models that no new piece has any more.</summary>
    private static GearToml RemoveUnusedFitRules(GearToml source, GearToml before, IEnumerable<uint> models)
    {
        foreach (var model in models.Distinct().ToArray())
        {
            var isUsed = source.NewPieces.Any(placed => Genders.Any(gender => placed.Row[gender]?.Model.Hash == model));
            if (!isUsed && before.FitRules.Any(placed => placed.Row.Model.Hash == model) &&
                source.FitRules.FirstOrDefault(placed => placed.Row.Model.Hash == model) is { } rule)
            {
                source = source.Remove(rule);
            }
        }
        return source;
    }

    /// <summary>Removes the selected piece with its colors, camos and fit rules.</summary>
    public void RemovePiece()
    {
        if (PieceForm?.Row is not { } row)
        {
            return;
        }
        var number = row.Row.Piece;
        Edit("remove piece", source =>
        {
            var before = source;
            if (source.CamoPieces.FirstOrDefault(placed => placed.Row.Piece == number) is { } camos)
            {
                source = source.Remove(camos);
            }
            if (source.ColorGroups.FirstOrDefault(group => group.Piece == number) is { } group)
            {
                source = source.Remove(group);
            }
            source = source.Remove(source.NewPieces.First(placed => placed.Row.Piece == number));
            return RemoveUnusedFitRules(source, before, Genders.Select(gender => row.Row[gender]?.Model.Hash).OfType<uint>());
        });
    }

    // --- Colors ------------------------------------------------------------------------------------------------------

    /// <summary>Starts a color for the selected piece, with the first free number.</summary>
    public async Task StartColorAsync()
    {
        if (!CanAddColor || !await FindPatternsAsync())
        {
            return;
        }
        ColorForm = CreateColorForm(
            _selected!, row: null, _source!.ColorGroups.FirstOrDefault(group => group.Piece == _selected!.Number));
        ShowPreview();
        Raise();
    }

    private ColorForm CreateColorForm(GearPieceItem item, Placed<ColorRow>? row, ColorGroup? group)
    {
        var used = Genders.SelectMany(gender => _catalog!.GetColors(gender, item.Number)).Select(entry => entry.Color.Number).ToHashSet();
        var names = (item.Place == GearPlace.Face ? _stock.FacePaintNames : _stock.ColorNames)
            .Select(name => new GearChoice<int>(name.Key, name.Value)).ToArray();
        var textures = FindTextures(item.Place);
        var form = new ColorForm(CreateSide(GearGender.Male), CreateSide(GearGender.Female))
        {
            Piece = item.Number, Row = row, Icons = names
        };
        form.Number = $"0x{row?.Row.Color ?? Enumerable.Range(0, GearCompiler.LastMenuColor + 1).FirstOrDefault(number => !used.Contains(number)):X2}";
        form.Name = row?.Row.Name ?? string.Empty;
        form.UsesIcon = row?.Row.Icon != null;
        form.Icon = names.FirstOrDefault(name => name.Value == row?.Row.Icon);
        form.Changed += OnFormChanged;
        return form;

        ColorSideForm CreateSide(GearGender gender)
        {
            var piece = _catalog!.GetPiece(gender, item.Number);
            var side = new ColorSideForm
            {
                Title = gender == GearGender.Male ? "Male" : "Female",
                Kind = piece?.Kind ?? GearColorKind.None,
                IsPossible = piece != null,
                Textures = textures
            };
            if (row?.Row[gender] is { } known)
            {
                side.Fill(known);
            }
            else if (row == null)
            {
                side.IsUsed = piece != null;
            }
            if (piece != null)
            {
                var texture = group?[gender] ?? 0;
                side.ModelTexture = (texture != 0 ? texture : FindModelTexture(piece, gender)) is > 0 and var hash
                    ? $"0x{hash:X6}" : string.Empty;
            }
            return side;
        }
    }

    /// <summary>Reads what colors can change on the models of the selected piece.</summary>
    /// <returns>False when something else is selected by now.</returns>
    private async Task<bool> FindPatternsAsync()
    {
        if (_library is not { } library || _selected is not { } item || _catalog is not { } catalog)
        {
            return true;
        }
        var pieces = Genders.Select(gender => catalog.GetPiece(gender, item.Number)).OfType<GearPiece>().ToArray();
        var patterns = await Task.Run(() => pieces.Select(piece => library.FindPattern(item.Place, piece)).ToArray());
        for (var i = 0; i < pieces.Length; i++)
        {
            _patterns[pieces[i].Model] = patterns[i];
        }
        return catalog == _catalog && item.Number == _selected?.Number;
    }

    /// <summary>What the colors of a piece replace or tint: the same as those of the game, or the pattern of the model.</summary>
    private uint FindModelTexture(GearPiece piece, GearGender gender)
    {
        if (_stock.GetColors(gender, piece.Number).FirstOrDefault(color => color.ModelTexture != 0) is { } known)
        {
            return known.ModelTexture;
        }
        return _patterns.GetValueOrDefault(piece.Model) is { } pattern
            ? piece.Kind == GearColorKind.Tint ? pattern.Material : pattern.Texture
            : 0;
    }

    /// <summary>The textures in the pages for colors. Those that no color uses yet come first.</summary>
    private IReadOnlyList<GearTextureChoice> FindTextures(GearPlace place)
    {
        if (place.ColorFile == null || _library == null)
        {
            return [];
        }
        var users = Genders.SelectMany(gender => _catalog!.Numbers.Where(number => GearPlace.Of(number) == place)
                .SelectMany(number => _catalog.GetColors(gender, number)))
            .SelectMany(entry => entry.Color.Replacements.Select(pair => (Texture: pair.To, entry.Name)))
            .GroupBy(entry => entry.Texture).ToDictionary(group => group.Key, group => group.First().Name);
        return _library.GetPages(place.ColorFile)
            .SelectMany(page => page.Textures.Select(texture => (page, texture)))
            .OrderBy(entry => users.ContainsKey(entry.texture))
            .Select(entry => new GearTextureChoice(entry.page.Number, entry.texture,
                $"0x{entry.texture:X6}  page {entry.page.Number}, " + (users.TryGetValue(entry.texture, out var user) ? user : "not used")))
            .ToArray();
    }

    public void ApplyColor()
    {
        if (ColorForm is not { IsValid: true } form)
        {
            return;
        }
        var row = form.ToRow();
        var (male, female) = (form.Male.ModelTextureHash, form.Female.ModelTextureHash);
        var isDone = Edit(form.IsNew ? "add color" : "change color", source =>
        {
            if (form.Row is { } old)
            {
                source = source.Replace(old, row);
            }
            else
            {
                source = source.Add(form.Piece, row, male, female, _selected!.Name.ToLowerInvariant());
            }
            var group = source.ColorGroups.First(group => group.Piece == form.Piece);
            return (group.Male, group.Female) == (male, female) ? source : source.SetModelTextures(group, male, female);
        });
        if (isDone)
        {
            SelectedColor = Colors.FirstOrDefault(color => color.Number == row.Color && color.IsCustom);
        }
    }

    public void RemoveColor()
    {
        if (ColorForm is { Row: { } row } form)
        {
            Edit("remove color", source => source.Remove(source.ColorGroups.First(group => group.Piece == form.Piece), row));
        }
    }

    /// <summary>Gives up what was typed.</summary>
    public void Cancel() => ShowPieces();

    // --- Camos -------------------------------------------------------------------------------------------------------

    /// <summary>Lets the selected piece wear all camos, with the first numbers that have room for them.</summary>
    public async Task AddCamosAsync()
    {
        if (!CanGetCamos || !await FindPatternsAsync())
        {
            return;
        }
        var number = _selected!.Number;
        var used = Genders.SelectMany(gender => _catalog!.GetColors(gender, number)).Select(entry => entry.Color.Number).ToHashSet();
        var count = _source!.Camos.Count;
        var first = Enumerable.Range(0, Math.Max(0, GearCompiler.LastMenuColor + 2 - count))
            .Cast<int?>().FirstOrDefault(start => Enumerable.Range(start!.Value, count).All(color => !used.Contains(color)));
        var (male, female) = (CreateSide(GearGender.Male), CreateSide(GearGender.Female));
        if (first == null || male == null && female == null)
        {
            Show(first == null
                ? $"There are no {count} free numbers in a row for the camos."
                : "The model has no pattern that a camo could replace.");
            return;
        }
        Edit("add camos", source => source.Add(new CamoPieceRow(number, first.Value, male, female), _selected.Name.ToLowerInvariant()));

        CamoSide? CreateSide(GearGender gender) =>
            _catalog!.GetPiece(gender, number) is { Kind: GearColorKind.Texture } piece &&
            FindModelTexture(piece, gender) is > 0 and var texture
                ? new CamoSide(0, texture, [])
                : null;
    }

    public void RemoveCamos()
    {
        if (CamoRow is { } row)
        {
            Edit("remove camos", source => source.Remove(row));
        }
    }

    /// <summary>Adds a camo for all pieces that wear them. It comes last, because its place decides the numbers of its colors.</summary>
    public void AddCamo()
    {
        var name = NewCamoName.Trim();
        if (!GearToml.IsName(name) || GearText.Number(NewCamoTexture, GearToml.LargestHash) is not (> 0 and var texture))
        {
            Show("A camo needs a name and the hash of its texture, such as 0x696924.");
            return;
        }
        if (Edit("add camo", source => source.Add(new CamoRow(texture, name))))
        {
            (NewCamoName, NewCamoTexture) = (string.Empty, string.Empty);
            Raise();
        }
    }

    /// <summary>Adds a color for weapon skins. It gets the next number.</summary>
    public void AddSkin()
    {
        if (GearText.Number(NewSkinTexture, GearToml.LargestHash) is not (> 0 and var texture))
        {
            Show("A weapon skin needs the hash of its texture, such as 0x0ADC00.");
            return;
        }
        // The file has the number behind the row, and then what a user calls it.
        var note = $"{_source!.SkinColors.Count + 1} {NewSkinName.ReplaceLineEndings(" ").Trim()}".Trim();
        if (Edit("add weapon skin", source => source.AddSkinColor(texture, note)))
        {
            (NewSkinName, NewSkinTexture) = (string.Empty, string.Empty);
            Raise();
        }
    }

    /// <summary>Removes the last camo. The others would change the numbers of those behind them.</summary>
    public void RemoveLastCamo() => Edit("remove camo", source => source.Camos.Count == 0 ? source : source.Remove(source.Camos[^1]));

    /// <summary>Removes the last weapon skin. The others would change the numbers of those behind them.</summary>
    public void RemoveLastSkin() =>
        Edit("remove weapon skin", source => source.SkinColors.Count == 0 ? source : source.Remove(source.SkinColors[^1]));
}

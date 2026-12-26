using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Gear;
using HavenStudio.Services.Game;

namespace HavenStudio.Editors.Gear;

public sealed partial class GearEditorViewModel
{
    private static readonly GearGender[] Genders = [GearGender.Male, GearGender.Female];

    /// <summary>Builds the list again and keeps the selection where that is possible.</summary>
    /// <param name="keepForms">Keeps what is typed into the forms, because gear.toml is still the same.</param>
    private void ShowPieces(bool keepForms = false)
    {
        if (_catalog is not { } catalog)
        {
            Raise();
            return;
        }
        Pieces = catalog.Numbers
            .Select(number => ToItem(catalog, number))
            .Where(item => (_place == null || item.Place == _place) && (!_showsOnlyNew || item.IsNew || HasCustomColors(item.Number)) &&
                           (item.Name.Contains(_filter.Trim(), StringComparison.OrdinalIgnoreCase) ||
                            item.Id.Contains(_filter.Trim(), StringComparison.OrdinalIgnoreCase)))
            .OrderBy(item => GearPlace.All.TakeWhile(place => place != item.Place).Count())
            .ThenBy(item => item.Number)
            .ToArray();
        var selected = Pieces.FirstOrDefault(item => item.Number == _selected?.Number);
        if (selected == null && keepForms && _selected != null)
        {
            // The list does not show it any more, but the user still works on it.
            selected = ToItem(catalog, _selected.Number);
        }
        selected ??= Pieces.FirstOrDefault();
        if (selected != null)
        {
            Select(selected, _selectedColor?.Number, keepForms && selected.Number == _selected?.Number);
        }
        else
        {
            Raise();
        }
    }

    private bool HasCustomColors(int piece) => _source!.ColorGroups.Any(group => group.Piece == piece);

    private GearPieceItem ToItem(GearCatalog catalog, int number)
    {
        var place = GearPlace.Of(number) ?? GearPlace.All.First(place => place.Name == "Accessory");
        var (male, female) = (catalog.GetPiece(GearGender.Male, number), catalog.GetPiece(GearGender.Female, number));
        var gender = (_gender == GearGender.Male ? male : female) != null ? _gender : male != null ? GearGender.Male : GearGender.Female;
        var piece = catalog.GetPiece(gender, number)!;
        var isNew = !_stock.GetPieces(gender).ContainsKey(number);
        // A new piece without a note is called after the one that it copies.
        var name = piece.Name.Length > 0 ? piece.Name
            : _source!.NewPieces.FirstOrDefault(placed => placed.Row.Piece == number) is { } row &&
              catalog.GetPiece(gender, row.Row.Like) is { } like ? $"New piece, like {like.Name}"
            : "No name";
        var view = _library == null ? null : new GearView(place, piece, catalog.GetColors(gender, number).FirstOrDefault()?.Color);
        return new GearPieceItem(number, name, place, isNew, view, _pictures, male != null, female != null)
        {
            Memory = GetPageBar(place.PageFile, piece.Page)
        };
    }

    private MemoryBar? GetPageBar(string? file, int number)
    {
        if (file == null || _library?.GetPage(file, number) is not { Buffer: > 0 } page)
        {
            return null;
        }
        var buffers = _library.GetBuffers(file)!;
        return GearText.Bar(
            page.MainMemory, page.Buffer,
            $"Main memory: what the game loads for this page.\n\n" +
            $"It has {buffers.Count} buffers of this size, so making them larger costs {buffers.Count} times as much. " +
            $"The size is in data.cnf of the stage that is always loaded, in the line slot_online_{file}.");
    }

    private void Select(GearPieceItem item, int? color, bool keepForms = false)
    {
        _selected = item;
        var gender = GenderOf(item.Number);
        var piece = _catalog!.GetPiece(gender, item.Number)!;
        Colors = _catalog.GetColors(gender, item.Number)
            .Select(entry => new GearColorItem(
                entry, _library == null ? null : new GearView(item.Place, piece, entry.Color), _pictures))
            .ToArray();
        _selectedColor = Colors.FirstOrDefault(entry => entry.Number == color) ?? Colors.FirstOrDefault();
        if (keepForms)
        {
            ShowPreview();
        }
        else
        {
            PieceForm = _source!.NewPieces.FirstOrDefault(placed => placed.Row.Piece == item.Number) is { } row
                ? CreatePieceForm(item.Place, row)
                : null;
            OpenColorForm();
        }
        Raise();
    }

    /// <summary>The chosen gender, or the only one that can wear the piece.</summary>
    private GearGender GenderOf(int piece) =>
        _catalog!.GetPiece(_gender, piece) != null ? _gender : Genders.First(gender => _catalog.GetPiece(gender, piece) != null);

    private int KindOf(int piece) => _catalog?.GetPiece(GenderOf(piece), piece)?.Kind ?? GearColorKind.None;

    private void OpenColorForm()
    {
        var group = _source!.ColorGroups.FirstOrDefault(group => group.Piece == _selected!.Number);
        ColorForm = _selectedColor is { IsCustom: true } color &&
                    group?.Colors.FirstOrDefault(placed => placed.Row.Color == color.Number) is { } row
            ? CreateColorForm(_selected!, row, group)
            : null;
        ShowPreview();
    }

    /// <summary>Shows what is typed into the forms, or else the selected color.</summary>
    private void ShowPreview()
    {
        if (_selected == null || _catalog == null)
        {
            Preview = null;
            return;
        }
        var gender = GenderOf(_selected.Number);
        var piece = _catalog.GetPiece(gender, _selected.Number)!;
        if (PieceForm is { IsValid: true } form)
        {
            var typed = form.ToRow();
            gender = typed[_gender] != null ? _gender : Genders.First(gender => typed[gender] != null);
            piece = _catalog.ToPiece(typed, form.Note, gender)!;
        }
        var place = GearPlace.Of(piece.Number) ?? _selected.Place;
        var color = PieceForm is { IsNew: true } ? null : _selectedColor?.Entry.Color;
        if (ColorForm is { IsValid: true } colorForm)
        {
            var row = colorForm.ToRow();
            var side = gender == GearGender.Male ? colorForm.Male : colorForm.Female;
            color = row[gender] == null ? null : GearCatalog.ToColor(piece.Number, row, side.ModelTextureHash, gender);
        }
        var view = _library == null ? null : new GearView(place, piece, color);
        if (view != Preview)
        {
            PreviewProblem = string.Empty;
            Preview = view;
        }
        PreviewText = _library?.HasModel(piece.Model, _library.GetPage(place.PageFile, piece.Page)) == false
            ? $"The game has no model 0x{piece.Model:X6}" + (place.PageFile == null ? "." : $" on page {piece.Page}.")
            : GameProblem;
        ShowMemory();
    }

    private void ShowMemory()
    {
        var bars = new List<GearRoomBar>();
        if (Preview is { } view && _library is { } library)
        {
            if (GetPageBar(view.Place.PageFile, view.Piece.Page) is { } model)
            {
                bars.Add(new GearRoomBar("Model", model));
            }
            else if (library.GetSharedModelSize(view.Piece.Model) is > 0 and var size)
            {
                bars.Add(new GearRoomBar("Model", new MemoryBar(
                    $"{GearText.Kilobytes(size)} KB, always loaded", 0, MemoryLevel.Good,
                    "This model is in the stage that is always loaded, so wearing it needs no more memory.")));
            }
            AddTextures("Model textures", view.Place.PageFile, view.Piece.Page);
            if (view.Color is { } color)
            {
                AddTextures("Color textures", view.Place.ColorFile, color.Page);
            }
        }
        Memory = bars;

        void AddTextures(string name, string? file, int number)
        {
            if (file != null && library!.GetPage(file, number) is { } page && _largestTextures.GetValueOrDefault(file) is > 0 and var largest)
            {
                bars.Add(new GearRoomBar(name, GearText.Bar(
                    page.VideoMemory, largest,
                    "Video memory: the textures of this page.\n\nThe limit is the largest page of this kind that came with the game.",
                    MemoryLevel.Caution)));
            }
        }
    }

    private void OnFormChanged()
    {
        ShowPreview();
        Raise();
    }
}

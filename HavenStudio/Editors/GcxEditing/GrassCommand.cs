using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Gcl;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.GcxEditing;

/// <summary>A box in which the game puts plants on the ground.</summary>
/// <param name="Density">How many plants are tried on a square metre.</param>
public sealed record GrassBox(Vector3 From, Vector3 To, int Density);

/// <summary>A command that covers parts of a stage with plants of one kind.</summary>
/// <param name="Model">The model that is shown from close up. Others are for the distance.</param>
/// <param name="Ground">The material of the collision that the plants grow on, or 0 for any.</param>
/// <param name="Seed">Where the random numbers start, so that the plants are always at the same places.</param>
/// <param name="Scale">The smallest and the largest size.</param>
/// <param name="MarkerBoxes">Properties whose first two markers are the corners of a box, with the density.</param>
/// <param name="PlaceList">The name of a .pdl file with the places of the plants, or 0.</param>
public sealed record GrassCommand(
    uint Model,
    uint Ground,
    uint Seed,
    Vector2 Scale,
    IReadOnlyList<GrassBox> Boxes,
    IReadOnlyList<(uint Property, int Density)> MarkerBoxes,
    uint PlaceList)
{
    /// <summary>NewGrassMng_03, and a simpler one that is used for grass far away and small plants.</summary>
    private static readonly uint[] Kinds = [0x1E20BF, 0x0550FE];

    /// <summary>What the game takes for a command without the option.</summary>
    private const uint UsualSeed = 123456789;
    private const int NumbersOfBox = 8;
    private const int ValuesOfMarkerBox = 3;

    private static readonly uint GroundOption = GclNames.Hash("z");
    private static readonly uint SeedOption = GclNames.Hash("randam");
    private static readonly uint ScaleOption = GclNames.Hash("scale");
    private static readonly uint BoxOption = GclNames.Hash("pos");
    private static readonly uint MarkerBoxOption = GclNames.Hash("bound_prop");
    private static readonly uint PlaceListOption = GclNames.Hash("pdl");

    public static uint ModelOption { get; } = GclNames.Hash("mdl");

    public static bool IsGrass(ScriptCommand command) => Kinds.Contains(command.Kind);

    /// <returns>Null when the command names no model.</returns>
    public static GrassCommand? Parse(ScriptCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.ReadNames(ModelOption).FirstOrDefault() is not (not 0 and var model))
        {
            return null;
        }
        var scale = command.ReadNumbers(ScaleOption, 2) ?? [100, 100];
        // The last number of a box is the size of the parts that the game draws it in. It does not use it any more.
        var boxes = (command.ReadNumbers(BoxOption, NumbersOfBox) ?? [])
            .Chunk(NumbersOfBox)
            .Where(numbers => numbers.Length == NumbersOfBox)
            .Select(numbers => new GrassBox(
                new Vector3(numbers[0], numbers[1], numbers[2]),
                new Vector3(numbers[3], numbers[4], numbers[5]),
                (int)numbers[6]));
        var markerBoxes = command.Read(MarkerBoxOption)
            .Chunk(ValuesOfMarkerBox)
            .Where(values => values.Length == ValuesOfMarkerBox)
            .Select(values => (ScriptWalker.GetHash(values[0]), (int)values[1].Value));
        return new GrassCommand(
            model,
            command.ReadNames(GroundOption).FirstOrDefault(),
            command.ReadNumbers(SeedOption, 1) is { } seed ? (uint)(int)seed[0] : UsualSeed,
            new Vector2(scale[0], scale[1]) / 100,
            boxes.ToArray(),
            markerBoxes.ToArray(),
            command.ReadNames(PlaceListOption).FirstOrDefault());
    }
}

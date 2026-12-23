using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>
/// Puts the plants of a grass command where the game puts them. The game draws the places, turns and sizes from random
/// numbers when a stage starts, and always begins with the same one.
/// </summary>
public sealed class GrassPlanter
{
    private const uint RandomFactor = 0x5D588B65;
    private const float SquareMetre = 1_000_000;

    /// <summary>The angles of the game have 65536 parts for a full turn. Plants lean a little to one side.</summary>
    private const float Turn = MathF.Tau / 65536;
    private const int MostLean = 4000;
    private const int MostTurn = 32000;

    private const int GroupsOfPlaceList = 16;
    private const int PlaceSize = 16;

    private readonly GrassCommand _command;
    private uint _random;

    private GrassPlanter(GrassCommand command) => (_command, _random) = (command, command.Seed);

    /// <param name="placeList">The .pdl file of the command, or null.</param>
    /// <returns>The plants of every box, or of every group of the file.</returns>
    public static IReadOnlyList<IReadOnlyList<Matrix4>> Plant(
        GrassCommand command,
        GrassGround? ground,
        IEnumerable<GeoEffect> effects,
        byte[]? placeList)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(effects);
        var planter = new GrassPlanter(command);
        var groups = new List<IReadOnlyList<Matrix4>>();
        if (ground != null)
        {
            groups.AddRange(FindMarkerBoxes(command, effects).Concat(command.Boxes)
                .Select(box => planter.PlantBox(box, ground)));
        }
        if (placeList != null)
        {
            groups.AddRange(ReadPlaces(placeList).Select(planter.PlantAt));
        }
        return groups.Where(group => group.Count > 0).ToArray();
    }

    private static IEnumerable<GrassBox> FindMarkerBoxes(GrassCommand command, IEnumerable<GeoEffect> effects)
    {
        foreach (var (property, density) in command.MarkerBoxes)
        {
            if (TreeTraversal.Flatten(effects, effect => effect.Children)
                    .FirstOrDefault(effect => (uint)effect.Name == property && effect.Children.Count >= 2) is { } corners)
            {
                yield return new GrassBox(PositionOf(corners.Children[0]), PositionOf(corners.Children[1]), density);
            }
        }

        static Vector3 PositionOf(GeoEffect marker) => new(marker.X, marker.Y, marker.Z);
    }

    private Matrix4[] PlantBox(GrassBox box, GrassGround ground)
    {
        var min = Vector3.ComponentMin(box.From, box.To);
        var max = Vector3.ComponentMax(box.From, box.To);
        var size = max - min;
        var (width, depth) = ((uint)size.X, (uint)size.Z);
        if (width == 0 || depth == 0)
        {
            return [];
        }
        var places = new List<Vector3>();
        // Where the ground is of another kind, or outside of the box, nothing grows.
        for (var left = Math.Max(1, (int)(size.X * size.Z * box.Density / SquareMetre)); left > 0; left--)
        {
            var x = min.X + NextRandom() % width;
            var z = min.Z + NextRandom() % depth;
            if (ground.FindHeight(x, z, min.Y, max.Y, _command.Ground) is { } height)
            {
                places.Add(new Vector3(x, height, z));
            }
        }
        return PlantAt(places);
    }

    private Matrix4[] PlantAt(IEnumerable<Vector3> places) => places.Select(place =>
    {
        var lean = NextAngle(MostLean);
        var turn = NextAngle(MostTurn);
        var scale = _command.Scale.X + (_command.Scale.Y - _command.Scale.X) * (NextRandom() / (float)uint.MaxValue);
        return Matrix4.CreateScale(scale) *
            new Matrix4(EulerRotation.ToMatrix(new Vector3(lean, turn, 0))) *
            Matrix4.CreateTranslation(place);
    }).ToArray();

    private uint NextRandom() => _random = unchecked(_random * RandomFactor + 1);

    private float NextAngle(int most) => (((NextRandom() >> 16) * (uint)(2 * most + 1) >> 16) - most) * Turn;

    /// <summary>
    /// The file has the number of places in each of up to 16 groups, and then all places. It is big-endian in the Arcade
    /// version too, unlike the other files there.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is shorter than its numbers say.</exception>
    private static IReadOnlyList<Vector3[]> ReadPlaces(byte[] data)
    {
        using var reader = new EndianBinaryReader(new MemoryStream(data), Endianness.Big);
        if (data.Length < GroupsOfPlaceList * sizeof(int))
        {
            throw new InvalidDataException("The list of plants is too short.");
        }
        var counts = Enumerable.Range(0, GroupsOfPlaceList).Select(_ => reader.ReadInt32()).ToArray();
        if (counts.Any(count => count < 0) ||
            counts.Sum(count => (long)count) * PlaceSize > data.Length - GroupsOfPlaceList * sizeof(int))
        {
            throw new InvalidDataException("The list of plants has fewer places than it says.");
        }
        return counts.Select(count => Enumerable.Range(0, count).Select(_ =>
        {
            var place = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            reader.ReadSingle();
            return place;
        }).ToArray()).ToArray();
    }
}

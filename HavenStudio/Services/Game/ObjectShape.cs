using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Geo;
using OpenTK.Mathematics;

namespace HavenStudio.Services.Game;

/// <summary>
/// Finds the part of the static collision that was made for an object. Stages have nothing that connects the two, but
/// such a part lies completely in the space of its object, and it is the same around other copies of the model.
/// </summary>
public static class ObjectShape
{
    /// <summary>The shapes were placed by hand, and those of cars are a little larger than the car.</summary>
    private const float SideTolerance = 150;

    /// <summary>Above edges that players cannot step over is a wall of two metres.</summary>
    private const float WallAbove = 2300;

    /// <summary>Where the ground is uneven, walls start this far under the object.</summary>
    private const float WallBelow = 1000;

    /// <summary>What is not higher than this is the ground under the object.</summary>
    private const float GroundHeight = 120;

    /// <summary>Only this much of an object is in the way of a player.</summary>
    private const float PlayerHeight = 2000;

    /// <summary>The part of an object's sides that has to be covered. Less is there by chance, such as a wire.</summary>
    private const float SmallestCover = 0.15f;

    /// <summary>
    /// What only one copy has is left out, but only if at least this much of the shape remains. Copies that were changed
    /// a little by hand would lose their walls otherwise.
    /// </summary>
    private const float CommonPart = 0.7f;

    /// <summary>Walls that start higher than this are not in the way, and neither are those that are less high.</summary>
    private const float StepHeight = 500;

    /// <summary>A floor this far above an object belongs to another one that stands on it.</summary>
    private const float FloorAbove = 500;

    /// <summary>Corners that are this close together count as the same one.</summary>
    private const float SameCorner = 60;

    /// <summary>How many corners two shapes have in common when they were copied from each other.</summary>
    private const float SameShape = 0.5f;

    /// <summary>What the stage has for an object, in the space of the object. Null when it has nothing.</summary>
    /// <param name="polygons">Static collision around the object, or more.</param>
    /// <param name="turn">The rotation of the object.</param>
    public static GeoShape? Find(
        IEnumerable<GeoShapePolygon> polygons, ObjectSpace space, Matrix3 turn, Vector3 position)
    {
        ArgumentNullException.ThrowIfNull(polygons);
        ArgumentNullException.ThrowIfNull(space);
        var low = space.Minimum - new Vector3(SideTolerance, WallBelow, SideTolerance);
        var high = space.Maximum + new Vector3(SideTolerance, WallAbove, SideTolerance);
        var found = new GeoShape(polygons.ToArray())
            .TakeFrom(turn, position)
            .Polygons
            .Where(polygon => polygon.Corners.All(corner =>
                    corner.X > low.X && corner.Y > low.Y && corner.Z > low.Z &&
                    corner.X < high.X && corner.Y < high.Y && corner.Z < high.Z) &&
                polygon.Corners.Max(corner => corner.Y) > space.Minimum.Y + GroundHeight)
            .Select(polygon => ShortenWall(polygon, space.Minimum.Y - SideTolerance))
            .Where(polygon => polygon.IsSolid)
            .ToArray();
        var stopsPlayers = !space.StopsPlayers && GetCover(found.Where(polygon => polygon.StopsPlayers), space) > SmallestCover;
        var stopsBullets = !space.StopsBullets && GetCover(found.Where(polygon => polygon.StopsBullets), space) > SmallestCover;
        var shape = found
            .Where(polygon => stopsPlayers && polygon.StopsPlayers || stopsBullets && polygon.StopsBullets)
            .ToArray();
        return shape.Length > 0 ? new GeoShape(shape) : null;
    }

    /// <summary>
    /// The shape that most copies of a model have. Null when they have nothing in common, because the collision that is
    /// there then belongs to something else.
    /// </summary>
    /// <param name="space">The space of the model, with what its own collision mesh does.</param>
    public static (GeoShape Shape, int Alike)? Choose(IReadOnlyList<GeoShape> copies, ObjectSpace space)
    {
        ArgumentNullException.ThrowIfNull(copies);
        ArgumentNullException.ThrowIfNull(space);
        copies = copies.Select(copy => RemoveUseless(copy, space)).OfType<GeoShape>().ToArray();
        var corners = copies.Select(copy => new CornerSet(copy.Polygons.SelectMany(polygon => polygon.Corners))).ToArray();
        var best = copies
            .Select((copy, index) => (
                Copy: copy,
                Alike: corners.Where((other, place) => place != index &&
                    corners[index].GetShareIn(other) >= SameShape && other.GetShareIn(corners[index]) >= SameShape).ToArray()))
            .OrderByDescending(found => found.Alike.Length)
            .ThenByDescending(found => found.Copy.StopsPlayers)
            .FirstOrDefault();
        if (best.Copy == null)
        {
            return null;
        }
        if (best.Alike.Length == 0)
        {
            // Its own mesh leaves the players to the stage, and the stage has walls all around it.
            return space is { StopsBullets: true, StopsPlayers: false } && IsAround(best.Copy, space) ? (best.Copy, 1) : null;
        }
        var common = best.Copy.Polygons
            .Where(polygon => best.Alike.Count(other => polygon.Corners.All(other.Contains)) * 2 >= best.Alike.Length)
            .ToArray();
        return (
            common.Sum(polygon => polygon.Area) >= CommonPart * best.Copy.Polygons.Sum(polygon => polygon.Area)
                ? new GeoShape(common)
                : best.Copy,
            best.Alike.Length + 1);
    }

    /// <summary>Whether players run into the shape from all sides.</summary>
    public static bool IsAround(GeoShape shape, ObjectSpace space)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(space);
        return CountSides(shape, space) == 4;
    }

    /// <summary>
    /// Leaves out what cannot stop players although it is made for them, such as the snow around a tree. The walls of
    /// stacked boxes are made for all of them together, so they are of no use for a single one.
    /// </summary>
    private static GeoShape? RemoveUseless(GeoShape shape, ObjectSpace space)
    {
        var isStack = shape.Polygons.Any(polygon => polygon.StopsPlayers && IsLevel(polygon) &&
            polygon.Corners.Min(corner => corner.Y) > space.Maximum.Y + FloorAbove);
        if (!isStack && CountSides(shape, space) >= 2)
        {
            return shape;
        }
        var others = shape.Polygons.Where(polygon => !polygon.StopsPlayers).ToArray();
        return others.Length > 0 ? new GeoShape(others) : null;
    }

    /// <summary>
    /// From how many of the four directions a player runs into the walls. Walls only count together with those on the
    /// opposite side.
    /// </summary>
    private static int CountSides(GeoShape shape, ObjectSpace space)
    {
        var sides = new HashSet<Vector2i>();
        foreach (var polygon in shape.Polygons.Where(polygon => polygon.StopsPlayers && !IsLevel(polygon)))
        {
            var low = polygon.Corners.Min(corner => corner.Y);
            if (low < space.Minimum.Y + StepHeight && polygon.Corners.Max(corner => corner.Y) > low + StepHeight)
            {
                var normal = polygon.Normal;
                sides.Add(MathF.Abs(normal.X) > MathF.Abs(normal.Z)
                    ? new Vector2i(MathF.Sign(normal.X), 0)
                    : new Vector2i(0, MathF.Sign(normal.Z)));
            }
        }
        return sides.Count(side => sides.Contains(-side));
    }

    private static bool IsLevel(GeoShapePolygon polygon) => MathF.Abs(polygon.Normal.Y) > 0.7f;

    /// <summary>What a wall has under the ground could be in the way of players on a floor below.</summary>
    private static GeoShapePolygon ShortenWall(GeoShapePolygon polygon, float bottom) =>
        MathF.Abs(polygon.Normal.Y) < 0.01f
            ? polygon with
            {
                Corners = polygon.Corners.Select(corner => corner with { Y = MathF.Max(corner.Y, bottom) }).ToArray()
            }
            : polygon;

    /// <summary>The area of polygons as a part of the four sides of the object.</summary>
    private static float GetCover(IEnumerable<GeoShapePolygon> polygons, ObjectSpace space) =>
        polygons.Sum(polygon => polygon.Area) /
        MathF.Max(1, 2 * (space.Size.X + space.Size.Z) * MathF.Min(space.Size.Y, PlayerHeight));

    private sealed class CornerSet
    {
        private readonly HashSet<Vector3i> _cells = [];
        private readonly Vector3[] _corners;

        public CornerSet(IEnumerable<Vector3> corners)
        {
            _corners = corners.Distinct().ToArray();
            _cells.UnionWith(_corners.Select(corner => GetCell(corner)));
        }

        public float GetShareIn(CornerSet other) =>
            _corners.Length == 0 ? 0 : (float)_corners.Count(other.Contains) / _corners.Length;

        public bool Contains(Vector3 corner)
        {
            var first = GetCell(corner - new Vector3(SameCorner / 2));
            for (var number = 0; number < 8; number++)
            {
                if (_cells.Contains(first + new Vector3i(number & 1, number >> 1 & 1, number >> 2)))
                {
                    return true;
                }
            }
            return false;
        }

        private static Vector3i GetCell(Vector3 corner) => new(
            (int)MathF.Floor(corner.X / SameCorner),
            (int)MathF.Floor(corner.Y / SameCorner),
            (int)MathF.Floor(corner.Z / SameCorner));
    }
}

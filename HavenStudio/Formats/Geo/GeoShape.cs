using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace HavenStudio.Formats.Geo;

/// <summary>A surface of the collision.</summary>
/// <param name="Corners">Three or four. They run counterclockwise when seen from the side that stops things.</param>
public sealed record GeoShapePolygon(IReadOnlyList<Vector3> Corners, ulong Attribute, GeoSurface Surface)
{
    public bool StopsPlayers => (Attribute & (GeoCollisionAttributes.Player | GeoCollisionAttributes.Enemy)) != 0;
    public bool StopsBullets => (Attribute & GeoCollisionAttributes.Bullet) != 0;

    /// <summary>In square millimetres. Half of what the diagonals of a quad span, or two sides of a triangle.</summary>
    public float Area => Across.Length / 2;

    /// <summary>False for what a GEOM cannot store, such as the top of an object without depth.</summary>
    public bool IsSolid => Area > 1;

    /// <summary>The side that stops things.</summary>
    public Vector3 Normal => Across.Normalized();

    internal Vector3 Middle => Corners.Aggregate((sum, corner) => sum + corner) / Corners.Count;

    private Vector3 Across => Vector3.Cross(Corners[2] - Corners[0], Corners[^1] - Corners[1]);
}

/// <summary>
/// The part of the static collision that belongs to one object. The game keeps it with the ground and not with the
/// object, so it has to be there for every copy of the object.
/// </summary>
public sealed record GeoShape(IReadOnlyList<GeoShapePolygon> Polygons)
{
    public bool StopsPlayers => Polygons.Any(polygon => polygon.StopsPlayers);
    public bool StopsBullets => Polygons.Any(polygon => polygon.StopsBullets);

    /// <summary>Whether two shapes have the same surfaces. What a GEOM stores is a little inexact.</summary>
    public bool IsSame(GeoShape other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Polygons.Count == other.Polygons.Count && Polygons.All(polygon => other.Polygons.Any(candidate =>
            candidate.Attribute == polygon.Attribute &&
            (candidate.Middle - polygon.Middle).LengthSquared < 1 &&
            Vector3.Dot(candidate.Normal, polygon.Normal) > 0.9f &&
            MathF.Abs(candidate.Area - polygon.Area) <= 1 + polygon.Area / 100));
    }

    /// <summary>From the space of an object to that of the stage.</summary>
    public GeoShape Place(Matrix3 turn, Vector3 position) => Move(corner => corner * turn + position);

    /// <summary>From the space of the stage to that of an object which stands there.</summary>
    public GeoShape TakeFrom(Matrix3 turn, Vector3 position)
    {
        var back = Matrix3.Transpose(turn);
        return Move(corner => (corner - position) * back);
    }

    private GeoShape Move(Func<Vector3, Vector3> move) => new(Polygons
        .Select(polygon => polygon with { Corners = polygon.Corners.Select(move).ToArray() })
        .ToArray());
}

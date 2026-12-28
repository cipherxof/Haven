using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Geo;
using OpenTK.Mathematics;
using Flags = HavenStudio.Formats.Geo.GeoCollisionAttributes;

namespace HavenStudio.Services.Game;

/// <summary>
/// Makes a shape for an object that has none in the game. It only stops what the collision mesh of the object lets
/// through.
/// </summary>
public static class ShapeMaker
{
    /// <summary>What the shapes in the stages of the game have at the sides of cars and boxes.</summary>
    private const ulong PlayerWall = Flags.Player | Flags.Enemy | Flags.Ik | Flags.StopEye | Flags.AttackGuard |
        Flags.Unknown27 | Flags.Unknown33;

    /// <summary>What they have on top.</summary>
    private const ulong PlayerFloor = Flags.Floor | Flags.Player | Flags.Enemy | Flags.Ik | Flags.NoBehind |
        Flags.Unknown27 | Flags.Unknown33;

    /// <summary>What they have where bullets hit something.</summary>
    private const ulong Bullets = Flags.TypeRecoil | Flags.Bullet | Flags.Missile | Flags.Bomb | Flags.Blood | Flags.Ik |
        Flags.Camera | Flags.BulletMark | Flags.Unknown32;

    /// <summary>Steeper surfaces are walls.</summary>
    private const float FloorSlope = 0.7f;

    /// <summary>
    /// The largest shape in the stages of the game has about this many surfaces. A copy of a finer mesh would cost too
    /// much, and players would get stuck on its details.
    /// </summary>
    private const int MaximumPolygons = 200;

    /// <summary>A box around the object. It is open at the bottom, where the ground is.</summary>
    public static GeoShape MakeBox(ObjectSpace space)
    {
        var (low, high) = (space.Minimum, space.Maximum);
        Vector3[][] sides =
        [
            [new(low.X, high.Y, high.Z), new(high.X, high.Y, high.Z), new(high.X, high.Y, low.Z), new(low.X, high.Y, low.Z)],
            [new(low.X, low.Y, high.Z), new(high.X, low.Y, high.Z), new(high.X, high.Y, high.Z), new(low.X, high.Y, high.Z)],
            [new(high.X, low.Y, high.Z), new(high.X, low.Y, low.Z), new(high.X, high.Y, low.Z), new(high.X, high.Y, high.Z)],
            [new(high.X, low.Y, low.Z), new(low.X, low.Y, low.Z), new(low.X, high.Y, low.Z), new(high.X, high.Y, low.Z)],
            [new(low.X, low.Y, low.Z), new(low.X, low.Y, high.Z), new(low.X, high.Y, high.Z), new(low.X, high.Y, low.Z)]
        ];
        return Make(
            sides.Select(corners => new GeoShapePolygon(corners, 0, GeoSurface.Default)).Where(side => side.IsSolid), space);
    }

    /// <summary>The surfaces of the object's own mesh, for what it lets through. Null when it has none or too many.</summary>
    public static GeoShape? CopyMesh(IReadOnlyList<GeoShapePolygon> mesh, ObjectSpace space)
    {
        // From below, nothing gets to an object that stands on the ground.
        var outside = mesh.Where(polygon => polygon.IsSolid && polygon.Normal.Y > -FloorSlope).ToArray();
        return outside.Length is 0 or > MaximumPolygons || space is { StopsPlayers: true, StopsBullets: true }
            ? null
            : Make(outside, space);
    }

    private static GeoShape Make(IEnumerable<GeoShapePolygon> surfaces, ObjectSpace space) => new(surfaces
        .SelectMany(surface => new ulong?[]
            {
                space.StopsPlayers ? null : surface.Normal.Y > FloorSlope ? PlayerFloor : PlayerWall,
                space.StopsBullets ? null : Bullets
            }
            .OfType<ulong>()
            .Select(attribute => surface with { Attribute = attribute }))
        .ToArray());
}

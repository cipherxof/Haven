using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Geo;
using HavenStudio.Navigation;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.MapCheck;

/// <summary>What players stand on and bump into: the ground, and the meshes of the objects on it.</summary>
public sealed class PlayerCollision
{
    /// <summary>Some markers of the game are this far below the ground, and players still start on top of it.</summary>
    private const float KneeHeight = 600;

    /// <summary>A player stands on more than a point, for example over a gap between two parts of the ground.</summary>
    private const float FootSize = 100;

    /// <summary>The space that can keep a player in. It is smaller than the smallest rooms of the game.</summary>
    private const float SmallestRoom = 3000;
    private const float LowestRoom = 2500;
    private const int Directions = 32;

    private static readonly Vector3[] Feet =
    [
        Vector3.Zero,
        new(FootSize, 0, 0), new(-FootSize, 0, 0),
        new(0, 0, FootSize), new(0, 0, -FootSize)
    ];

    /// <summary>A box or a car keeps a player in at these heights. Elsewhere it is possible to crawl or to climb.</summary>
    private static readonly float[] WallHeights = [500, 1000];

    private readonly Triangle[] _triangles;

    public PlayerCollision(IEnumerable<NavTriangle> triangles)
    {
        _triangles = triangles
            .Where(triangle => (triangle.Attribute & GeoCollisionAttributes.Player) != 0)
            .Select(triangle => new Triangle(
                new Vector3(triangle.X0, triangle.Y0, triangle.Z0),
                new Vector3(triangle.X1, triangle.Y1, triangle.Z1),
                new Vector3(triangle.X2, triangle.Y2, triangle.Z2)))
            .ToArray();
    }

    public bool IsEmpty => _triangles.Length == 0;

    /// <summary>Puts the meshes of the objects where the objects are.</summary>
    public static PlayerCollision Create(GeomFile geometry, IEnumerable<ObjectCopy> objects)
    {
        var meshes = geometry.GeomRefs
            .DistinctBy(reference => reference.Hash)
            .ToDictionary(
                reference => reference.Hash,
                reference => new Lazy<NavTriangle[]>(() =>
                    NavigationSource.Extract(geometry, geometry.GeomRefBlocks[reference])));
        // The list of all blocks has those of the meshes, too, but they are nowhere without an object.
        var ground = geometry.GeomBlocks.Except(geometry.GeomRefBlocks.Values.SelectMany(blocks => blocks));
        return new PlayerCollision(NavigationSource.Extract(geometry, ground).Concat(objects
            .Where(placed => placed is { Position: not null, Collision: { } hash } && meshes.ContainsKey(hash))
            .SelectMany(placed =>
            {
                var turn = EulerRotation.ToMatrix(placed.Rotation ?? Vector3.Zero);
                var place = placed.Position!.Value;
                return meshes[placed.Collision!.Value].Value.Select(triangle => Move(triangle, turn, place));
            })));
    }

    /// <summary>The height of the ground that a player lands on.</summary>
    public float? FindFloor(Vector3 position)
    {
        var near = FindNear(position, FootSize);
        foreach (var foot in Feet)
        {
            var knee = position + foot + Vector3.UnitY * KneeHeight;
            if (Hit(near, knee, -Vector3.UnitY) is { } distance)
            {
                return knee.Y - distance;
            }
        }
        return null;
    }

    /// <summary>Whether something is all around a player who stands here, and above him, too.</summary>
    public bool IsClosedIn(Vector3 position, float floor)
    {
        var near = FindNear(position, SmallestRoom);
        var ground = new Vector3(position.X, floor, position.Z);
        return Hit(near, ground + Vector3.UnitY * FootSize, Vector3.UnitY) + FootSize <= LowestRoom &&
               WallHeights.All(height => Enumerable.Range(0, Directions).All(direction =>
               {
                   // A little beside the axes, where many walls of the game have an edge.
                   var (sin, cos) = MathF.SinCos(MathF.Tau * (direction + 0.3f) / Directions);
                   return Hit(near, ground + Vector3.UnitY * height, new Vector3(cos, 0, sin)) <= SmallestRoom;
               }));
    }

    private Triangle[] FindNear(Vector3 position, float distance) => Array.FindAll(_triangles, triangle =>
        triangle.Max.X >= position.X - distance && triangle.Min.X <= position.X + distance &&
        triangle.Max.Z >= position.Z - distance && triangle.Min.Z <= position.Z + distance);

    /// <returns>The distance to the nearest triangle in a direction. Null when there is none.</returns>
    private static float? Hit(Triangle[] triangles, Vector3 origin, Vector3 direction)
    {
        float? nearest = null;
        foreach (var triangle in triangles)
        {
            if (SelectionRaycaster.RayIntersectsTriangle(origin, direction, triangle.A, triangle.B, triangle.C, out var distance) &&
                (nearest == null || distance < nearest))
            {
                nearest = distance;
            }
        }
        return nearest;
    }

    private static NavTriangle Move(NavTriangle triangle, Matrix3 turn, Vector3 place)
    {
        var a = new Vector3(triangle.X0, triangle.Y0, triangle.Z0) * turn + place;
        var b = new Vector3(triangle.X1, triangle.Y1, triangle.Z1) * turn + place;
        var c = new Vector3(triangle.X2, triangle.Y2, triangle.Z2) * turn + place;
        return new NavTriangle(a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z, triangle.Attribute);
    }

    private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C)
    {
        public Vector3 Min { get; } = Vector3.ComponentMin(A, Vector3.ComponentMin(B, C));
        public Vector3 Max { get; } = Vector3.ComponentMax(A, Vector3.ComponentMax(B, C));
    }
}

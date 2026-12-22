using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Geo;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>A kind of collision that has its own colour in the viewport.</summary>
/// <param name="Mask">A surface with any of these flags is of this kind, if no earlier kind claims it.</param>
public sealed record CollisionCategory(string Name, ulong Mask, Vector3 Color)
{
    /// <summary>Surfaces with none of the flags below.</summary>
    public static readonly CollisionCategory Other = new("Other", 0, new(0.62f, 0.64f, 0.68f));

    /// <summary>
    /// The kinds in the order in which they claim a surface. A surface has many flags at once, so those that set few
    /// surfaces apart come first. Camera, for one, is set on almost everything that stops bullets.
    /// </summary>
    public static readonly IReadOnlyList<CollisionCategory> All =
    [
        new("Water", GeoCollisionAttributes.Water, new(0.10f, 0.85f, 0.95f)),
        new("Stairway", GeoCollisionAttributes.Stairway, new(1.00f, 0.85f, 0.15f)),
        new("Cliff", GeoCollisionAttributes.Cliff, new(1.00f, 0.40f, 0.15f)),
        new("Don't fall", GeoCollisionAttributes.DontFall, new(1.00f, 0.45f, 0.75f)),
        new("Rail", GeoCollisionAttributes.Rail, new(1.00f, 0.62f, 0.10f)),
        new("Lean", GeoCollisionAttributes.Lean, new(0.72f, 0.92f, 0.10f)),
        new("Height limit", GeoCollisionAttributes.HeightLimit, new(0.90f, 0.20f, 0.90f)),
        new("Behind through", GeoCollisionAttributes.BehindThrough, new(0.05f, 0.55f, 0.50f)),
        new("Attack guard", GeoCollisionAttributes.AttackGuard, new(0.85f, 0.20f, 0.22f)),
        new("Floor", GeoCollisionAttributes.Floor, new(0.25f, 0.75f, 0.35f)),
        new("Player / enemy", GeoCollisionAttributes.Player | GeoCollisionAttributes.Enemy, new(0.25f, 0.50f, 1.00f)),
        new("Type through", GeoCollisionAttributes.TypeThrough, new(0.62f, 0.90f, 0.82f)),
        new(
            "Bullet / missile",
            GeoCollisionAttributes.Bullet | GeoCollisionAttributes.Missile | GeoCollisionAttributes.Bomb,
            new(0.66f, 0.58f, 0.46f)),
        new("Camera only", GeoCollisionAttributes.Camera, new(0.55f, 0.36f, 0.90f)),
        Other
    ];

    public static CollisionCategory Of(ulong attributes) =>
        All.FirstOrDefault(category => (attributes & category.Mask) != 0) ?? Other;
}

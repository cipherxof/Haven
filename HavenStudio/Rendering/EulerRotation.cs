using System;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>Turns objects whose rotation is stored as angles around X, then Y, then Z, in radians.</summary>
public static class EulerRotation
{
    private const float Tolerance = 0.0001f;
    private const float QuarterTurn = 0.9999999f;

    /// <summary>Turns further around an axis of the world. The result stays as close to the old angles as possible.</summary>
    public static Vector3 Turn(Vector3 rotation, Vector3 axis, float angle)
    {
        var turned = ToMatrix(rotation) * Matrix3.CreateFromAxisAngle(axis, angle);
        // Often only one angle changes. Calculating all of them could also give others for the same rotation.
        var simple = rotation + axis * angle;
        if (IsSame(ToMatrix(simple), turned))
        {
            return Wrap(simple);
        }

        var (first, second) = ToAngles(turned, rotation.X);
        return Wrap(Difference(first, rotation) <= Difference(second, rotation) ? first : second);
    }

    /// <summary>The rotation that <see cref="Avalonia3DControl.Core.Models.Model3D.GetModelMatrix"/> has.</summary>
    public static Matrix3 ToMatrix(Vector3 rotation) =>
        Matrix3.CreateRotationX(rotation.X) * Matrix3.CreateRotationY(rotation.Y) * Matrix3.CreateRotationZ(rotation.Z);

    public static Vector3 FromMatrix(Matrix3 matrix) => ToAngles(matrix, 0).First;

    /// <summary>Every rotation has two sets of angles.</summary>
    /// <param name="fixedX">Used when Y is a quarter turn, because X and Z then turn around the same axis.</param>
    private static (Vector3 First, Vector3 Second) ToAngles(Matrix3 matrix, float fixedX)
    {
        var y = MathF.Asin(Math.Clamp(-matrix.M13, -1, 1));
        if (MathF.Abs(matrix.M13) >= QuarterTurn)
        {
            var rest = Matrix3.CreateRotationX(-fixedX) * matrix;
            var angles = new Vector3(fixedX, y, MathF.Atan2(-rest.M21, rest.M22));
            return (angles, angles);
        }
        var x = MathF.Atan2(matrix.M23, matrix.M33);
        var z = MathF.Atan2(matrix.M12, matrix.M11);
        return (new(x, y, z), new(x + MathF.PI, MathF.PI - y, z + MathF.PI));
    }

    private static bool IsSame(Matrix3 left, Matrix3 right) =>
        (left.Row0 - right.Row0).LengthFast + (left.Row1 - right.Row1).LengthFast + (left.Row2 - right.Row2).LengthFast < Tolerance;

    private static float Difference(Vector3 left, Vector3 right)
    {
        var difference = Wrap(left - right);
        return MathF.Abs(difference.X) + MathF.Abs(difference.Y) + MathF.Abs(difference.Z);
    }

    private static Vector3 Wrap(Vector3 angles) => new(Wrap(angles.X), Wrap(angles.Y), Wrap(angles.Z));

    /// <summary>The same angle between minus and plus half a turn.</summary>
    private static float Wrap(float angle) => MathF.IEEERemainder(angle, MathF.Tau);
}

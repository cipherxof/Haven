using System;
using System.Collections.Generic;
using Avalonia3DControl.Core.Cameras;
using OpenTK.Mathematics;

namespace Avalonia3DControl.Rendering
{
    /// <summary>The box around everything that one part of the shadow map shows, seen from the sun.</summary>
    /// <param name="Matrix">From the world to -1..1.</param>
    /// <param name="TexelSize">The size of a texel in the world.</param>
    public sealed record StageShadowFit(Matrix4 Matrix, float TexelSize)
    {
        /// <summary>The sphere around what the camera sees between two distances.</summary>
        public static (Vector3 Center, float Radius) GetViewSphere(Camera camera, float near, float far)
        {
            ArgumentNullException.ThrowIfNull(camera);
            var forward = Vector3.Normalize(camera.Target - camera.Position);
            var tangent = MathF.Tan(camera.FieldOfView * 0.5f);
            var corner = tangent * tangent * (1 + camera.AspectRatio * camera.AspectRatio);
            var center = MathF.Min(far, (near + far) * 0.5f * (1 + corner));
            var radius = MathF.Sqrt((far - center) * (far - center) + far * far * corner);
            return (camera.Position + forward * center, radius);
        }

        /// <param name="casters">The boxes of everything that can throw a shadow.</param>
        public static StageShadowFit Create(
            Vector3 center,
            float radius,
            Vector3 sunDirection,
            int size,
            IReadOnlyList<(Vector3 Min, Vector3 Max)> casters)
        {
            ArgumentNullException.ThrowIfNull(casters);
            var direction = Vector3.Normalize(sunDirection);
            var up = MathF.Abs(direction.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
            var view = Matrix4.LookAt(Vector3.Zero, direction, up);
            var texel = radius * 2 / size;

            // The map moves in whole texels, otherwise the edges of shadows would crawl with the camera.
            var middle = Vector3.TransformPosition(center, view);
            middle.X = MathF.Floor(middle.X / texel) * texel;
            middle.Y = MathF.Floor(middle.Y / texel) * texel;

            // A caster can be far outside the picture, between it and the sun.
            var nearest = middle.Z + radius;
            foreach (var box in casters)
            {
                var (min, max) = Transform(box.Min, box.Max, view);
                if (max.X >= middle.X - radius && min.X <= middle.X + radius &&
                    max.Y >= middle.Y - radius && min.Y <= middle.Y + radius)
                {
                    nearest = MathF.Max(nearest, max.Z);
                }
            }
            var projection = Matrix4.CreateOrthographicOffCenter(
                middle.X - radius,
                middle.X + radius,
                middle.Y - radius,
                middle.Y + radius,
                -nearest - texel,
                -(middle.Z - radius));
            return new StageShadowFit(view * projection, texel);
        }

        /// <summary>The box around a box after it was turned.</summary>
        internal static (Vector3 Min, Vector3 Max) Transform(Vector3 min, Vector3 max, Matrix4 matrix)
        {
            var center = Vector3.TransformPosition((min + max) * 0.5f, matrix);
            var half = (max - min) * 0.5f;
            var size = new Vector3(
                MathF.Abs(matrix.M11) * half.X + MathF.Abs(matrix.M21) * half.Y + MathF.Abs(matrix.M31) * half.Z,
                MathF.Abs(matrix.M12) * half.X + MathF.Abs(matrix.M22) * half.Y + MathF.Abs(matrix.M32) * half.Z,
                MathF.Abs(matrix.M13) * half.X + MathF.Abs(matrix.M23) * half.Y + MathF.Abs(matrix.M33) * half.Z);
            return (center - size, center + size);
        }
    }
}

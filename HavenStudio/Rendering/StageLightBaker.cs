using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Lit;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>
/// Puts the lights of an lt3 file into the vertices of a mesh, as the game does when it loads a stage. Every light
/// that reaches a vertex counts. The result is an ambient color, and the light that comes from three directions around
/// the normal, from which the shader makes the light on every pixel of the normal map.
/// </summary>
public static class StageLightBaker
{
    private static readonly LitColor DefaultAmbient = new(128, 128, 128, 0);

    public sealed record Input(StageMesh Mesh, Matrix4 Transform, StageModelLight Light);

    /// <returns>The value of <see cref="StageMesh.Light"/>, or null if the game does not light the mesh.</returns>
    public static byte[]? Bake(LitFile file, Input input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(input);
        var mesh = input.Mesh;
        if (!mesh.CanTakeStageLights)
        {
            return null;
        }

        var lights = MeshLights.Find(file, GetWorldBounds(mesh, input.Transform));
        var result = new byte[mesh.VertexCount * StageMesh.LightBytesPerVertex];
        for (var index = 0; index < mesh.VertexCount; index++)
        {
            if ((index & 0x3FF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var position = Vector3.TransformPosition(Read(mesh.Positions, index), input.Transform);
            var normal = Normalize(Vector3.TransformNormal(Read(mesh.Normals, index), input.Transform));
            var tangent = Normalize(Vector3.TransformNormal(Read(mesh.Tangents, index), input.Transform));
            var bitangent = Normalize(Vector3.Cross(normal, tangent));
            var directions = new Directions(
                0.7071f * tangent - 0.4082f * bitangent + 0.5774f * normal,
                -0.7071f * tangent - 0.4082f * bitangent + 0.5774f * normal,
                0.8165f * bitangent + 0.5774f * normal);

            var color = mesh.Colors.Length >= (index + 1) * 4
                ? mesh.Colors.AsSpan(index * 4, 4)
                : [255, 255, 255, 255];
            var painted = new Vector3(color[0], color[1], color[2]) * input.Light.ColorToLight;
            var sum = lights.Shine(position, directions, painted);
            var ambient = lights.GetAmbient(position);
            var target = result.AsSpan(index * StageMesh.LightBytesPerVertex, StageMesh.LightBytesPerVertex);
            target[0] = ToByte(color[0] * ambient.R / 255f * input.Light.Ambient.X);
            target[1] = ToByte(color[1] * ambient.G / 255f * input.Light.Ambient.Y);
            target[2] = ToByte(color[2] * ambient.B / 255f * input.Light.Ambient.Z);
            target[3] = color[3];
            Pack(sum.First, target[4..]);
            Pack(sum.Second, target[8..]);
            Pack(sum.Third, target[12..]);
        }
        return result;
    }

    /// <summary>A color can be brighter than white, so its fourth byte says how far the others were reduced.</summary>
    private static void Pack(Vector3 color, Span<byte> target)
    {
        var largest = MathF.Max(255f, MathF.Max(color.X, MathF.Max(color.Y, color.Z)));
        target[0] = ToByte(color.X / largest * 255f);
        target[1] = ToByte(color.Y / largest * 255f);
        target[2] = ToByte(color.Z / largest * 255f);
        target[3] = ToByte(255f / largest * 255f);
    }

    private static byte ToByte(float value) => (byte)Math.Clamp(value, 0f, 255f);

    private static Vector3 Read(float[] values, int index) =>
        new(values[index * 3], values[index * 3 + 1], values[index * 3 + 2]);

    private static Vector3 Normalize(Vector3 value) =>
        value.LengthSquared > 1e-12f ? Vector3.Normalize(value) : Vector3.Zero;

    private static Box3 GetWorldBounds(StageMesh mesh, Matrix4 transform)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (var corner = 0; corner < 8; corner++)
        {
            var position = Vector3.TransformPosition(
                new Vector3(
                    (corner & 1) == 0 ? mesh.BoundsMin.X : mesh.BoundsMax.X,
                    (corner & 2) == 0 ? mesh.BoundsMin.Y : mesh.BoundsMax.Y,
                    (corner & 4) == 0 ? mesh.BoundsMin.Z : mesh.BoundsMax.Z),
                transform);
            min = Vector3.ComponentMin(min, position);
            max = Vector3.ComponentMax(max, position);
        }
        return new Box3(min, max);
    }

    private readonly record struct Directions(Vector3 First, Vector3 Second, Vector3 Third);

    private struct LightSum
    {
        public Vector3 First;
        public Vector3 Second;
        public Vector3 Third;

        public void Add(Vector3 color, float strength, Vector3 toLight, in Directions directions)
        {
            First += color * (strength * MathF.Max(0f, Vector3.Dot(directions.First, toLight)));
            Second += color * (strength * MathF.Max(0f, Vector3.Dot(directions.Second, toLight)));
            Third += color * (strength * MathF.Max(0f, Vector3.Dot(directions.Third, toLight)));
        }

        public void Darken(float factor)
        {
            First *= factor;
            Second *= factor;
            Third *= factor;
        }
    }

    /// <summary>The lights that can reach one mesh.</summary>
    private sealed class MeshLights
    {
        private readonly List<Lamp> _points = [];
        private readonly List<Lamp> _lines = [];
        private readonly List<Lamp> _spots = [];
        private readonly List<Lamp> _darkPoints = [];
        private readonly List<(Box3 Box, LitColor Color)> _ambients = [];

        public static MeshLights Find(LitFile file, Box3 bounds)
        {
            var result = new MeshLights();
            foreach (var group in file.Groups)
            {
                if ((group.Type & LitGroup.TypeSkipped) != 0 ||
                    !Overlaps(bounds, group.BoundsMin.Xyz, group.BoundsMax.Xyz))
                {
                    continue;
                }
                foreach (var light in group.Lights.Where(light => light.ShinesOnStage))
                {
                    result.Add(light, bounds);
                }
            }
            return result;
        }

        private void Add(LitLight light, Box3 bounds)
        {
            switch (light)
            {
                case LitPointLight point:
                    AddLamp(_points, new Lamp(point.Point.Xyz, GetPointBox(point.Point.Xyz, point.BoxRange), point.Range)
                    {
                        Color = GetColor(point.Color)
                    });
                    break;
                case LitLineLight line:
                    AddLamp(_lines, new Lamp(line.Point.Xyz, GetBox(line.BoundsMin, line.BoundsMax), line.Range)
                    {
                        Color = GetColor(line.Color),
                        Direction = line.Direction.Xyz,
                        Length = line.Length
                    });
                    break;
                case LitSpotLight spot:
                    AddLamp(_spots, new Lamp(spot.Point.Xyz, GetBox(spot.BoundsMin, spot.BoundsMax), spot.Range)
                    {
                        Color = GetColor(spot.Color),
                        Direction = spot.Direction.Xyz,
                        InnerCosine = spot.Umbra,
                        OuterCosine = spot.Penumbra
                    });
                    break;
                case LitBlackPoint dark:
                    AddLamp(_darkPoints, new Lamp(dark.Point.Xyz, GetBox(dark.BoundsMin, dark.BoundsMax), dark.Range));
                    break;
                case LitParallelLight area:
                    var box = GetBox(area.BoundsMin, area.BoundsMax);
                    if (Overlaps(bounds, box.Min, box.Max))
                    {
                        // Metal Gear Arcade swaps red and blue here. The PS3 does not.
                        _ambients.Add((box, area.Ambient));
                    }
                    break;
            }

            void AddLamp(List<Lamp> lamps, Lamp lamp)
            {
                if (lamp.Range > 0 && Overlaps(bounds, lamp.Box.Min, lamp.Box.Max))
                {
                    lamps.Add(lamp);
                }
            }
        }

        /// <param name="first">The light that the first direction has before any lamp shines. Dark lamps dim it too.</param>
        public LightSum Shine(Vector3 position, in Directions directions, Vector3 first)
        {
            var sum = new LightSum { First = first };
            foreach (var lamp in _points)
            {
                if (Contains(lamp.Box, position))
                {
                    AddFrom(lamp, lamp.Position, 1f, ref sum, directions);
                }
            }
            foreach (var lamp in _lines)
            {
                if (lamp.ReachesInHeightAndDepth(position))
                {
                    var along = Math.Clamp(Vector3.Dot(position - lamp.Position, lamp.Direction), 0f, MathF.Max(0f, lamp.Length));
                    AddFrom(lamp, lamp.Position + lamp.Direction * along, 1f, ref sum, directions);
                }
            }
            foreach (var lamp in _spots)
            {
                if (!lamp.ReachesInHeightAndDepth(position))
                {
                    continue;
                }
                var cosine = Vector3.Dot(lamp.Direction, Normalize(position - lamp.Position));
                var width = lamp.InnerCosine - lamp.OuterCosine;
                var cone = width > 1e-6f
                    ? Math.Clamp((cosine - lamp.OuterCosine) / width, 0f, 1f)
                    : cosine >= lamp.OuterCosine ? 1f : 0f;
                AddFrom(lamp, lamp.Position, cone, ref sum, directions);
            }
            foreach (var lamp in _darkPoints)
            {
                var distance = (position - lamp.Position).Length;
                if (distance < lamp.Range && lamp.ReachesInHeightAndDepth(position))
                {
                    sum.Darken(distance / lamp.Range);
                }
            }
            return sum;

            void AddFrom(Lamp lamp, Vector3 source, float strength, ref LightSum total, in Directions around)
            {
                var toLight = source - position;
                var distance = toLight.Length;
                if (distance < lamp.Range && distance > 1e-6f && strength > 0f)
                {
                    total.Add(lamp.Color, strength * (1f - distance / lamp.Range), toLight / distance, around);
                }
            }
        }

        public LitColor GetAmbient(Vector3 position)
        {
            for (var index = _ambients.Count - 1; index >= 0; index--)
            {
                if (Contains(_ambients[index].Box, position))
                {
                    return _ambients[index].Color;
                }
            }
            return DefaultAmbient;
        }

        /// <summary>The fourth byte is the strength of the light.</summary>
        private static Vector3 GetColor(LitColor color) => new Vector3(color.R, color.G, color.B) * color.A;

        private static Box3 GetPointBox(Vector3 center, float range) => new(center - new Vector3(range), center + new Vector3(range));

        private static Box3 GetBox(Vector4 min, Vector4 max) => new(min.Xyz, max.Xyz);

        private static bool Overlaps(Box3 bounds, Vector3 min, Vector3 max) =>
            bounds.Min.X <= max.X && bounds.Max.X >= min.X &&
            bounds.Min.Y <= max.Y && bounds.Max.Y >= min.Y &&
            bounds.Min.Z <= max.Z && bounds.Max.Z >= min.Z;

        private static bool Contains(Box3 box, Vector3 position) =>
            position.X >= box.Min.X && position.X <= box.Max.X &&
            position.Y >= box.Min.Y && position.Y <= box.Max.Y &&
            position.Z >= box.Min.Z && position.Z <= box.Max.Z;

        private sealed record Lamp(Vector3 Position, Box3 Box, float Range)
        {
            public Vector3 Color { get; init; }
            public Vector3 Direction { get; init; }
            public float Length { get; init; }
            public float InnerCosine { get; init; }
            public float OuterCosine { get; init; }

            /// <summary>The game leaves x out here, except for point lights and areas.</summary>
            public bool ReachesInHeightAndDepth(Vector3 position) =>
                position.Y >= Box.Min.Y && position.Y <= Box.Max.Y &&
                position.Z >= Box.Min.Z && position.Z <= Box.Max.Z;
        }
    }
}

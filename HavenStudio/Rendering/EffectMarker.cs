using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Cameras;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Views;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>
/// A pin with a sparkle whose tip marks the position of an effect. It faces the camera and grows with the distance,
/// so it can be seen from afar without filling the view when it is close. What the game has on its map gets the sign
/// from there instead of the sparkle, which is also seen through what is in front of it.
/// </summary>
public sealed class EffectMarker : Model3D
{
    private const int Segments = 32;
    private const float HeadRadius = 0.3f;
    private const float OutlineWidth = 0.045f;
    private const float TipDistance = 0.62f;
    private const float SparkleRadius = 0.21f;
    private const float SparkleSharpness = 0.52f;

    /// <summary>The height of the pin as a part of its distance to the camera.</summary>
    private const float SizeByDistance = 0.034f;
    /// <summary>How much higher a pin with a sign is. The number on it has to be readable.</summary>
    private const float SignSize = 2.3f;
    /// <summary>Leaves out the empty part of a sign, which would hide what is behind it.</summary>
    private const float SmallestAlpha = 0.05f;
    private const float SmallestSize = 420f;
    private const float LargestSize = 5200f;
    /// <summary>A size of 0 has no inverse matrix.</summary>
    private const float NoSize = 0.001f;
    /// <summary>
    /// Pins stand on the ground, and far away the depth buffer cannot tell the two apart. So a pin is moved towards the
    /// camera by this part of the way for each unit of distance: the error of the buffer grows with its square, too.
    /// </summary>
    private const float LiftByDistance = 1 / 40_000_000f;
    /// <summary>From here on, models such as targets and items are too small to be found without their pin.</summary>
    private const float ModelDistance = 25000f;
    /// <summary>The same for a pin with a sign, which says more than a small model in the same room.</summary>
    private const float SignModelDistance = 8000f;
    private const float HiddenSignAlpha = 0.5f;
    /// <summary>Many groups of effects share one position. The selected one has to be in front.</summary>
    private const float SelectedOffset = 0.05f;

    private static readonly (float[] Positions, uint[] Indices, int[] Rings) Shape = BuildShape();
    private static readonly float[] NoPicture = new float[Shape.Positions.Length / 3 * 2];
    private static readonly float[] NormalColors = BuildColors(new(0.93f, 1f, 0.98f), new(0.09f, 0.62f, 0.48f), new(0.02f, 0.11f, 0.09f));
    private static readonly float[] SelectedColors = BuildColors(new(0.02f, 0.20f, 0.16f), new(0.38f, 1.2f, 0.98f), new(1.2f, 1.2f, 1.2f));

    private readonly Camera _camera;
    private bool _isSelected;
    private MapObjective? _objective;

    public EffectMarker(Camera camera)
    {
        _camera = camera;
        MaterialIndex = -1;
        AlphaTestRef = SmallestAlpha;
        ShowShape();
    }

    /// <summary>Whether the effect has a model of the game, which needs no pin when it is near.</summary>
    public bool HasGameModel { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                ShowShape();
            }
        }
    }

    /// <summary>What the map of the game shows for the effect, or null.</summary>
    public MapObjective? Objective
    {
        get => _objective;
        set
        {
            if (_objective != value)
            {
                _objective = value;
                ShowShape();
            }
        }
    }

    /// <summary>Drawn when it is needed for the first time.</summary>
    public override ModelTexture? Texture =>
        _objective is { } objective ? MapSignPictures.Get(objective.Sign, objective.Number, _isSelected) : null;

    private void ShowShape()
    {
        if (_objective is { } objective)
        {
            (Positions, UVs, Indices) = BuildSignShape((float)MapSignPainter.GetRadius(objective.Sign));
            Colors = new float[Positions.Length / 3 * 4];
            Array.Fill(Colors, 1);
        }
        else
        {
            (Positions, UVs, Indices) = (Shape.Positions, NoPicture, Shape.Indices);
            Colors = _isSelected ? SelectedColors : NormalColors;
        }
        // The edges of a sign are smooth.
        BlendEnabled = _objective != null;
        HiddenAlpha = _objective != null ? HiddenSignAlpha : 0;
        VertexCount = Positions.Length / 3;
        IndexCount = Indices.Length;
        VerticesNeedUpdate = true;
        IndicesNeedUpdate = true;
    }

    /// <summary>Whether the model of the game is so near that it is shown without the pin.</summary>
    public bool IsReplacedByModel =>
        HasGameModel && Vector3.Dot(_camera.Position - Position, GetWayBack()) < (_objective != null ? SignModelDistance : ModelDistance);

    public override Matrix4 GetModelMatrix() => GetMatrix(IsReplacedByModel);

    /// <summary>Behind a wall, the model of the game is not seen either, so the pin is there from any distance.</summary>
    public override Matrix4 GetHiddenModelMatrix() => GetMatrix(isReplaced: false);

    /// <summary>How far away a ray meets the sign, whatever is in front of it. Null when it misses the sign.</summary>
    public float? FindSign(Vector3 origin, Vector3 direction)
    {
        if (_objective is not { } objective)
        {
            return null;
        }
        // In its own space, the pin is flat and stands on the origin.
        var toPin = Matrix4.Invert(GetHiddenModelMatrix());
        var start = Vector3.TransformPosition(origin, toPin);
        var way = Vector3.TransformVector(direction, toPin);
        var distance = -start.Z / way.Z;
        var (center, radius) = GetSignShape((float)MapSignPainter.GetRadius(objective.Sign));
        var point = (start + way * distance).Xy - center;
        var angle = MathF.Atan2(point.X, -point.Y);
        return distance > 0 && point.Length <= PinShape(angle < 0 ? angle + MathF.Tau : angle, radius, center.Y) ? distance : null;
    }

    private Vector3 GetWayBack()
    {
        var back = _camera.Position - _camera.Target;
        return back.LengthSquared > 0 ? Vector3.Normalize(back) : Vector3.UnitZ;
    }

    private Matrix4 GetMatrix(bool isReplaced)
    {
        var back = GetWayBack();
        var right = Vector3.Cross(_camera.Up, back);
        right = right.LengthSquared > 0 ? Vector3.Normalize(right) : Vector3.UnitX;
        var up = Vector3.Cross(back, right);
        var distance = Vector3.Dot(_camera.Position - Position, back);
        var size = isReplaced
            ? NoSize
            : Math.Clamp(distance * SizeByDistance, SmallestSize, LargestSize);
        var lift = MathF.Max(0, distance) * LiftByDistance;
        if (_objective != null)
        {
            size *= SignSize;
            // The wall that it stands at would cut the sign off when it is seen from above.
            lift += size / MathF.Max(size * 2, (_camera.Position - Position).Length);
        }
        var place = Position + (_camera.Position - Position) * lift;
        return new Matrix4(
            new Vector4(right * size, 0),
            new Vector4(up * size, 0),
            new Vector4(back * size, 0),
            new Vector4(_isSelected ? place + back * size * SelectedOffset : place, 1));
    }

    /// <summary>The outline of a pin with the sign on it. Only what belongs to the pin can be clicked.</summary>
    private static (float[] Positions, float[] UVs, uint[] Indices) BuildSignShape(float signRadius)
    {
        var (center, radius) = GetSignShape(signRadius);
        var points = new List<Vector2> { center };
        var indices = new List<uint>();
        for (var segment = 0; segment < Segments; segment++)
        {
            var angle = segment * MathF.Tau / Segments;
            points.Add(center + new Vector2(MathF.Sin(angle), -MathF.Cos(angle)) * PinShape(angle, radius, center.Y));
            indices.AddRange([0, (uint)(1 + segment), (uint)(1 + (segment + 1) % Segments)]);
        }
        return (
            [.. points.SelectMany(point => new[] { point.X, point.Y, 0 })],
            [.. points.SelectMany(point => new[] { point.X + 0.5f, 1 - point.Y })],
            [.. indices]);
    }

    /// <summary>The head of a pin with a sign.</summary>
    private static (Vector2 Center, float Radius) GetSignShape(float signRadius)
    {
        const float height = (float)MapSignPainter.PinHeight;
        return (
            new Vector2(0, (signRadius + (float)MapSignPainter.PinTipLength) / height),
            (signRadius + (float)MapSignPainter.PinRing) / height);
    }

    /// <summary>
    /// Rings around the centre of the head, from the inside out. Areas with different colours do not overlap, because
    /// overlapping ones would flicker at a distance.
    /// </summary>
    private static (float[] Positions, uint[] Indices, int[] Rings) BuildShape()
    {
        var positions = new List<float>();
        var rings = new List<int>();
        var center = new Vector2(0, TipDistance * (HeadRadius + OutlineWidth) / HeadRadius);
        AddPoint(center);
        rings.Add(0);
        AddRing(0, SparkleShape);
        AddRing(1, SparkleShape);
        AddRing(1, angle => PinShape(angle, HeadRadius, TipDistance));
        AddRing(2, angle => PinShape(angle, HeadRadius, TipDistance));
        AddRing(2, angle => PinShape(angle, HeadRadius + OutlineWidth, center.Y));

        var indices = new List<uint>();
        for (var segment = 0; segment < Segments; segment++)
        {
            var next = (segment + 1) % Segments;
            indices.AddRange([0, Vertex(0, segment), Vertex(0, next)]);
            AddBand(1, 2);
            AddBand(3, 4);

            void AddBand(int inner, int outer) => indices.AddRange(
            [
                Vertex(inner, segment), Vertex(outer, segment), Vertex(outer, next),
                Vertex(inner, segment), Vertex(outer, next), Vertex(inner, next)
            ]);
        }
        return (positions.ToArray(), indices.ToArray(), rings.ToArray());

        static uint Vertex(int ring, int segment) => (uint)(1 + ring * Segments + segment);

        void AddPoint(Vector2 point) => positions.AddRange([point.X, point.Y, 0]);

        void AddRing(int color, Func<float, float> radius)
        {
            for (var segment = 0; segment < Segments; segment++)
            {
                // The first point is the tip at the bottom.
                var angle = segment * MathF.Tau / Segments;
                AddPoint(center + new Vector2(MathF.Sin(angle), -MathF.Cos(angle)) * radius(angle));
                rings.Add(color);
            }
        }
    }

    private static float SparkleShape(float angle)
    {
        var x = MathF.Pow(MathF.Abs(MathF.Sin(angle)), SparkleSharpness);
        var y = MathF.Pow(MathF.Abs(MathF.Cos(angle)), SparkleSharpness);
        return SparkleRadius / MathF.Pow(x + y, 1 / SparkleSharpness);
    }

    /// <summary>A circle with two straight lines from its sides to the tip.</summary>
    private static float PinShape(float angle, float radius, float tipDistance)
    {
        var fromTip = MathF.Min(angle, MathF.Tau - angle);
        var side = MathF.Acos(radius / tipDistance);
        return fromTip < side ? radius / MathF.Cos(side - fromTip) : radius;
    }

    private static float[] BuildColors(Vector3 sparkle, Vector3 fill, Vector3 outline)
    {
        var colors = new float[Shape.Rings.Length * 4];
        for (var vertex = 0; vertex < Shape.Rings.Length; vertex++)
        {
            var color = Shape.Rings[vertex] switch { 0 => sparkle, 1 => fill, _ => outline };
            (colors[vertex * 4], colors[vertex * 4 + 1], colors[vertex * 4 + 2], colors[vertex * 4 + 3]) =
                (color.X, color.Y, color.Z, 1);
        }
        return colors;
    }
}

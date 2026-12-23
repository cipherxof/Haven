using System;
using System.Collections.Generic;
using Avalonia3DControl.Core.Cameras;
using Avalonia3DControl.Core.Models;
using HavenStudio.Editors.GcxEditing;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>
/// A camera of the map with the edges of what it sees. It grows with the distance, so that it can be found from afar
/// without filling the view when it is close.
/// </summary>
public sealed class CameraMarker : Model3D
{
    /// <summary>The size as a part of the distance to the viewer.</summary>
    private const float SizeByDistance = 0.045f;
    public const float SmallestSize = 500f;
    private const float LargestSize = 6000f;
    /// <summary>A size at which the marker is in front of the near plane, so it is neither drawn nor clicked.</summary>
    private const float HiddenSize = 0.01f;

    private const float ViewDepth = 1.4f;
    private const float EdgeWidth = 0.022f;

    private static readonly Vector3 NormalColor = new(0.30f, 0.72f, 0.98f);
    private static readonly Vector3 SelectedColor = new(1.1f, 1.1f, 1.1f);

    private readonly Camera _viewer;
    private StageCamera _camera;
    private bool _isSelected;

    public CameraMarker(Camera viewer, StageCamera camera)
    {
        _viewer = viewer;
        _camera = camera;
        MaterialIndex = -1;
        Build();
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                Build();
            }
        }
    }

    public void Show(StageCamera camera)
    {
        _camera = camera;
        Build();
    }

    public override Matrix4 GetModelMatrix()
    {
        var distance = (_viewer.Position - Position).Length;
        // A viewer at the place of the camera would only see the marker from inside.
        var size = distance < SmallestSize ? HiddenSize : Math.Clamp(distance * SizeByDistance, SmallestSize, LargestSize);
        return Matrix4.CreateScale(size) *
            new Matrix4(EulerRotation.ToMatrix(Rotation)) *
            Matrix4.CreateTranslation(Position);
    }

    /// <summary>The camera looks along Z from the origin.</summary>
    private void Build()
    {
        Position = _camera.Position;
        Rotation = _camera.Rotation;
        var positions = new List<float>();
        var colors = new List<float>();
        var indices = new List<uint>();
        var color = _isSelected ? SelectedColor : NormalColor;

        AddBox(new Vector3(-0.2f, -0.17f, -0.72f), new Vector3(0.2f, 0.17f, -0.2f), color);
        AddBox(new Vector3(-0.11f, -0.11f, -0.2f), new Vector3(0.11f, 0.11f, 0), color * 0.7f);

        // A wide view would be drawn very large at the same depth.
        var view = _camera.ViewSize;
        var depth = ViewDepth / MathF.Max(1, view.X);
        var (right, top) = (view.X * depth, view.Y * depth);
        Vector3[] corners = [new(-right, -top, depth), new(right, -top, depth), new(right, top, depth), new(-right, top, depth)];
        for (var corner = 0; corner < corners.Length; corner++)
        {
            AddEdge(Vector3.Zero, corners[corner]);
            AddEdge(corners[corner], corners[(corner + 1) % corners.Length]);
        }
        // Shows where up is.
        AddTriangle(
            new Vector3(-0.13f, top + 0.05f, depth), new Vector3(0.13f, top + 0.05f, depth), new Vector3(0, top + 0.24f, depth), color);
        AddTriangle(
            new Vector3(0.13f, top + 0.05f, depth), new Vector3(-0.13f, top + 0.05f, depth), new Vector3(0, top + 0.24f, depth), color);

        Positions = positions.ToArray();
        Colors = colors.ToArray();
        Indices = indices.ToArray();
        VertexCount = positions.Count / 3;
        IndexCount = indices.Count;
        VerticesNeedUpdate = true;

        void AddBox(Vector3 min, Vector3 max, Vector3 shade) => AddPrism(
            [new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z)],
            [new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z)],
            shade);

        void AddEdge(Vector3 from, Vector3 to)
        {
            var along = Vector3.Normalize(to - from);
            var side = Vector3.Normalize(Vector3.Cross(along, MathF.Abs(along.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)) * EdgeWidth / 2;
            var up = Vector3.Cross(side, along);
            AddPrism(
                [from - side - up, from + side - up, from + side + up, from - side + up],
                [to - side - up, to + side - up, to + side + up, to - side + up],
                color);
        }

        // The markers have no light, so the sides get different shades.
        void AddPrism(Vector3[] back, Vector3[] front, Vector3 shade)
        {
            AddQuad(back[3], back[2], back[1], back[0], shade * 0.8f);
            AddQuad(front[0], front[1], front[2], front[3], shade * 0.8f);
            AddQuad(back[0], back[1], front[1], front[0], shade * 0.45f);
            AddQuad(back[2], back[3], front[3], front[2], shade);
            AddQuad(back[1], back[2], front[2], front[1], shade * 0.65f);
            AddQuad(back[3], back[0], front[0], front[3], shade * 0.65f);
        }

        void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 shade)
        {
            AddTriangle(a, b, c, shade);
            AddTriangle(a, c, d, shade);
        }

        void AddTriangle(Vector3 a, Vector3 b, Vector3 c, Vector3 shade)
        {
            foreach (var point in new[] { a, b, c })
            {
                indices.Add((uint)(positions.Count / 3));
                positions.AddRange([point.X, point.Y, point.Z]);
                colors.AddRange([shade.X, shade.Y, shade.Z, 1]);
            }
        }
    }
}

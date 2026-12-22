using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>The collision face under the pointer, which a click would select.</summary>
/// <param name="Pointer">Where the pointer is in the viewport.</param>
/// <param name="Color">The colour of its kind.</param>
public sealed record CollisionHover(
    CollisionSceneSelection Surface,
    IReadOnlyList<(Vector3 Start, Vector3 End)> Outline,
    Point Pointer,
    IBrush Color,
    string Kind,
    string Flags,
    string Source);

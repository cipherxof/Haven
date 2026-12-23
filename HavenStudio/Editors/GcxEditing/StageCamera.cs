using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Gcl;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.GcxEditing;

/// <summary>A camera that stands somewhere on the map. Spectators can switch to it.</summary>
/// <param name="Target">A point that the camera looks at. The game only uses the direction to it.</param>
/// <param name="Zoom">
/// The distance to a picture that is two wide, in hundredths, so more is closer. With 0 the game takes its usual zoom.
/// </param>
public sealed record StageCamera(Vector3i Position, Vector3i Target, int Zoom)
{
    /// <summary>What most maps have.</summary>
    public const int DefaultZoom = 200;
    /// <summary>The value of the game for 0 is not known. This is the zoom of the camera behind the player.</summary>
    private const int ZoomForNone = 180;
    /// <summary>About what the maps have. A target that is too close would leave only a few directions.</summary>
    private const float UsualDistance = 8000;
    private const float SmallestDistance = 1000;

    /// <summary>The picture of the game has 16:9.</summary>
    public const float PictureAspect = 16f / 9;

    public Vector3 Direction
    {
        get
        {
            var direction = (Vector3)(Target - Position);
            return direction.LengthSquared > 0 ? Vector3.Normalize(direction) : Vector3.UnitZ;
        }
    }

    /// <summary>Half the width and height of what the camera sees at a distance of 1.</summary>
    public Vector2 ViewSize
    {
        get
        {
            var width = 100f / (Zoom > 0 ? Zoom : ZoomForNone);
            return new Vector2(width, width / PictureAspect);
        }
    }

    /// <summary>How much the camera sees from left to right, in degrees.</summary>
    public int Angle => (int)MathF.Round(MathHelper.RadiansToDegrees(2 * MathF.Atan(ViewSize.X)));

    /// <summary>The angles of <see cref="EulerRotation"/> for a model that looks along Z.</summary>
    public Vector3 Rotation
    {
        get
        {
            var direction = Direction;
            return new Vector3(-MathF.Asin(Math.Clamp(direction.Y, -1, 1)), MathF.Atan2(direction.X, direction.Z), 0);
        }
    }

    public StageCamera MoveTo(Vector3 position)
    {
        var place = Round(position);
        return this with { Position = place, Target = place + (Target - Position) };
    }

    public StageCamera TurnTo(Vector3 rotation) => LookAlong(Position, Vector3.UnitZ * EulerRotation.ToMatrix(rotation));

    public StageCamera LookAlong(Vector3 position, Vector3 direction)
    {
        var distance = ((Vector3)(Target - Position)).Length;
        var place = Round(position);
        return this with
        {
            Position = place,
            Target = Round(place + direction * (distance < SmallestDistance ? UsualDistance : distance))
        };
    }

    private static Vector3i Round(Vector3 value) =>
        new((int)MathF.Round(value.X), (int)MathF.Round(value.Y), (int)MathF.Round(value.Z));
}

/// <summary>The list of cameras in the main proc of a stage. Every map of MGO2 and of the Arcade version has one.</summary>
public sealed class StageCameraList
{
    public const uint CommandKind = 0xC2C7A0;

    /// <summary>The game reads no more than this.</summary>
    public const int Most = 32;

    private const int NumbersOfCamera = 7;
    private static readonly uint PointsOption = GclNames.Hash("points");

    private readonly int _option;
    private readonly GclNode[] _numbers;

    private StageCameraList(ScriptCommand command, int option, GclNode[] numbers)
    {
        Command = command;
        _option = option;
        _numbers = numbers;
        Cameras = numbers
            .Select(number => (int)number.Value)
            .Chunk(NumbersOfCamera)
            .Where(camera => camera.Length == NumbersOfCamera)
            .Take(Most)
            .Select(camera => new StageCamera(
                new Vector3i(camera[0], camera[1], camera[2]), new Vector3i(camera[3], camera[4], camera[5]), camera[6]))
            .ToArray();
    }

    public ScriptCommand Command { get; }
    public IReadOnlyList<StageCamera> Cameras { get; }

    /// <returns>Null when the script has no list, or one that is only known while the script runs.</returns>
    public static StageCameraList? Find(StageScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        foreach (var command in script.Commands.Where(command => command.Kind == CommandKind && command.IsCalled))
        {
            var parts = command.Node.Body;
            var option = parts.FindIndex(part => part is { Kind: GclKind.Option, HasCode: true } && part.Value == PointsOption);
            if (option < 0)
            {
                continue;
            }
            // The game reads up to an end mark. In n024a the size of the option is too small, so the last number is
            // behind it. In n020a the rest of a longer list is filled with end marks.
            var numbers = parts[option].Body
                .Concat(parts.Skip(option + 1))
                .TakeWhile(value => !value.IsEnd && value.Kind != GclKind.Option)
                .ToArray();
            return numbers.All(ScriptWalker.IsNumber) ? new StageCameraList(command, option, numbers) : null;
        }
        return null;
    }

    /// <summary>The command with other cameras.</summary>
    public GclNode Write(IReadOnlyList<StageCamera> cameras)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentOutOfRangeException.ThrowIfZero(cameras.Count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cameras.Count, Most);
        var numbers = cameras.SelectMany(camera => new[]
        {
            camera.Position.X, camera.Position.Y, camera.Position.Z, camera.Target.X, camera.Target.Y, camera.Target.Z,
            camera.Zoom
        });
        var old = Command.Node.Body[_option];
        var behind = Math.Max(0, _numbers.Length - old.Body.Count);
        var option = new GclNode
        {
            Kind = old.Kind,
            Letter = old.Letter,
            Value = old.Value,
            Body =
            [
                // A number that stays the same keeps the form in which it was written.
                .. numbers.Select((number, place) =>
                    place < _numbers.Length && _numbers[place].Value == number ? _numbers[place] : GclNode.Number(number)),
                .. old.Body.Skip(_numbers.Length)
            ]
        };
        return Command.Node.With(
            Command.Node.Arguments,
            [.. Command.Node.Body.Take(_option), option, .. Command.Node.Body.Skip(_option + 1 + behind)]);
    }
}

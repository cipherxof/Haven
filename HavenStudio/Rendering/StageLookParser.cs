using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Rendering;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Lit;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>
/// Collects from the script of a stage what the game needs to draw it. Scripts can change these values while the game
/// runs. The first command of every kind is the one that sets a stage up.
/// </summary>
public static class StageLookParser
{
    internal const uint SunCommand = 0x71E7D6;
    internal const uint FogCommand = 0xDDE914; // NewFogSet
    internal const uint FogObjectCommand = 0x66B099;
    private const uint ShadowCommand = 0x2BA865;
    internal const uint ExposureCommand = 0xB82FC7;
    internal const uint BloomCommand = 0x736D11;
    private const uint GlareCommand = 0xEEDC7A;
    internal const uint ColorFilterCommand = 0x98CBCE;

    private static readonly HashSet<uint> LookCommands =
    [
        SunCommand, FogCommand, FogObjectCommand, ShadowCommand, ExposureCommand, BloomCommand, GlareCommand,
        ColorFilterCommand, StageScript.SkyCommand
    ];

    private const uint Threshold = 0xDD2735;

    private static readonly uint Color = Name("color");
    private static readonly uint Limit = Name("limit");
    private static readonly uint Scale = Name("scale");
    private static readonly uint HemisphereTurn = Name("hemispherelight_rot");
    private static readonly uint HemisphereFront = Name("hemispherelight_frontcolor");
    private static readonly uint HemisphereBack = Name("hemispherelight_backcolor");
    private static readonly uint[] HemisphereOptions = [HemisphereTurn, HemisphereFront, HemisphereBack];

    /// <param name="lights">The file with the lights of the stage. It has a sun too, which only some scripts use.</param>
    public static StageLook Parse(IReadOnlyList<ScriptCommand> commands, LitFile? lights)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var sun = Find(SunCommand);
        return new StageLook
        {
            Sun = ReadSun(sun, lights, Find(ShadowCommand)?.ReadNumber(0xC26C0A, 50000) ?? 50000),
            Hemisphere = ReadHemisphere(sun),
            Fog = (Find(FogCommand) ?? Find(FogObjectCommand)) is { } fog ? ReadFog(fog) : null,
            Exposure = Find(ExposureCommand) is { } exposure ? ReadExposure(exposure) : new StageExposure(),
            Bloom = Find(BloomCommand) is { } bloom ? ReadBloom(bloom) : new StageBloom(),
            Glare = Find(GlareCommand) is { } glare ? ReadGlare(glare) : new StageGlare(),
            ColorFilter = Find(ColorFilterCommand) is { } filter ? ReadColorFilter(filter) : new StageColorFilter(),
            Sky = Find(StageScript.SkyCommand) is { } sky ? ReadSky(sky) : new StageSky()
        };

        ScriptCommand? Find(uint kind) => commands.FirstOrDefault(command => command.Kind == kind);
    }

    /// <summary>
    /// Whether a command sets a part of the look. The name of its object does not count: n020a has the glare without a
    /// kind, and the game skips it.
    /// </summary>
    public static bool IsLookCommand(ScriptCommand command) => LookCommands.Contains(command.Kind);

    /// <summary>Whether the values that a command leaves out are those of the light file.</summary>
    internal static bool TakesSunFromLights(ScriptCommand command) =>
        command.Kind == SunCommand && command.Has(Name("l"));

    private static StageSun ReadSun(ScriptCommand? command, LitFile? lights, float shadowDistance)
    {
        var sun = new StageSun { ShadowDistance = shadowDistance, Color = Vector3.Zero, ObjectColor = Vector3.Zero };
        if (lights != null && (command == null || TakesSunFromLights(command)))
        {
            var color = new Vector3(lights.Color.R, lights.Color.G, lights.Color.B) / 255 * lights.Color.A;
            sun = sun with { Color = color, ObjectColor = color, Direction = Direction(lights.Direction.Xyz, sun.Direction) };
        }
        if (command == null)
        {
            return sun;
        }
        var direction = command.ReadNumbers(Name("dir"), 3) is { } values
            ? Direction(ToVector(values), sun.Direction)
            : sun.Direction;
        var stage = command.ReadNumbers(Color, 3) is { } stageColor ? ToVector(stageColor) / 1000 : sun.Color;
        var objects = command.ReadNumbers(Name("chara_color"), 3) is { } objectColor ? ToVector(objectColor) / 1000 : stage;
        return sun with { Direction = direction, Color = stage, ObjectColor = objects };
    }

    private static StageHemisphere ReadHemisphere(ScriptCommand? command)
    {
        if (command == null || !HemisphereOptions.Any(command.Has))
        {
            return new StageHemisphere();
        }
        // The game sets all of it at once, so what the command leaves out is black.
        return new StageHemisphere
        {
            Direction = command.ReadNumbers(HemisphereTurn, 2) is { } turn ? ReadDirection(turn) : -Vector3.UnitY,
            FrontColor = ReadColor(command, HemisphereFront, Vector3.Zero),
            BackColor = ReadColor(command, HemisphereBack, Vector3.Zero)
        };

        static Vector3 ReadDirection(float[] turn)
        {
            var (x, y) = (MathHelper.DegreesToRadians(turn[0]), MathHelper.DegreesToRadians(turn[1]));
            // Down by the first angle, then around by the second. With 90 0 it goes straight down.
            return new Vector3(MathF.Cos(x) * MathF.Sin(y), -MathF.Sin(x), MathF.Cos(x) * MathF.Cos(y));
        }
    }

    private static StageFog ReadFog(ScriptCommand command)
    {
        var limit = command.ReadNumbers(Limit, 2);
        return new StageFog(
            command.ReadNumber(Name("near"), 0f),
            command.ReadNumber(Name("far"), 10000f),
            ReadColor(command, Name("rgb"), new Vector3(0.5f)),
            limit == null ? 0 : limit[0] / 1000,
            limit == null ? 1 : limit[1] / 1000);
    }

    private static StageExposure ReadExposure(ScriptCommand command)
    {
        var otherwise = new StageExposure();
        return new StageExposure
        {
            MostStops = command.ReadNumber(0x4D8965, otherwise.MostStops * 100) / 100,
            LeastStops = command.ReadNumber(0xC88965, otherwise.LeastStops * 100) / 100,
            Key = command.ReadNumber(0xAC922A, otherwise.Key * 100) / 100,
            OffsetStops = command.ReadNumber(0xFDA1B8, 0f) / 100,
            UpperMiddle = command.ReadNumber(0x1C5200, otherwise.UpperMiddle * 100) / 100,
            LowerMiddle = command.ReadNumber(0x125201, 0f) / 100,
            FixedMiddle = command.ReadNumber(0x4FE994, otherwise.FixedMiddle * 100) / 100,
            FixedMiddleShare = command.ReadNumber(0x5206C6, 0f) / 100
        };
    }

    private static StageBloom ReadBloom(ScriptCommand command)
    {
        var otherwise = new StageBloom();
        var width = command.ReadNumber(0xF08179, 0f) / 100;
        return new StageBloom
        {
            Threshold = command.ReadNumber(Threshold, otherwise.Threshold * 1000) / 1000,
            Limit = command.ReadNumber(Limit, otherwise.Limit * 1000) / 1000,
            Scale = command.ReadNumber(Scale, otherwise.Scale * 1000) / 1000,
            Width = width >= 0.5f ? width : null
        };
    }

    private static StageGlare ReadGlare(ScriptCommand command)
    {
        var color = command.ReadNumbers(Color, 4) ?? [200, 200, 100, 128];
        return new StageGlare
        {
            Color = ToVector(color) / 255,
            Strength = color[3] / 255,
            Threshold = command.ReadNumber(Threshold, 60f) / 255,
            Full = command.ReadNumber(0x0E60D9, 256f) / 255
        };
    }

    private static StageColorFilter ReadColorFilter(ScriptCommand command)
    {
        return new StageColorFilter
        {
            Gray = command.ReadNumber(Name("mono"), 0f) / 100,
            Scale = command.ReadNumbers(Scale, 3) is { } scale ? ToVector(scale) / 100 : Vector3.One,
            Brightness = command.ReadNumber(Name("bright"), 0f) / 100,
            Contrast = command.ReadNumber(0x7DC777, 0f) / 100,
            Darkest = ReadColor(command, 0x8A67B4, Vector3.Zero),
            Brightest = ReadColor(command, 0x9467B3, Vector3.One)
        };
    }

    private static StageSky ReadSky(ScriptCommand command) => new()
    {
        Color = ReadColor(command, Name("adjust_color"), Vector3.One),
        FogCover = command.ReadNumbers(Name("fog"), 1) is { } fog ? fog[0] / 1000 : null
    };

    private static Vector3 ReadColor(ScriptCommand command, uint option, Vector3 otherwise) =>
        command.ReadNumbers(option, 3) is { } values ? ToVector(values) / 1000 : otherwise;

    private static Vector3 ToVector(float[] values) => new(values[0], values[1], values[2]);

    private static Vector3 Direction(Vector3 value, Vector3 otherwise) =>
        value.LengthSquared > 1e-6f ? Vector3.Normalize(value) : otherwise;

    private static uint Name(string name) => Utils.String.HashString(name);
}

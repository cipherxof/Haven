using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using Avalonia3DControl.Rendering;
using HavenStudio.Formats.Lit;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>The lights for characters and objects: boxes that say how something in them looks.</summary>
public sealed partial class MapEditorViewModel
{
    private const uint CharacterLightKind = 64;

    /// <summary>Most boxes of the game are about as high as a room, with a hard edge below the floor.</summary>
    private static readonly Vector3 NewBoxHalfSize = new(2000, 1400, 2000);
    private const float NewBoxDepth = 100;
    private const float NewBoxFade = 1000;

    public bool CanAddCharacterLight => PrimaryLightDocument is { Document.Variant: LitVariant.Prefixed };

    /// <summary>Puts a box on the ground where new things appear, and selects it.</summary>
    public void AddCharacterLight()
    {
        if (!CanAddCharacterLight)
        {
            return;
        }
        AddLightGroup(CharacterLightKind, SpawnPosition + Vector3.UnitY * (NewBoxHalfSize.Y - NewBoxDepth));
        LightsVisible = true;
        if (FindEntity(PrimaryLightDocument!.Document.Groups[^1].Lights[0]) is LightEntity added)
        {
            SelectLight(added);
        }
    }

    /// <summary>The new light is the one that a character had at the place before, so nothing changes until it is edited.</summary>
    private LitCharacterLight CreateCharacterLight(Vector3 place)
    {
        var stage = ParseLook(CurrentLook.Commands).Hemisphere;
        var light = CharacterLightSampler.Sample(CharacterLightFiles, place, stage) ?? stage;
        var fade = new Vector4(new Vector3(1 / NewBoxFade), 1);
        var result = new LitCharacterLight
        {
            Area = new LitCharacterArea
            {
                BoundsMin = Vector4.UnitW,
                BoundsMax = Vector4.UnitW,
                Center = new Vector4(place, 1),
                HalfSize = new Vector4(NewBoxHalfSize, 1),
                FadeMax = fade,
                FadeMin = fade with { Y = float.PositiveInfinity },
                Rotation = Vector4.UnitW
            }.WithBounds(),
            Direction = new Vector4(light.Direction, 1),
            Color = ToColor(light.FrontColor),
            BackColor = ToColor(light.BackColor),
            Flag = LitLight.FlagCharacters
        };
        result.VariantExtra = new byte[LitFile.GetVariantExtraSize(result, LitVariant.Prefixed)];
        return result;

        static LitColor ToColor(Vector3 color)
        {
            // The fourth byte multiplies the others, for lights that are brighter than they can say.
            var strength = Math.Clamp((int)MathF.Ceiling(MathF.Max(color.X, MathF.Max(color.Y, color.Z))), 1, byte.MaxValue);
            return LitColor.FromVector3(color / strength, (byte)strength);
        }
    }

    /// <summary>The layer over all boxes at a place, because a box in a lower one would do nothing there.</summary>
    private static uint GetNewLayer(LitFile file, Vector3 place) => file.Groups
        .Where(group => group.Lights.OfType<LitCharacterLight>()
            .Any(light => light.ShinesOnCharacters && light.Area.GetStrength(place) > 0))
        .Select(group => Math.Min(group.Pad + 1, LitCharacterLight.LayerCount - 1u))
        .DefaultIfEmpty(0u)
        .Max();

    private IEnumerable<LitFile> CharacterLightFiles => _lightDocuments
        .Where(session => session.HasStageLights)
        .Select(session => session.Document);

    /// <summary>Gives the objects of the script the light of the boxes that they stand in.</summary>
    /// <param name="stage">The light where no box is.</param>
    private void LightObjects(IEnumerable<Model3D> models, StageHemisphere stage)
    {
        foreach (var model in models)
        {
            if (model.StageMaterial is { Shader: StageShader.Object } && _sceneHost.TryGetPlacement(model, out _))
            {
                model.Hemisphere = CharacterLightSampler.Sample(CharacterLightFiles, model.Position, stage);
            }
        }
    }
}

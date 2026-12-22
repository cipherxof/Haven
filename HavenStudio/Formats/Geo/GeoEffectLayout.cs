using System;

namespace HavenStudio.Formats.Geo;

/// <summary>
/// Decodes the three relative payload slots packed into a GEOM chunk-6 effect index.
/// Slots are measured in eight-byte units from the start of the effect record.
/// </summary>
public static class GeoEffectLayout
{
    public const int SlotMask = 0x3FF;

    public static int GetPositionSlot(int index) => index & SlotMask;

    public static int GetRotationSlot(int index) => (index >> 10) & SlotMask;

    public static int GetScaleSlot(int index) => (index >> 20) & SlotMask;

    /// <summary>
    /// The index of the same record with room for a rotation behind its other values, where the markers of the game
    /// have it. Records without a position stay as they are.
    /// </summary>
    public static int WithRotationSlot(int index)
    {
        if (GetRotationSlot(index) != 0 || GetPositionSlot(index) == 0)
        {
            return index;
        }
        // Position and scale take two slots each.
        var slot = Math.Max(GetPositionSlot(index), GetScaleSlot(index)) + 2;
        return index | slot << 10;
    }

    /// <summary>Without a position there is nothing to turn around.</summary>
    public static bool CanRotate(GeoEffect effect) => GetPositionSlot(effect.Index) != 0;

    public static int GetPositionOffset(GeoEffect effect) =>
        GetPayloadOffset(effect, GetPositionSlot(effect.Index));

    public static int GetRotationOffset(GeoEffect effect) =>
        GetPayloadOffset(effect, GetRotationSlot(effect.Index));

    public static int GetScaleOffset(GeoEffect effect) =>
        GetPayloadOffset(effect, GetScaleSlot(effect.Index));

    private static int GetPayloadOffset(GeoEffect effect, int slot)
    {
        ArgumentNullException.ThrowIfNull(effect);
        return checked(effect.ChunkOffset + slot * 8);
    }
}

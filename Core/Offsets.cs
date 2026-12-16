using System;

namespace PartyBuffDisplay.Core;

// Per-row overlay offsets (spec decision 18): each party-list display
// row 1-8 gets its own X/Y offset, added on top of the global offset.
// Pure logic so normalization/composition can be self-checked.
public static class Offsets
{
    public const int RowCount = 8;

    // Old config files have no row offsets (null), and a hand-edited file
    // may have the wrong length; always end up with exactly RowCount
    // entries, missing ones defaulting to 0.
    public static float[] Normalize(float[]? values)
    {
        var result = new float[RowCount];
        if (values != null)
            Array.Copy(values, result, Math.Min(values.Length, RowCount));
        return result;
    }

    // Automatic per-row tightening, bounded so chips (plus the
    // remaining-time gauge) never overlap the next row: tighten
    // only by the slack between the real party row spacing and
    // the chip pitch, at most 8px per row. Manual row offsets
    // add on top.
    public static float AutoRowY(int row, float chipScale,
        float rowSpacing, bool showRemainingBar)
    {
        float pitch = 40f * chipScale
            + (showRemainingBar ? 8f * chipScale : 0f) + 2f;
        float tighten = rowSpacing > 0f
            ? Math.Clamp(rowSpacing - pitch, 0f, 8f) : 0f;
        return -Math.Max(row, 0) * tighten;
    }

    public static (float X, float Y) Compose(
        float globalX, float globalY, float[]? rowX, float[]? rowY, int row)
    {
        float x = globalX, y = globalY;
        if (rowX != null && row >= 0 && row < rowX.Length) x += rowX[row];
        if (rowY != null && row >= 0 && row < rowY.Length) y += rowY[row];
        return (x, y);
    }
}

// Solo chip anchor (decision 38): by default the solo chips sit
// where the player's own party chips sit. A position the user
// adjusted by hand (customized) is never overwritten; the old
// fixed default (80,420) counts as not customized and migrates.
public readonly struct ChipAnchor
{
    public float X { get; }
    public float Y { get; }
    public bool GrowLeft { get; }
    public ChipAnchor(float x, float y, bool growLeft)
    { X = x; Y = y; GrowLeft = growLeft; }
}

public static class SoloAnchor
{
    public const float LegacyDefaultX = 80f;
    public const float LegacyDefaultY = 420f;

    // Old configs have no customized flag: anything but the legacy
    // default position was adjusted by hand and must be kept.
    public static bool MigrateCustomized(bool customized, float x, float y) =>
        customized || x != LegacyDefaultX || y != LegacyDefaultY;

    // Priority: hand-adjusted stored position, then the current
    // party-row anchor, then the last cached party anchor, then
    // the stored position as a last resort.
    public static ChipAnchor Resolve(bool customized, float storedX, float storedY,
        ChipAnchor? current, ChipAnchor? cached)
    {
        if (customized) return new ChipAnchor(storedX, storedY, false);
        if (current.HasValue) return current.Value;
        if (cached.HasValue) return cached.Value;
        return new ChipAnchor(storedX, storedY, false);
    }
}

using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using PartyBuffDisplay.Core;
using PartyBuffDisplay.Game;

namespace PartyBuffDisplay.Windows;

// Stage 2 overlay: chips next to each party-list row (left by default,
// right switchable) and next to enemy-list rows when multiple enemies.
// Icon redesign (decision 24, approved preview
// ../icon-preview/icon-preview.png): icon + frame in category color,
// background in the category's dark color, numbers white with black
// outline. Mitigation all = shield (blue), physical = sword,
// magical = circled pentagram, damage-up all = double chevron
// (red-orange), crit = burst (gold), DH = target (pink), crit+DH =
// one left/right chip, invuln = hexagon, invuln-pre = broken
// hexagon, enemy debuff = purple shield, medicine = green 薬/MED,
// unknown = gray. Self-drawn with ImGui shapes, no external images.
// Marks: enemy-debuff included = orange border + top-right triangle,
// conditional = yellow border + top-left "?" badge (decision 29:
// top-right crushed the split-row numbers), unknown = gray dashed
// border. Per-kind show/hide switches live in the legend tab
// (decision 26); preview mode ignores them so alignment and design
// can be checked for every chip form at once.
public static class Overlay
{
    // Remaining-time gauge bases (decision 36), keyed by owner
    // (member/enemy entity id, preview rows use reserved ids) and
    // chip kind. Draw() prunes entries not drawn this frame, so a
    // chip that disappears forgets its basis.
    private static readonly Dictionary<(uint, ChipKind), ChipGauge> Gauges = new();
    private static readonly HashSet<(uint, ChipKind)> GaugesSeen = new();

    // Hover breakdown (decision 39): chips drawn this frame with
    // their rects. The overlay stays click-through (background draw
    // list only); we just compare the mouse position to the rects.
    private static readonly List<(Vector2 Pos, Vector2 Size, Chip Chip)> HoverChips = new();
    private static string _hoverKey = "";
    private static double _hoverSince;

    // Live gauge states for the debug-window diagnostics (Q37).
    public static IReadOnlyDictionary<(uint, ChipKind), ChipGauge> GaugesView => Gauges;

    // Last party anchor of the player's own chips (Q38): solo chips
    // default to this position when the party row is unavailable.
    private static ChipAnchor? _lastSelfAnchor;

    // Anchor where a member's chips grow from, with global + row
    // offsets applied (same math as the party branch below).
    private static float _rowSpacing;
    private static bool _showRemainingBar;

    private static ChipAnchor AnchorFor(Configuration cfg, MemberSnap ms, int row, bool left)
    {
        var (ox, oy) = Offsets.Compose(cfg.OverlayOffsetX, cfg.OverlayOffsetY,
            cfg.RowOffsetX, cfg.RowOffsetY, row);
        // Default aligns with the party-list rows; the vertical
        // chip gap shifts each row below the first cumulatively.
        oy += row * cfg.ChipPaddingY;
        return new ChipAnchor(
            (left ? ms.RowPos.X : ms.RowPos.X + ms.RowSize.X) + ox,
            ms.RowPos.Y + oy, left);
    }

    // Solo anchor (Q38): hand-adjusted position wins, then the
    // current own-row anchor, then the cached party anchor.
    private static ChipAnchor SoloAnchorFor(Configuration cfg, Snapshot snap, bool left)
    {
        ChipAnchor? current = null;
        foreach (var ms in snap.Members)
            if (ms.IsSelf && ms.HasRow)
            {
                current = AnchorFor(cfg, ms, ms.RowIndex >= 0 ? ms.RowIndex : 0, left);
                _lastSelfAnchor = current;
                break;
            }
        return SoloAnchor.Resolve(cfg.SoloCustomPosition && cfg.SoloPosCustomized,
            cfg.SoloPosX, cfg.SoloPosY, current, _lastSelfAnchor);
    }

    // Extra height the gauge below a chip needs (decision 36).
    public static float GaugeHeight(float scale) => 0f; // ring inside chip now

    private static Vector4 C(int r, int g, int b, float a = 1f) =>
        new(r / 255f, g / 255f, b / 255f, a);

    // (icon/frame color, dark background) per kind from the palette
    // table (decisions 24/43): 0 standard, 1/2 color-vision
    // friendly. CritDh keeps a white frame; its halves use the
    // crit/DH backgrounds. Mark colors stay palette-independent.
    private static (Vector4 Fg, Vector4 Bg) Colors(ChipKind kind, int palette = 0)
    {
        var (fg, bg) = Palettes.Colors(kind, palette);
        var fgV = C(fg.Item1, fg.Item2, fg.Item3);
        if (kind == ChipKind.CritDh) fgV = C(255, 255, 255);
        return (fgV, C(bg.Item1, bg.Item2, bg.Item3));
    }

    private static uint U32(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);

    // Text size relative to chip side (decision 28). The preview
    // ratio (15px number on a 38px chip = 39%) read too small in
    // game, so both the base chip (38 -> 44px) and the ratios are
    // raised: 2-digit numbers are 46% of the chip side (about 20px
    // at default scale, was about 15px). Longer labels step down
    // and DrawOutlinedText shrinks further to fit its max width.
    private static float FontFor(string text, float side) => side *
        (text.Length <= 2 ? 0.54f : text.Length == 3 ? 0.42f : 0.34f);

    // Near-square chips (decision 22); only long labels widen the chip.
    // Guaranteed chips are two lines (decision 29) and stay square.
    public static Vector2 ChipSize(Chip chip, float scale)
    {
        float side = 40f * scale;
        if (chip.Text.Length == 0 || chip.Guaranteed) return new Vector2(side, side);
        float w = ImGui.CalcTextSize(chip.Text).X
            * (FontFor(chip.Text, side) / ImGui.GetFontSize()) + 8f * scale;
        return new Vector2(Math.Max(side, w), side);
    }

    // One uniform chip scale (decision 29): the old OverlayScale and
    // ChipSizeScale multiplied the same thing, so Normalize folds the
    // legacy value into ChipSizeScale and only that slider remains.
    public static float EffectiveScale(Configuration cfg, DisplayPreset preset) =>
        Math.Clamp(cfg.CommonChipSizeScale ?? preset.ChipSizeScale, 0.4f, 3f);

    // Segment chain with filled joint dots, approximating the
    // preview's round joins (ImGui lines have square caps).
    private static void Polyline(ImDrawListPtr dl, Vector2[] pts, uint col,
        float thickness, bool close = true)
    {
        int n = close ? pts.Length : pts.Length - 1;
        for (int i = 0; i < n; i++)
            dl.AddLine(pts[i], pts[(i + 1) % pts.Length], col, thickness);
        foreach (var p in pts) dl.AddCircleFilled(p, thickness / 2f, col);
    }

    private static void DashedRect(ImDrawListPtr dl, Vector2 min, Vector2 max, uint col, float thickness)
    {
        const float dash = 5f;
        for (float x = min.X; x < max.X; x += dash * 2)
        {
            float x2 = Math.Min(x + dash, max.X);
            dl.AddLine(new Vector2(x, min.Y), new Vector2(x2, min.Y), col, thickness);
            dl.AddLine(new Vector2(x, max.Y), new Vector2(x2, max.Y), col, thickness);
        }
        for (float y = min.Y; y < max.Y; y += dash * 2)
        {
            float y2 = Math.Min(y + dash, max.Y);
            dl.AddLine(new Vector2(min.X, y), new Vector2(min.X, y2), col, thickness);
            dl.AddLine(new Vector2(max.X, y), new Vector2(max.X, y2), col, thickness);
        }
    }

    // White text with black outline (decision 24): black copies in 8
    // directions under the white text, readability first.
    private static void DrawOutlinedText(ImDrawListPtr dl, string text,
        Vector2 center, float fontSize, float maxWidth = 0f)
    {
        var dim = ImGui.CalcTextSize(text) * (fontSize / ImGui.GetFontSize());
        if (maxWidth > 0f && dim.X > maxWidth)
        {
            fontSize *= maxWidth / dim.X;
            dim = ImGui.CalcTextSize(text) * (fontSize / ImGui.GetFontSize());
        }
        var pos = center - dim / 2f;
        float d = Math.Max(1f, fontSize * 0.10f);
        uint black = U32(C(0, 0, 0));
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                if (dx == 0 && dy == 0) continue;
                dl.AddText(ImGui.GetFont(), fontSize,
                    pos + new Vector2(dx * d, dy * d), black, text);
            }
        dl.AddText(ImGui.GetFont(), fontSize, pos, U32(C(255, 255, 255)), text);
    }

    // Corner mark (2026-12-16 redesign): small outlined mark in the
    // top-right, drawn last (frontmost). Shield = mitigation/invuln,
    // sword = damage-up, potion bottle = medicine, C/D letters for
    // crit/direct-hit. center/radius describe the mark box.
    private static void DrawCornerMark(ImDrawListPtr dl, Chip chip,
        Vector2 center, float r, float scale, int palette)
    {
        uint black = U32(C(0, 0, 0));
        float outline = Math.Max(1.5f, 2f * scale);
        Vector2 P(float x, float y) => center + new Vector2(x * r, y * r);

        void Letter(string text, ChipKind kind)
        {
            var col = Colors(kind, palette).Fg;
            var dim = ImGui.CalcTextSize(text) * (r * 1.9f / ImGui.GetFontSize());
            var pos = center - dim / 2f;
            float d = Math.Max(1f, r * 0.18f);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0) continue;
                    dl.AddText(ImGui.GetFont(), r * 1.9f,
                        pos + new Vector2(dx * d, dy * d), black, text);
                }
            dl.AddText(ImGui.GetFont(), r * 1.9f, pos, U32(col), text);
        }

        switch (chip.Kind)
        {
            case ChipKind.Crit: Letter("C", ChipKind.Crit); return;
            case ChipKind.DirectHit: Letter("D", ChipKind.DirectHit); return;
            case ChipKind.Guaranteed:
                if (chip.GuaranteedCrit && chip.GuaranteedDh)
                {
                    // C and D side by side in the corner.
                    var c = center;
                    center = c + new Vector2(-r * 0.55f, 0f);
                    Letter("C", ChipKind.Crit);
                    center = c + new Vector2(r * 0.55f, 0f);
                    Letter("D", ChipKind.DirectHit);
                }
                else if (chip.GuaranteedDh) Letter("D", ChipKind.DirectHit);
                else Letter("C", ChipKind.Crit);
                return;
            case ChipKind.CritDh: return; // C/D drawn over each half
            case ChipKind.Medicine:
            {
                // Potion bottle: cork, narrow neck, round body,
                // green liquid in the lower half.
                var bodyC = P(0f, 0.35f);
                float bodyR = r * 0.68f;
                dl.AddCircleFilled(bodyC, bodyR, U32(C(200, 235, 225)));
                // liquid: lower semicircle fan
                for (int i = 0; i < 12; i++)
                {
                    double a1 = Math.PI * i / 12, a2 = Math.PI * (i + 1) / 12;
                    dl.AddTriangleFilled(bodyC,
                        bodyC + new Vector2((float)Math.Cos(a1), (float)Math.Sin(a1)) * bodyR,
                        bodyC + new Vector2((float)Math.Cos(a2), (float)Math.Sin(a2)) * bodyR,
                        U32(C(60, 210, 130)));
                }
                dl.AddCircle(bodyC, bodyR, black, 24, outline);
                var neckMin = P(-0.28f, -0.85f); var neckMax = P(0.28f, -0.15f);
                dl.AddRectFilled(neckMin, neckMax, U32(C(200, 235, 225)));
                dl.AddRect(neckMin, neckMax, black, 0f, ImDrawFlags.None, outline);
                var corkMin = P(-0.34f, -1.05f); var corkMax = P(0.34f, -0.8f);
                dl.AddRectFilled(corkMin, corkMax, U32(C(190, 140, 80)));
                dl.AddRect(corkMin, corkMax, black, 0f, ImDrawFlags.None, outline);
                dl.AddCircleFilled(P(-0.3f, 0.25f), r * 0.14f, U32(C(255, 255, 255, 0.7f)));
                return;
            }
            case ChipKind.DamageUp:
            {
                // Sword diagonal: blade with tip, crossguard, handle,
                // pommel, all outlined.
                uint col = U32(Colors(chip.Kind, palette).Fg);
                double a = -Math.PI / 4;
                var u = new Vector2((float)Math.Cos(a), (float)Math.Sin(a));
                var v = new Vector2(-u.Y, u.X);
                Vector2 Q(float along, float side) => center + (u * along + v * side) * r;
                var blade = new[]
                {
                    Q(-0.25f, -0.24f), Q(0.55f, -0.24f), Q(1.05f, 0f),
                    Q(0.55f, 0.24f), Q(-0.25f, 0.24f),
                };
                for (int i = 1; i < blade.Length - 1; i++)
                    dl.AddTriangleFilled(blade[0], blade[i], blade[i + 1], col);
                Polyline(dl, blade, black, outline);
                dl.AddLine(Q(-0.38f, -0.58f), Q(-0.38f, 0.58f), col, 3.5f * scale);
                dl.AddLine(Q(-0.38f, 0f), Q(-0.9f, 0f), col, 3.5f * scale);
                dl.AddCircleFilled(Q(-1f, 0f), r * 0.18f, col);
                dl.AddCircle(Q(-1f, 0f), r * 0.18f, black, 16, outline);
                return;
            }
            default:
            {
                // Shield (mitigation / invuln / enemy debuff / unknown).
                uint col = U32(Colors(chip.Kind, palette).Fg);
                var pts = new[]
                {
                    P(0f, -1f), P(0.8f, -0.6f), P(0.8f, 0.2f),
                    P(0f, 1f), P(-0.8f, 0.2f), P(-0.8f, -0.6f),
                };
                for (int i = 1; i < pts.Length - 1; i++)
                    dl.AddTriangleFilled(pts[0], pts[i], pts[i + 1], col);
                Polyline(dl, pts, black, outline);
                return;
            }
        }
    }

    // Draw one chip with its top-left at min. Also used for the legend.
    // 2026-12-16 redesign: big centered number/text, category color
    // frame + corner mark, remaining time as a dark elapsed wedge
    // plus a colored ring inside the frame that shortens clockwise;
    // white dots on the ring mark where the value changes.
    public static void DrawChip(ImDrawListPtr dl, Chip chip, Vector2 min, float scale,
        float bgAlpha = 0.95f, bool showBar = true, ChipGauge? gauge = null,
        int palette = 0)
    {
        var size = ChipSize(chip, scale);
        var max = min + size;
        var (fg, bg) = Colors(chip.Kind, palette);
        float rounding = 6f * scale;
        var center = (min + max) / 2f;
        float side = size.Y;

        if (chip.HighlightLevel >= 2)
        {
            int layers = chip.HighlightLevel >= 3 ? 3 : 2;
            for (int i = layers; i >= 1; i--)
            {
                float grow = i * 3f * scale;
                float alpha = (chip.HighlightLevel >= 3 ? 0.30f : 0.20f) / i;
                var atk = Colors(ChipKind.DamageUp, palette).Fg;
                dl.AddRectFilled(min - new Vector2(grow, grow),
                    max + new Vector2(grow, grow),
                    U32(atk with { W = alpha }), rounding + grow);
            }
        }

        // Dark neutral background; guaranteed chips tint by side.
        Vector4 bgCol = chip.Guaranteed
            ? Colors(chip.GuaranteedDh && !chip.GuaranteedCrit
                ? ChipKind.DirectHit : ChipKind.Crit, palette).Bg
            : C(24, 24, 32);
        dl.AddRectFilled(min, max, U32(bgCol with { W = bgAlpha }), rounding);

        // Remaining time: elapsed wedge (dark) + ring (remaining).
        float fraction = -1f;
        float[] ticks = Array.Empty<float>();
        if (showBar && chip.Times.Count > 0)
            (fraction, ticks, _) = (gauge ?? new ChipGauge())
                .Update(chip.Times, ImGui.GetTime());
        if (fraction >= 0f)
        {
            float elapsed = 1f - fraction;
            if (elapsed > 0.001f)
            {
                // Fan from top, clockwise, clipped to the square.
                int steps = Math.Max(2, (int)(elapsed * 48));
                Vector2 Edge(double ang)
                {
                    double c = Math.Cos(ang), s = Math.Sin(ang);
                    double m = Math.Max(Math.Abs(c), Math.Abs(s));
                    return center + new Vector2((float)(c / m), (float)(s / m)) * (side / 2f);
                }
                uint dark = U32(C(0, 0, 0, 0.55f));
                for (int i = 0; i < steps; i++)
                {
                    double a1 = -Math.PI / 2 + elapsed * 2 * Math.PI * i / steps;
                    double a2 = -Math.PI / 2 + elapsed * 2 * Math.PI * (i + 1) / steps;
                    dl.AddTriangleFilled(center, Edge(a1), Edge(a2), dark);
                }
            }
            // Ring just inside the frame: gray track + colored
            // remaining arc from the elapsed boundary clockwise to top.
            float inset = Math.Max(2f, side / 14f);
            float ringR = side / 2f - inset;
            float ringW = Math.Max(2.5f, side / 11f);
            dl.AddCircle(center, ringR, U32(C(70, 70, 80, 0.9f)), 48, ringW);
            if (fraction > 0.001f)
            {
                int steps = Math.Max(2, (int)(fraction * 48));
                Vector2 prev = default;
                for (int i = 0; i <= steps; i++)
                {
                    double ang = -Math.PI / 2
                        + (elapsed + fraction * i / steps) * 2 * Math.PI;
                    var pt = center + new Vector2(
                        (float)Math.Cos(ang), (float)Math.Sin(ang)) * ringR;
                    if (i > 0) dl.AddLine(prev, pt, U32(fg), ringW);
                    dl.AddCircleFilled(pt, ringW / 2f, U32(fg));
                    prev = pt;
                }
            }
            // White dots on the ring: value-change points.
            foreach (float tick in ticks)
            {
                double ang = -Math.PI / 2 + (1f - tick) * 2 * Math.PI;
                var pt = center + new Vector2(
                    (float)Math.Cos(ang), (float)Math.Sin(ang)) * ringR;
                dl.AddCircleFilled(pt, Math.Max(2f, side * 0.07f), U32(C(255, 255, 255)));
                dl.AddCircle(pt, Math.Max(2f, side * 0.07f), U32(C(0, 0, 0)), 16,
                    Math.Max(1f, scale));
            }
        }

        // Center content.
        if (chip.Split)
        {
            DrawOutlinedText(dl, chip.PhysValue.ToString(),
                new Vector2(center.X, min.Y + side * 0.27f), side * 0.42f, size.X * 0.8f);
            dl.AddLine(new Vector2(min.X + side * 0.2f, center.Y),
                new Vector2(max.X - side * 0.2f, center.Y), U32(fg), 1f * scale);
            DrawOutlinedText(dl, chip.MagValue.ToString(),
                new Vector2(center.X, min.Y + side * 0.73f), side * 0.42f, size.X * 0.8f);
        }
        else if (chip.Kind == ChipKind.CritDh)
        {
            DrawOutlinedText(dl, chip.CritValue.ToString(),
                new Vector2(min.X + size.X * 0.27f, center.Y), side * 0.44f, size.X * 0.44f);
            DrawOutlinedText(dl, chip.DhValue.ToString(),
                new Vector2(min.X + size.X * 0.73f, center.Y), side * 0.44f, size.X * 0.44f);
        }
        else if (chip.Guaranteed)
        {
            string label = chip.Text.Split('\n')[0];
            DrawOutlinedText(dl, label, center, side * 0.42f, size.X * 0.9f);
        }
        else
            DrawOutlinedText(dl, chip.Text, center, FontFor(chip.Text, side),
                size.X * 0.9f);

        // Frame.
        if (chip.Kind == ChipKind.Unknown)
            DashedRect(dl, min, max, U32(fg), 1.5f * scale);
        else
        {
            uint border = chip.EnemyMark
                ? U32(C(255, 140, 26))
                : chip.ConditionalMark
                    ? U32(C(255, 230, 51))
                    : chip.HighlightLevel >= 3
                        ? U32(C(255, 255, 255))
                        : chip.HighlightLevel == 2
                            ? U32(C(255, 210, 80))
                            : U32(fg);
            float thickness = (chip.EnemyMark || chip.ConditionalMark
                || chip.HighlightLevel > 0 ? 2.5f : 2f) * scale;
            if (chip.Blink)
            {
                // Crit/DH active: frame pulses white/red.
                float pulse = 0.5f + 0.5f * (float)Math.Sin(ImGui.GetTime() * 5.0);
                border = U32(C(255, (int)(70 + 160 * pulse), (int)(60 + 140 * pulse)));
                thickness = (2.4f + 1.2f * pulse) * scale;
            }
            dl.AddRect(min, max, border, rounding, ImDrawFlags.None, thickness);
        }

        // Corner marks, frontmost. CritDh gets C/D over each half.
        float markR = side * 0.16f;
        if (chip.Kind == ChipKind.CritDh)
        {
            DrawCornerMark(dl, new Chip { Kind = ChipKind.Crit },
                new Vector2(min.X + size.X * 0.27f, min.Y + side * 0.18f), markR, scale, palette);
            DrawCornerMark(dl, new Chip { Kind = ChipKind.DirectHit },
                new Vector2(min.X + size.X * 0.73f, min.Y + side * 0.18f), markR, scale, palette);
        }
        else
            DrawCornerMark(dl, chip,
                new Vector2(max.X - side * 0.18f, min.Y + side * 0.18f), markR, scale, palette);

        // Enemy/conditional badges away from the corner mark.
        if (chip.EnemyMark)
        {
            float s = 9f * scale;
            dl.AddTriangleFilled(new Vector2(min.X, max.Y),
                new Vector2(min.X + s, max.Y), new Vector2(min.X, max.Y - s),
                U32(C(255, 140, 26)));
        }
        if (chip.ConditionalMark)
        {
            var badgeCenter = new Vector2(min.X + 6f * scale, min.Y + 6f * scale);
            dl.AddCircleFilled(badgeCenter, 8f * scale, U32(C(13, 13, 20, 0.9f)));
            DrawOutlinedText(dl, "?", badgeCenter, side * 0.32f);
        }
    }

    // Draw one row of chips. anchorX is the party/enemy row edge the
    // chips grow away from: left side = right-aligned ending at anchorX,
    // right side = left-aligned starting at anchorX.
    private static void DrawChips(ImDrawListPtr dl, List<Chip> chips,
        float anchorX, float y, bool growLeft, Configuration cfg,
        DisplayPreset preset, uint owner = 0)
    {
        if (chips.Count == 0) return;
        float scale = EffectiveScale(cfg, preset);
        float gap = Math.Max(cfg.OverlayPadding, 0f);
        float maxWidth = Math.Max(cfg.OverlayWidth, 40f);

        // Measure and wrap into lines within the width cap (Q7).
        var lines = new List<List<(Chip Chip, Vector2 Size)>>();
        var line = new List<(Chip, Vector2)>();
        float lineWidth = 0f;
        foreach (var chip in chips)
        {
            var size = ChipSize(chip, scale);
            if (line.Count > 0 && lineWidth + gap + size.X > maxWidth)
            {
                lines.Add(line);
                line = new List<(Chip, Vector2)>();
                lineWidth = 0f;
            }
            if (line.Count > 0) lineWidth += gap;
            line.Add((chip, size));
            lineWidth += size.X;
        }
        if (line.Count > 0) lines.Add(line);

        float ly = y;
        foreach (var l in lines)
        {
            float total = gap * (l.Count - 1);
            foreach (var (_, size) in l) total += size.X;
            // Pack the shown chips to the right (default) or left
            // edge of the display width, instead of fixed slots
            // per buff kind.
            float regionLeft = growLeft ? anchorX - maxWidth : anchorX;
            float x = preset.ChipAlignment == 1
                ? regionLeft
                : regionLeft + Math.Max(maxWidth - total, 0f);
            float lineH = 0f;
            foreach (var (chip, size) in l)
            {
                ChipGauge? gauge = null;
                if (preset.ShowRemainingBar && chip.Times.Count > 0)
                {
                    var key = (owner, chip.Kind);
                    if (!Gauges.TryGetValue(key, out gauge))
                        Gauges[key] = gauge = new ChipGauge();
                    GaugesSeen.Add(key);
                }
                var chipPos = new Vector2(x, ly);
                DrawChip(dl, chip, chipPos, scale,
                    preset.ChipBackgroundAlpha, preset.ShowRemainingBar,
                    gauge, preset.ColorPalette);
                if (cfg.ShowBreakdownTooltip && chip.Breakdown.Count > 0)
                    HoverChips.Add((chipPos, size, chip));
                x += size.X + gap;
                float h = size.Y + (preset.ShowRemainingBar && chip.Times.Count > 0
                    ? GaugeHeight(scale) : 0f);
                lineH = Math.Max(lineH, h);
            }
            ly += lineH + gap;
        }
    }

    // Sample for preview/alignment. Row 0 also shows guaranteed crit/DH,
    // invuln, medicine and unknown so every design element can be
    // checked at once; other rows show the combined crit+DH chip.
    private static MemberResult PreviewResult(int row)
    {
        // Animated sample times (decision 36): 20s cycle, each
        // constituent counts down from its duration and drops out,
        // so gauges drain, ticks pass and the fill turns red.
        float phase = (float)(ImGui.GetTime() % 20.0);
        // Fake constituent ids, stable per sample slot (Q37 gauge
        // tells new applications from extensions by id).
        List<TimedStatus> Sample(uint baseId, params float[] durations)
        {
            var times = new List<TimedStatus>();
            for (int i = 0; i < durations.Length; i++)
                if (durations[i] - phase > 0f)
                    times.Add(new TimedStatus(baseId + (uint)i, durations[i] - phase));
            return times;
        }
        var r = new MemberResult
        {
            MitPhysical = 28, MitMagical = 36,
            DmgPhysical = 21, DmgMagical = 21,
            CritRate = 10,
            DirectHitRate = 10,
            GuaranteedCrit = row == 0,
            GuaranteedDirectHit = row == 0,
            IncludesEnemyDebuff = true,
            ConditionalMit = true, // per-category: only the mit chip is marked
            Invuln = row == 0,
            InvulnPre = row == 1,
            Medicine = row == 0,
        };
        r.MitTimes.AddRange(Sample(9100, 20f, 12f, 5f));
        r.DmgTimes.AddRange(Sample(9110, 15f, 7f));
        r.CritTimes.AddRange(Sample(9120, 18f));
        r.DhTimes.AddRange(Sample(9130, 18f, 9f));
        r.GuaranteedTimes.AddRange(Sample(9140, 10f));
        r.InvulnTimes.AddRange(Sample(9150, 8f));
        r.MedicineTimes.AddRange(Sample(9160, 20f));
        // (sample times filled above)
        if (row == 0) r.UnknownStatusIds.Add(9999);
        // Sample breakdown so the hover tooltip (decision 39) can
        // be checked in preview.
        r.Breakdown.Add(new BreakdownEntry
        {
            StatusId = 1191, Name = "ランパート", Category = Category.Mitigation,
            Scope = Scope.All, Percent = 20, Remaining = 15f,
        });
        r.Breakdown.Add(new BreakdownEntry
        {
            StatusId = 1193, Name = "リプライザル", Category = Category.Mitigation,
            Scope = Scope.All, Percent = 10, Remaining = 10f,
            IsEnemyDebuff = true,
        });
        r.Breakdown.Add(new BreakdownEntry
        {
            StatusId = 2677, Name = "戦嵐", Category = Category.DamageUp,
            Scope = Scope.All, Percent = 10, Remaining = 30f,
        });
        r.Breakdown.Add(new BreakdownEntry
        {
            StatusId = 1878, Name = "バトルリタニー", Category = Category.CritRate,
            Percent = 10, Remaining = 20f,
        });
        r.Breakdown.Add(new BreakdownEntry
        {
            StatusId = 49, Name = "強化薬", Category = Category.Medicine,
            Remaining = 25f,
        });
        return r;
    }

    public static void Draw(Plugin plugin, Snapshot snap)
    {
        if (!SnapshotBuilder.OverlayVisible(plugin, snap))
        {
            Gauges.Clear(); // bases must not survive a hidden spell
            HoverChips.Clear();
            _hoverKey = "";
            return;
        }
        GaugesSeen.Clear();
        HoverChips.Clear();
        var cfg = plugin.Config;
        _rowSpacing = snap.PartyRowSpacing;
        // Active job preset (decision 40).
        var preset = cfg.Presets[Math.Clamp(snap.ActivePresetIndex,
            0, cfg.Presets.Count - 1)];
        _showRemainingBar = preset.ShowRemainingBar;
        var dl = ImGui.GetBackgroundDrawList();
        var chipOpt = new ChipOptions
        {
            AlwaysSplitMit = preset.AlwaysSplitMit, CritDhMode = preset.CritDhMode,
            AlwaysSplitDmg = preset.AlwaysSplitDmg,
            English = cfg.IsEnglish(),
            // Preview ignores the show/hide switches (decision 26):
            // it exists to align positions and check every chip form.
            Visibility = cfg.PreviewMode ? new ChipVisibility() : preset.ChipVisibility,
            AttackHighlight = preset.AttackHighlight,
            Highlight1 = preset.Highlight1,
            Highlight2 = preset.Highlight2,
            Highlight3 = preset.Highlight3,
            Order = preset.ChipOrder,
        };
        bool left = cfg.OverlaySide == 0;

        if (cfg.PreviewMode)
        {
            // All 8 display rows with row numbers, so per-row offsets
            // (Q18) can be adjusted even solo / with a small party.
            // SelfOnly is ignored here on purpose: alignment needs rows.
            // Anchor all 8 rows to a real party row when one is
            // known, so preview shows 8 rows even when solo.
            Vector2 basePos = new(420f, 100f);
            Vector2 baseSize = new(240f, 44f);
            int baseRow = 0;
            foreach (var ms in snap.Members)
                if (ms.HasRow)
                {
                    basePos = ms.RowPos; baseSize = ms.RowSize;
                    baseRow = ms.RowIndex >= 0 ? ms.RowIndex : 0;
                    break;
                }
            // Same spacing as the real party list: addon row
            // height first, then measured row distance, so the
            // preview matches what an 8-person party looks like.
            float rowSpacing = snap.PartyRowSpacing;
            if (rowSpacing < 20f || rowSpacing > 120f)
            {
                rowSpacing = 0f;
                MemberSnap? prev = null;
                foreach (var ms in snap.Members)
                {
                    if (!ms.HasRow) continue;
                    if (prev != null && ms.RowIndex == prev.RowIndex + 1)
                    { rowSpacing = ms.RowPos.Y - prev.RowPos.Y; break; }
                    prev = ms;
                }
                if (rowSpacing < 20f || rowSpacing > 120f)
                    rowSpacing = Math.Max(baseSize.Y, 40f);
            }
            for (int row = 0; row < Offsets.RowCount; row++)
            {
                Vector2 pos = new(basePos.X,
                    basePos.Y + (row - baseRow) * rowSpacing);
                Vector2 size = baseSize;
                foreach (var ms in snap.Members)
                    if (ms.RowIndex == row && ms.HasRow) { pos = ms.RowPos; size = ms.RowSize; break; }
                var (ox, oy) = Offsets.Compose(cfg.OverlayOffsetX, cfg.OverlayOffsetY,
                    cfg.RowOffsetX, cfg.RowOffsetY, row);
                oy += row * cfg.ChipPaddingY;
                float anchorX = (left ? pos.X : pos.X + size.X) + ox;
                float y = pos.Y + oy;
                DrawChips(dl, Chips.Build(PreviewResult(row), chipOpt), anchorX, y, left, cfg,
                    preset, 0xF0000000u + (uint)row);
                float numX = left ? anchorX + 4f : anchorX - 14f;
                dl.AddText(new Vector2(numX, y),
                    U32(new Vector4(1f, 1f, 1f, 0.85f)), (row + 1).ToString());
            }
            // Solo sample at the resolved solo position (Q32/Q38:
            // party position by default, hand-adjusted if set).
            if (cfg.SoloCustomPosition && !cfg.SoloHideOwnChip)
            {
                var solo = SoloAnchorFor(cfg, snap, left);
                DrawChips(dl, Chips.Build(PreviewResult(0), chipOpt),
                    solo.X, solo.Y, solo.GrowLeft, cfg, preset, 0xF0000100u);
                dl.AddText(new Vector2(solo.X, solo.Y - 16f),
                    U32(new Vector4(1f, 1f, 1f, 0.85f)), "SOLO");
            }
        }
        else if (snap.IsSolo)
        {
            // Solo display (Q32/Q38): own chips at the party-chip
            // position by default (current row anchor, else the
            // cached one), or the hand-adjusted solo position.
            if (!cfg.SoloHideOwnChip && snap.Members.Count > 0)
            {
                var solo = SoloAnchorFor(cfg, snap, left);
                DrawChips(dl, Chips.Build(snap.Members[0].Result, chipOpt),
                    solo.X, solo.Y, solo.GrowLeft, cfg, preset,
                    snap.Members[0].EntityId);
            }
        }
        else
        {
            for (int i = 0; i < snap.Members.Count; i++)
            {
                var ms = snap.Members[i];
                if (!ms.HasRow) continue;
                int row = ms.RowIndex >= 0 ? ms.RowIndex : i;
                var anchor = AnchorFor(cfg, ms, row, left);
                // Cache the own anchor every frame (Q38), even when
                // no chips are up, so solo display can reuse it.
                if (ms.IsSelf) _lastSelfAnchor = anchor;
                if (preset.SelfOnly && !ms.IsSelf) continue; // Q13
                var chips = Chips.Build(ms.Result, chipOpt);
                if (chips.Count == 0) continue;
                DrawChips(dl, chips, anchor.X, anchor.Y, left, cfg, preset,
                    ms.EntityId != 0 ? ms.EntityId : 0xF0000200u + (uint)row);
            }
        }

        // Enemy-list side (Q2): only when multiple enemies are stable,
        // and only if the enemy-debuff switch is on (decisions 20/26).
        // Preview always shows the sample (see chipOpt note above).
        if (cfg.PreviewMode
            || (cfg.EnemyListDisplay && preset.ChipVisibility.EnemyDebuff
                && snap.StableEnemyCount >= 2))
        {
            int i = 0;
            foreach (var es in snap.Enemies)
            {
                var chips = Chips.BuildEnemy(es.Debuffs,
                    cfg.PreviewMode ? null : preset.ChipVisibility,
                    es.DebuffRemaining, es.DebuffSourceIds);
                if (cfg.PreviewMode && chips.Count == 0)
                {
                    float phase = (float)(ImGui.GetTime() % 20.0);
                    var sample = new List<float>();
                    foreach (float d in new[] { 15f, 7f })
                        if (d - phase > 0f) sample.Add(d - phase);
                    chips = Chips.BuildEnemy(new List<TableEntry>
                    {
                        new() { Category = Category.Mitigation, Percent = 10, IsEnemyDebuff = true },
                    }, null, sample);
                }
                if (chips.Count == 0) { i++; continue; }
                Vector2 pos, size;
                if (es.HasRow) { pos = es.RowPos; size = es.RowSize; }
                else if (cfg.PreviewMode)
                { pos = new Vector2(420f, 540f + i * 48f); size = new Vector2(200f, 40f); }
                else { i++; continue; }
                // Enemy chips grow right from the enemy row's right edge.
                DrawChips(dl, chips, pos.X + size.X + cfg.EnemyOffsetX,
                    pos.Y + cfg.EnemyOffsetY, false, cfg, preset,
                    es.EntityId != 0 ? es.EntityId : 0xF0000300u + (uint)i);
                i++;
            }
        }

        if (cfg.ShowBreakdownTooltip)
            DrawBreakdownTooltip(cfg, snap);

        // Forget gauge bases of chips not drawn this frame (Q36).
        var stale = new List<(uint, ChipKind)>();
        foreach (var key in Gauges.Keys)
            if (!GaugesSeen.Contains(key)) stale.Add(key);
        foreach (var key in stale) Gauges.Remove(key);
    }

    // Breakdown tooltip (decision 39): after the cursor rests on a
    // chip for ~0.35s, list its constituent effects on the
    // foreground draw list. No input is captured, so game clicks
    // pass through as before.
    private static void DrawBreakdownTooltip(Configuration cfg, Snapshot snap)
    {
        // Not while the mouse is over an ImGui window: hovering a
        // settings slider must not pop the chip breakdown.
        if (ImGui.GetIO().WantCaptureMouse) return;
        bool english = cfg.IsEnglish();
        var mouse = ImGui.GetMousePos();
        Chip? hit = null;
        string key = "";
        foreach (var (pos, size, chip) in HoverChips)
        {
            if (mouse.X >= pos.X && mouse.X <= pos.X + size.X
                && mouse.Y >= pos.Y && mouse.Y <= pos.Y + size.Y)
            {
                hit = chip;
                // Chips are rebuilt every frame; hover identity is
                // position + kind.
                key = $"{(int)pos.X},{(int)pos.Y},{chip.Kind}";
                break;
            }
        }
        double now = ImGui.GetTime();
        if (key != _hoverKey)
        {
            _hoverKey = key;
            _hoverSince = now;
        }
        if (hit == null || now - _hoverSince < 0.35) return;

        string? SourceName(uint entityId)
        {
            foreach (var ms in snap.Members)
                if (ms.EntityId == entityId) return ms.Name;
            return null;
        }
        var lines = Breakdown.Format(hit.Breakdown, english, SourceName);
        if (lines.Count == 0) return;
        string title = Texts.Get(english, Txt.BreakdownTitle);
        float pad = 6f;
        float lineH = ImGui.GetTextLineHeight();
        float w = ImGui.CalcTextSize(title).X;
        foreach (var line in lines)
            w = Math.Max(w, ImGui.CalcTextSize(line).X);
        w += pad * 2;
        float h = lineH * (lines.Count + 1) + pad * 2;
        var viewport = ImGui.GetMainViewport();
        var pos2 = new Vector2(
            Math.Clamp(mouse.X + 14f, viewport.Pos.X,
                Math.Max(viewport.Pos.X, viewport.Pos.X + viewport.Size.X - w)),
            Math.Clamp(mouse.Y + 14f, viewport.Pos.Y,
                Math.Max(viewport.Pos.Y, viewport.Pos.Y + viewport.Size.Y - h)));
        var fg = ImGui.GetForegroundDrawList();
        fg.AddRectFilled(pos2, pos2 + new Vector2(w, h),
            U32(C(16, 18, 24, 0.92f)), 4f);
        fg.AddRect(pos2, pos2 + new Vector2(w, h),
            U32(C(150, 160, 180)), 4f);
        var textPos = pos2 + new Vector2(pad, pad);
        fg.AddText(textPos, U32(C(255, 230, 150)), title);
        foreach (var line in lines)
        {
            textPos.Y += lineH;
            fg.AddText(textPos, U32(C(240, 240, 240)), line);
        }
    }
}

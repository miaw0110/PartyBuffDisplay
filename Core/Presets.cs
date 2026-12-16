using System;
using System.Collections.Generic;

namespace PartyBuffDisplay.Core;

// Job presets + color palettes (decisions 40/43). Pure logic, no
// Dalamud dependency.
//
// A preset holds the display settings that make sense to switch by
// job: chip visibility, split/synergy/mastery toggles, self-only,
// remaining gauge, attack highlight + thresholds, chip order, chip
// size, background opacity and color palette. Position settings
// (offsets, row offsets, solo position, side, width, padding),
// language, overlay on/off, combat/duty gates and preview stay
// common to all presets, so switching jobs never moves the chips.
public sealed class DisplayPreset
{
    public string Name { get; set; } = ""; // empty = "プリセットN" / "Preset N"
    public ChipVisibility ChipVisibility { get; set; } = new();
    public bool AlwaysSplitMit { get; set; }
    public bool AlwaysSplitDmg { get; set; }
    public bool IncludeTankMastery { get; set; }
    public bool SynergyOnly { get; set; }
    public bool SelfOnly { get; set; }
    public bool ShowRemainingBar { get; set; } = true;
    public bool AttackHighlight { get; set; } = true;
    public float Highlight1 { get; set; } = 10f;
    public float Highlight2 { get; set; } = 20f;
    public float Highlight3 { get; set; } = 30f;
    public int[] ChipOrder { get; set; } = Chips.NormalizeOrder(null);
    public float ChipSizeScale { get; set; } = 1f;
    public float ChipBackgroundAlpha { get; set; } = 0.95f;
    public int ColorPalette { get; set; } // 0 standard, 1/2 color-vision friendly
    public int ChipAlignment { get; set; } // 0=right-aligned (default), 1=left-aligned
    public int CritDhMode { get; set; } // 0=hidden,1=separate,2=combined,3=larger

    public DisplayPreset Clone() => new()
    {
        Name = Name,
        ChipVisibility = ChipVisibility == null ? new ChipVisibility() : new ChipVisibility
        {
            Mitigation = ChipVisibility.Mitigation, DamageUp = ChipVisibility.DamageUp,
            Crit = ChipVisibility.Crit, DirectHit = ChipVisibility.DirectHit,
            CritDh = ChipVisibility.CritDh, Guaranteed = ChipVisibility.Guaranteed,
            Invuln = ChipVisibility.Invuln, InvulnPre = ChipVisibility.InvulnPre,
            EnemyDebuff = ChipVisibility.EnemyDebuff, Medicine = ChipVisibility.Medicine,
            Unknown = ChipVisibility.Unknown,
        },
        AlwaysSplitMit = AlwaysSplitMit, AlwaysSplitDmg = AlwaysSplitDmg,
        IncludeTankMastery = IncludeTankMastery, SynergyOnly = SynergyOnly,
        SelfOnly = SelfOnly, ShowRemainingBar = ShowRemainingBar,
        AttackHighlight = AttackHighlight,
        Highlight1 = Highlight1, Highlight2 = Highlight2, Highlight3 = Highlight3,
        ChipOrder = ChipOrder == null ? Chips.NormalizeOrder(null)
            : (int[])ChipOrder.Clone(),
        ChipSizeScale = ChipSizeScale,
        ChipBackgroundAlpha = ChipBackgroundAlpha,
        ColorPalette = ColorPalette, ChipAlignment = ChipAlignment, CritDhMode = CritDhMode,
    };

    // Repair hand-edited/imported values (import validation gate).
    public void Normalize()
    {
        Name = (Name ?? "").Trim();
        if (Name.Length > 24) Name = Name[..24];
        ChipVisibility ??= new ChipVisibility();
        ChipOrder = Chips.NormalizeOrder(ChipOrder);
        ChipAlignment = ChipAlignment == 1 ? 1 : 0;
        ChipSizeScale = float.IsFinite(ChipSizeScale)
            ? Math.Clamp(ChipSizeScale, 0.4f, 3f) : 1f;
        ChipBackgroundAlpha = float.IsFinite(ChipBackgroundAlpha)
            ? Math.Clamp(ChipBackgroundAlpha, 0.1f, 1f) : 0.95f;
        Highlight1 = Finite(Highlight1, 10f);
        Highlight2 = Math.Max(Highlight1, Finite(Highlight2, 20f));
        Highlight3 = Math.Max(Highlight2, Finite(Highlight3, 30f));
        ColorPalette = ColorPalette is 1 or 2 ? ColorPalette : 0;
    }

    private static float Finite(float v, float fallback) =>
        float.IsFinite(v) ? Math.Clamp(v, 0f, 100f) : fallback;

    public string DisplayName(int index, bool english) =>
        Name.Length > 0 ? Name
        : english ? $"Preset {index + 1}" : $"プリセット{index + 1}";
}

public static class Presets
{
    public const int Count = 4;

    // Combat jobs in role order (ClassJob RowId, Japanese, English).
    // Base classes map to their job so a class still gets a preset.
    public static readonly (uint Id, string Jp, string En)[] Jobs =
    {
        (19, "ナイト", "Paladin"), (21, "戦士", "Warrior"),
        (32, "暗黒騎士", "Dark Knight"), (37, "ガンブレイカー", "Gunbreaker"),
        (24, "白魔道士", "White Mage"), (28, "学者", "Scholar"),
        (33, "占星術師", "Astrologian"), (40, "賢者", "Sage"),
        (20, "モンク", "Monk"), (22, "竜騎士", "Dragoon"),
        (30, "忍者", "Ninja"), (34, "侍", "Samurai"),
        (39, "リーパー", "Reaper"), (41, "ヴァイパー", "Viper"),
        (23, "吟遊詩人", "Bard"), (31, "機工士", "Machinist"),
        (38, "踊り子", "Dancer"),
        (25, "黒魔道士", "Black Mage"), (27, "召喚士", "Summoner"),
        (35, "赤魔道士", "Red Mage"), (42, "ピクトマンサー", "Pictomancer"),
    };

    private static readonly Dictionary<uint, uint> ClassToJob = new()
    {
        { 1, 19 }, { 3, 21 }, { 6, 24 }, { 2, 20 },
        { 4, 22 }, { 29, 30 }, { 5, 23 }, { 7, 25 },
        // Arcanist (26) branches to Scholar/Summoner; left unmapped.
    };

    public static string JobName(uint jobId, bool english)
    {
        foreach (var (id, jp, en) in Jobs)
            if (id == jobId) return english ? en : jp;
        return english ? $"job {jobId}" : $"ジョブ{jobId}";
    }

    // Index into Jobs, or -1 for an unknown/classless id.
    public static int JobIndex(uint jobId)
    {
        if (ClassToJob.TryGetValue(jobId, out var job)) jobId = job;
        for (int i = 0; i < Jobs.Length; i++)
            if (Jobs[i].Id == jobId) return i;
        return -1;
    }

    // Which preset a job uses; unknown jobs fall back to preset 1.
    public static int PresetIndexForJob(uint jobId, int[]? jobPreset)
    {
        int ji = JobIndex(jobId);
        if (ji < 0 || jobPreset == null || ji >= jobPreset.Length) return 0;
        int p = jobPreset[ji];
        return p >= 0 && p < Count ? p : 0;
    }

    public static int[] NormalizeJobPreset(int[]? jobPreset)
    {
        var result = new int[Jobs.Length];
        if (jobPreset != null)
            for (int i = 0; i < Math.Min(jobPreset.Length, result.Length); i++)
                result[i] = jobPreset[i] >= 0 && jobPreset[i] < Count
                    ? jobPreset[i] : 0;
        return result;
    }

    // Exactly Count presets, each normalized; missing ones start as
    // copies of the first so switching never changes the look until
    // the user edits them.
    public static List<DisplayPreset> NormalizeList(List<DisplayPreset>? presets)
    {
        var result = new List<DisplayPreset>();
        if (presets != null)
            foreach (var p in presets)
            {
                if (result.Count >= Count) break;
                result.Add(p ?? new DisplayPreset());
            }
        while (result.Count < Count)
            result.Add(result.Count > 0 ? result[0].Clone() : new DisplayPreset());
        foreach (var p in result) p.Normalize();
        return result;
    }
}

// Category colors per palette (decision 43). Shapes already carry
// the category, so palettes only need hues that stay apart under
// common color-vision types. Palette 1 follows the Okabe-Ito set;
// palette 2 separates by lightness as well as hue. Mark colors
// (enemy-included orange, conditional yellow, gauge-ending red)
// stay constant across palettes so their meaning never moves.
public static class Palettes
{
    public const int Count = 3;

    // (foreground RGB, dark background RGB) per chip kind.
    private static readonly Dictionary<ChipKind, ((int, int, int) Fg, (int, int, int) Bg)>[]
        Table =
    {
        // 0: standard (decision 24 preview colors)
        new()
        {
            [ChipKind.Mitigation] = ((90, 170, 255), (16, 34, 58)),
            [ChipKind.DamageUp] = ((230, 60, 60), (58, 18, 18)),
            [ChipKind.Crit] = ((240, 140, 40), (58, 36, 10)),
            [ChipKind.DirectHit] = ((250, 210, 70), (58, 48, 12)),
            [ChipKind.Invuln] = ((250, 140, 190), (58, 24, 40)),
            [ChipKind.InvulnPre] = ((220, 160, 190), (44, 28, 38)),
            [ChipKind.EnemyDebuff] = ((190, 130, 255), (38, 20, 58)),
            [ChipKind.Medicine] = ((110, 230, 140), (14, 48, 26)),
            [ChipKind.Unknown] = ((170, 170, 170), (40, 40, 40)),
        },
        // 1: color-vision friendly 1 (Okabe-Ito hues)
        new()
        {
            [ChipKind.Mitigation] = ((0, 114, 178), (8, 30, 48)),      // blue
            [ChipKind.DamageUp] = ((213, 94, 0), (52, 24, 4)),         // vermillion
            [ChipKind.Crit] = ((240, 228, 66), (54, 50, 10)),          // yellow
            [ChipKind.DirectHit] = ((204, 121, 167), (48, 24, 38)),    // reddish purple
            [ChipKind.Invuln] = ((86, 180, 233), (16, 42, 56)),        // sky blue
            [ChipKind.InvulnPre] = ((150, 170, 190), (34, 40, 46)),    // pale gray-blue
            [ChipKind.EnemyDebuff] = ((160, 110, 220), (36, 22, 54)),   // violet
            [ChipKind.Medicine] = ((0, 158, 115), (6, 40, 30)),        // bluish green
            [ChipKind.Unknown] = ((170, 170, 170), (40, 40, 40)),
        },
        // 2: color-vision friendly 2 (hue + lightness separation)
        new()
        {
            [ChipKind.Mitigation] = ((60, 200, 255), (8, 40, 56)),     // bright cyan
            [ChipKind.DamageUp] = ((255, 90, 30), (56, 20, 6)),        // deep orange-red
            [ChipKind.Crit] = ((255, 240, 170), (58, 52, 22)),         // pale cream
            [ChipKind.DirectHit] = ((255, 60, 200), (54, 10, 42)),     // magenta
            [ChipKind.Invuln] = ((170, 255, 90), (34, 52, 12)),        // lime
            [ChipKind.InvulnPre] = ((120, 160, 110), (28, 38, 24)),    // muted green-gray
            [ChipKind.EnemyDebuff] = ((150, 130, 255), (30, 26, 58)),   // lavender
            [ChipKind.Medicine] = ((40, 220, 180), (8, 46, 38)),       // teal
            [ChipKind.Unknown] = ((170, 170, 170), (40, 40, 40)),
        },
    };

    public static ((int, int, int) Fg, (int, int, int) Bg) Colors(
        ChipKind kind, int palette)
    {
        if (palette < 0 || palette >= Count) palette = 0;
        // Combined/guaranteed chips borrow crit/DH colors in the
        // renderer; here they resolve to the crit entry.
        if (kind is ChipKind.CritDh or ChipKind.Guaranteed) kind = ChipKind.Crit;
        return Table[palette].TryGetValue(kind, out var c)
            ? c : Table[palette][ChipKind.Unknown];
    }
}

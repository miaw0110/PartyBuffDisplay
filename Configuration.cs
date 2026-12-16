using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using PartyBuffDisplay.Core;

namespace PartyBuffDisplay;

// Spec toggles (spec-mitigation-buff-display.md, decisions 1-43).
// Display settings that switch by job live in Presets (decision
// 40); position, language and visibility gates stay common here.
// The flat display fields below are the pre-preset layout, kept so
// old config files and old exports load: Normalize migrates them
// into preset 1 once, then they are ignored.
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public int Language { get; set; } // Q15: 0=Japanese (default), 1=English
    public bool IsEnglish() => Language == 1;

    // --- Common (not per-preset) ---
    public bool OverlayEnabled { get; set; } = true;
    public bool EnemyListDisplay { get; set; } = true; // enemy-list chips
    public bool HideOutOfCombat { get; set; } = true; // Q10
    public bool AlwaysShowInDuty { get; set; }      // Q10
    public bool DutyOnlyDisplay { get; set; }       // Q42, legacy
    // Display gates as choices, same three options inside and
    // outside duties: 0=always, 1=combat only, 2=hide.
    // Null = migrate legacy fields.
    public int? OutsideDisplay { get; set; }
    public int? DutyDisplay { get; set; }
    public bool ShowBreakdownTooltip { get; set; } = true; // Q39
    // Chip size is common to all presets; null = fall back to the
    // preset's saved scale until the common slider is touched.
    public float? CommonChipSizeScale { get; set; } = 0.85f;
    public int OverlaySide { get; set; }            // Q7: 0=left (default), 1=right
    public float OverlayOffsetX { get; set; }       // Q14 manual fine-tuning
    public float OverlayOffsetY { get; set; }
    public float EnemyOffsetX { get; set; }         // Q14, enemy-list side
    public float EnemyOffsetY { get; set; }
    public float OverlayWidth { get; set; } = 320f; // Q7 display width cap
    public float OverlayPadding { get; set; } = 4f; // horizontal chip gap
    public float ChipPaddingY { get; set; }        // per-row vertical adjustment
    public bool PreviewMode { get; set; }           // Q14 alignment preview
    public float[] RowOffsetX { get; set; } = new float[Offsets.RowCount];
    public float[] RowOffsetY { get; set; } = new float[Offsets.RowCount];
    public bool SoloDisplayEnabled { get; set; } = true;    // legacy
    public bool SoloHideOwnChip { get; set; }       // default off
    public bool SoloCustomPosition { get; set; }    // default off
    // Q38: solo chips default to the player's own party-chip
    // position. SoloPosX/Y only take over once the user adjusts
    // them by hand (SoloPosCustomized); the old fixed default
    // (80,420) migrates to following the party anchor.
    public float SoloPosX { get; set; } = SoloAnchor.LegacyDefaultX;
    public float SoloPosY { get; set; } = SoloAnchor.LegacyDefaultY;
    public bool SoloPosCustomized { get; set; }

    // --- Job presets (decision 40) ---
    // Null in pre-preset config files = migrate the flat fields
    // below into preset 1 (the look does not change).
    public List<DisplayPreset> Presets { get; set; } = null!;
    // Preset index per job, aligned with Core.Presets.Jobs.
    public int[] JobPreset { get; set; } = null!;

    // The preset in effect for a job id (unknown job = preset 1).
    public DisplayPreset PresetForJob(uint jobId) =>
        Presets[Core.Presets.PresetIndexForJob(jobId, JobPreset)];

    // --- Legacy flat display fields (pre-decision-40) ---
    public bool AlwaysSplitMit { get; set; }        // Q1
    public bool IncludeTankMastery { get; set; }    // Q3, default off
    public bool SynergyOnly { get; set; }           // Q4, default off (all buffs)
    public bool AlwaysSplitDmg { get; set; }        // Q4
    // Legacy Q5/Q20 toggles, superseded by ChipVisibility (decision
    // 26). Kept so old config files load; Normalize migrates them
    // into ChipVisibility once and they are ignored afterwards.
    public bool ShowCritDh { get; set; } = true;
    public bool SelfOnly { get; set; }              // Q13, default: whole party
    // Legacy duplicate of ChipSizeScale (both scaled the chips);
    // Normalize folds it into ChipSizeScale once (decision 29).
    public float OverlayScale { get; set; } = 1f;
    public bool ShowEnemyChips { get; set; } = true; // legacy Q20, see ShowCritDh
    // Per-chip-kind show/hide switches (decision 26), edited in the
    // legend tab. Null in old config files = not yet migrated.
    public ChipVisibility ChipVisibility { get; set; } = null!; // Normalize() fills it
    public float ChipSizeScale { get; set; } = 1f;   // Q22/Q29 uniform chip scale
    public bool ShowRemainingBar { get; set; } = true;      // Q30
    public bool AttackHighlight { get; set; } = true;       // Q31
    public float Highlight1 { get; set; } = 10f;            // Q31 thresholds (%)
    public float Highlight2 { get; set; } = 20f;
    public float Highlight3 { get; set; } = 30f;
    public int[] ChipOrder { get; set; } = null!;           // Q34, Normalize fills
    public float ChipBackgroundAlpha { get; set; } = 0.95f; // Q35

    // Repair values a missing/old/hand-edited config file may produce.
    public void Normalize()
    {
        Language = Language == 1 ? 1 : 0;
        OutsideDisplay ??= DutyOnlyDisplay ? 2
            : HideOutOfCombat ? 1 : 0;
        DutyDisplay ??= AlwaysShowInDuty ? 0 : 1;
        OutsideDisplay = OutsideDisplay is >= 0 and <= 2
            ? OutsideDisplay : 1;
        DutyDisplay = DutyDisplay is >= 0 and <= 2 ? DutyDisplay : 1;
        if (ChipVisibility == null)
        {
            // Migrate legacy toggles (decision 26): crit/DH off hid
            // crit, DH, combined and guaranteed chips; enemy off hid
            // enemy-list chips. Everything else defaults to shown.
            ChipVisibility = new ChipVisibility
            {
                Crit = ShowCritDh, DirectHit = ShowCritDh,
                CritDh = ShowCritDh, Guaranteed = ShowCritDh,
                EnemyDebuff = ShowEnemyChips,
            };
        }
        // Fold the legacy OverlayScale into ChipSizeScale, keeping
        // the product (the size the user actually saw), then park
        // the legacy field at 1 so this stays idempotent.
        float legacy = OverlayScale > 0f ? OverlayScale : 1f;
        float chip = ChipSizeScale > 0f ? ChipSizeScale : 1f;
        ChipSizeScale = Math.Clamp(legacy * chip, 0.4f, 3f);
        OverlayScale = 1f;
        RowOffsetX = Offsets.Normalize(RowOffsetX);
        RowOffsetY = Offsets.Normalize(RowOffsetY);

        // Clamp everything an imported/hand-edited file could break
        // (decision 33): Normalize is the import validation gate.
        OverlaySide = OverlaySide == 1 ? 1 : 0;
        CommonChipSizeScale = CommonChipSizeScale.HasValue
            && float.IsFinite(CommonChipSizeScale.Value)
            ? Math.Clamp(CommonChipSizeScale.Value, 0.4f, 3f) : 0.85f;
        OverlayOffsetX = ClampFinite(OverlayOffsetX, -400f, 400f);
        OverlayOffsetY = ClampFinite(OverlayOffsetY, -400f, 400f);
        EnemyOffsetX = ClampFinite(EnemyOffsetX, -400f, 400f);
        EnemyOffsetY = ClampFinite(EnemyOffsetY, -400f, 400f);
        OverlayWidth = ClampFinite(OverlayWidth, 80f, 640f, 320f);
        OverlayPadding = ClampFinite(OverlayPadding, 0f, 20f, 4f);
        ChipPaddingY = ClampFinite(ChipPaddingY, -20f, 20f, 0f);
        SoloPosX = ClampFinite(SoloPosX, 0f, 7680f, SoloAnchor.LegacyDefaultX);
        SoloPosY = ClampFinite(SoloPosY, 0f, 4320f, SoloAnchor.LegacyDefaultY);
        SoloPosCustomized = SoloAnchor.MigrateCustomized(
            SoloPosCustomized, SoloPosX, SoloPosY);
        ChipBackgroundAlpha = ClampFinite(ChipBackgroundAlpha, 0.1f, 1f, 0.95f);
        // Thresholds: finite, in range, non-decreasing (Q31).
        Highlight1 = ClampFinite(Highlight1, 0f, 100f, 10f);
        Highlight2 = Math.Max(Highlight1, ClampFinite(Highlight2, 0f, 100f, 20f));
        Highlight3 = Math.Max(Highlight2, ClampFinite(Highlight3, 0f, 100f, 30f));
        ChipOrder = Chips.NormalizeOrder(ChipOrder);
        for (int i = 0; i < RowOffsetX.Length; i++)
        {
            RowOffsetX[i] = ClampFinite(RowOffsetX[i], -400f, 400f);
            RowOffsetY[i] = ClampFinite(RowOffsetY[i], -400f, 400f);
        }

        // Job presets (decision 40): a pre-preset config migrates
        // its flat display fields into preset 1 unchanged; the
        // other presets start as copies of it.
        if (Presets == null || Presets.Count == 0)
        {
            Presets = new List<DisplayPreset>
            {
                new()
                {
                    ChipVisibility = ChipVisibility,
                    AlwaysSplitMit = AlwaysSplitMit,
                    AlwaysSplitDmg = AlwaysSplitDmg,
                    IncludeTankMastery = IncludeTankMastery,
                    SynergyOnly = SynergyOnly,
                    SelfOnly = SelfOnly,
                    ShowRemainingBar = ShowRemainingBar,
                    AttackHighlight = AttackHighlight,
                    Highlight1 = Highlight1,
                    Highlight2 = Highlight2,
                    Highlight3 = Highlight3,
                    ChipOrder = ChipOrder,
                    ChipSizeScale = ChipSizeScale,
                    ChipBackgroundAlpha = ChipBackgroundAlpha,
                },
            };
        }
        Presets = Core.Presets.NormalizeList(Presets);
        JobPreset = Core.Presets.NormalizeJobPreset(JobPreset);
    }

    private static float ClampFinite(float v, float min, float max, float fallback = 0f) =>
        float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}

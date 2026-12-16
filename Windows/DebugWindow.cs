using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Windowing;
using PartyBuffDisplay.Core;
using PartyBuffDisplay.Game;

namespace PartyBuffDisplay.Windows;

// Debug/settings window with three tabs: status/settings (raw
// statuses, calculated values, overlay settings with manual offset
// fine-tuning Q13/Q14/Q18, calibration dump), chip legend with
// per-kind show/hide switches (decisions 16/26), and the
// target/excluded status list by job (decisions 27/28). All labels
// via Core/Texts (Q15).
public sealed class DebugWindow : Window
{
    private readonly Plugin _plugin;
    private int _editRow; // row being adjusted in the per-row offset UI
    private string _settingsStatus = ""; // export/import result line (Q33)
    private readonly ChipGauge _legendGauge = new(); // animated legend sample (Q36)
    // Preset being edited (decision 40); follows the active preset
    // on job change unless another one was picked deliberately.
    private int _editingPreset;
    private int _lastActivePreset = -1;
    private bool _presetTabSync; // force tab selection after job follow
    private string _presetNameEdit = "";
    private int _presetNameFor = -1;
    private double _nameSavedAt = -10;
    private double _copiedAt = -10; // unknown-copy feedback (Q41)

    public DebugWindow(Plugin plugin) : base("Party Buff Display (debug)###PartyBuffDisplayDebug")
    {
        _plugin = plugin;
        Size = new Vector2(760, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    private bool En => _plugin.Config.IsEnglish();
    private string T(Txt key) => Texts.Get(En, key);

    // Wrapped unformatted text: long calibration/member lines must not
    // run off the right edge (decision 17), and % must not be treated
    // as a format specifier.
    private static void WrapText(string text)
    {
        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    private static void WrapTextColored(string text, Vector4 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        WrapText(text);
        ImGui.PopStyleColor();
    }

    public override void Draw()
    {
        var cfg = _plugin.Config;
        int activePreset = _plugin.Snapshot.ActivePresetIndex;
        if (_lastActivePreset >= 0 && activePreset != _lastActivePreset
            && _editingPreset == _lastActivePreset)
        { _editingPreset = activePreset; _presetTabSync = true; }
        _lastActivePreset = activePreset;
        _editingPreset = Math.Clamp(_editingPreset, 0, cfg.Presets.Count - 1);
        WrapText(string.Format(T(Txt.TableInfo), _plugin.Table.TableVersion, _plugin.Table.VerifiedPatch));
        WrapText(string.Format(T(Txt.StateLine),
            Plugin.ClientState.IsPvP, Plugin.Condition[ConditionFlag.InCombat],
            Plugin.Condition[ConditionFlag.BoundByDuty], Plugin.GameGui.GameUiHidden));
        if (!ImGui.BeginTabBar("##pbdTabs")) return;
        if (ImGui.BeginTabItem(T(Txt.TabMain)))
        {
            DrawMainTab(cfg);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem(T(Txt.LegendTitle)))
        {
            DrawLegend(cfg);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem(T(Txt.TabTableList)))
        {
            DrawTableList();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem(T(Txt.TabDiagnostics)))
        {
            DrawDiagnosticsTab(cfg);
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private void DrawMainTab(Configuration cfg)
    {
        var snap = _plugin.Snapshot;
        DrawSettings(cfg);
        ImGui.Separator();
        if (Plugin.ClientState.IsPvP)
        {
            ImGui.TextUnformatted(T(Txt.PvpOutOfScope));
            return;
        }
        // Unknown statuses + copy (decision 41): id, owner job,
        // remaining, param, table version, context. No names.
        ImGui.Separator();
        ImGui.TextUnformatted(T(Txt.UnknownTitle));
        if (snap.UnknownOccurrences.Count == 0)
        {
            ImGui.TextUnformatted(T(Txt.UnknownNone));
        }
        else
        {
            string ReportFor(System.Collections.Generic.List<UnknownOccurrence> occ) =>
                UnknownReport.Format(occ, _plugin.Table.TableVersion,
                    _plugin.Table.VerifiedPatch, En,
                    snap.Enemies.Count, snap.InDuty, snap.InCombat);
            if (ImGui.Button(T(Txt.UnknownCopyAll)))
            {
                ImGui.SetClipboardText(ReportFor(snap.UnknownOccurrences));
                _copiedAt = ImGui.GetTime();
            }
            var seen = new System.Collections.Generic.HashSet<(uint, uint)>();
            foreach (var occ in snap.UnknownOccurrences)
            {
                if (!seen.Add((occ.StatusId, occ.JobId))) continue;
                ImGui.TextUnformatted(
                    $"id={occ.StatusId} {Presets.JobName(occ.JobId, En)}({occ.JobId})"
                    + $" rem={occ.Remaining:F1} param={occ.Param}");
                ImGui.SameLine();
                if (ImGui.Button($"{T(Txt.UnknownCopyOne)}##unknown{occ.StatusId}_{occ.JobId}"))
                {
                    ImGui.SetClipboardText(ReportFor(
                        new System.Collections.Generic.List<UnknownOccurrence> { occ }));
                    _copiedAt = ImGui.GetTime();
                }
            }
            if (ImGui.GetTime() - _copiedAt < 2.0)
                ImGui.TextUnformatted(T(Txt.UnknownCopied));
        }

    }

    // Diagnostics on their own tab: member/enemy names appear
    // here, so screenshots of the settings tabs stay clean.
    private void DrawDiagnosticsTab(Configuration cfg)
    {
        var snap = _plugin.Snapshot;
        if (Plugin.ClientState.IsPvP)
        {
            ImGui.TextUnformatted(T(Txt.PvpOutOfScope));
            return;
        }

        WrapText(string.Format(T(Txt.EnemiesLine), snap.EnemyCount, snap.StableEnemyCount)
            + (snap.StableEnemyCount == 1 ? T(Txt.EnemySingleNote)
             : snap.StableEnemyCount >= 2 ? T(Txt.EnemyMultiNote) : ""));
        foreach (var es in snap.Enemies)
            WrapText(string.Format(T(Txt.EnemyRow), es.Name,
                string.Join(", ", es.Debuffs.ConvertAll(d => d.Name)),
                string.Join(", ", es.RawIds)));
        ImGui.Separator();

        var vis = cfg.Presets[Math.Clamp(snap.ActivePresetIndex,
            0, cfg.Presets.Count - 1)].ChipVisibility;
        bool showCritDh = vis.Crit || vis.DirectHit || vis.CritDh || vis.Guaranteed;
        foreach (var ms in snap.Members)
        {
            var r = ms.Result;
            string marks = (ms.IsSelf ? T(Txt.SelfMark) : "")
                         + (r.IncludesEnemyDebuff ? T(Txt.EnemyIncludedMark) : "")
                         + (r.HasConditionalUnknown ? T(Txt.ConditionalMark) : "")
                         + (r.UnknownStatusIds.Count > 0
                             ? string.Format(T(Txt.UnknownMark), string.Join(",", r.UnknownStatusIds)) : "");
            WrapText(string.Format(T(Txt.MemberLine), ms.Name, ms.JobId) + marks);
            WrapText(string.Format(T(Txt.ValuesLine),
                    r.MitPhysical, r.MitMagical, r.DmgPhysical, r.DmgMagical)
                + (showCritDh ? string.Format(T(Txt.CritDhPart), r.CritRate, r.DirectHitRate) : "")
                + (r.GuaranteedCrit ? T(Txt.GuaranteedCritMark) : "")
                + (r.GuaranteedDirectHit ? T(Txt.GuaranteedDhMark) : "")
                + (r.Invuln ? T(Txt.InvulnMark) : "") + (r.InvulnPre ? T(Txt.InvulnPreMark) : "")
                + (r.Medicine ? T(Txt.MedicineMark) : ""));
            foreach (var line in ms.RawLines) WrapText($"    {line}");
        }

        // Gauge diagnostics (Q37): live basis/max/fraction and the
        // constituent id:remaining list per chip, so a screenshot
        // shows whether remaining, basis or composition is off.
        ImGui.Separator();
        ImGui.TextUnformatted(T(Txt.GaugeDiagTitle));
        foreach (var ((owner, kind), gauge) in Overlay.GaugesView)
        {
            string who = owner >= 0xF0000000u ? "preview" : owner.ToString();
            foreach (var ms in snap.Members)
                if (ms.EntityId == owner) { who = ms.Name; break; }
            foreach (var es in snap.Enemies)
                if (es.EntityId == owner) { who = es.Name; break; }
            var parts = new System.Collections.Generic.List<string>();
            foreach (var t in gauge.LastTimes)
                parts.Add($"{t.Id}:{t.Remaining:F1}");
            WrapText($"  {who} {kind}: max={gauge.Max:F1} basis={gauge.Basis:F1} "
                + $"frac={gauge.Fraction:F2} [{string.Join(", ", parts)}]");
        }

        ImGui.Separator();
        ImGui.TextUnformatted(T(Txt.CalibrationTitle));
        foreach (var line in snap.Calibration) WrapText($"  {line}");
    }

    // Settings split into tabs: one common tab plus one tab per
    // preset (basic settings 1-4). Common = language, position,
    // display gates, solo, job assignment, settings file.
    // Preset = name, palette, display switches, chip size/order,
    // remaining bar, highlight, opacity.
    private void DrawSettings(Configuration cfg)
    {
        if (!ImGui.BeginTabBar("##settingsTabs")) return;
        if (ImGui.BeginTabItem(T(Txt.TabCommon) + "##commonTab"))
        {
            DrawCommonSettings(cfg);
            ImGui.EndTabItem();
        }
        for (int i = 0; i < cfg.Presets.Count; i++)
        {
            var flags = _presetTabSync && i == _editingPreset
                ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            if (ImGui.BeginTabItem(
                    $"{cfg.Presets[i].DisplayName(i, En)}##presetTab{i}",
                    flags))
            {
                _editingPreset = i;
                DrawPresetSettings(cfg, i);
                ImGui.EndTabItem();
            }
        }
        if (ImGui.BeginTabItem(T(Txt.JobPresetsTitle) + "##jobPresetTab"))
        {
            DrawJobPresets(cfg);
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
        _presetTabSync = false;
    }

    private void DrawCommonSettings(Configuration cfg)
    {
        bool v;
        ImGui.TextUnformatted(T(Txt.Language));
        ImGui.SameLine();
        if (ImGui.RadioButton("日本語##lang", cfg.Language == 0)) { cfg.Language = 0; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton("English##lang", cfg.Language == 1)) { cfg.Language = 1; cfg.Save(); }

        int activeIdx = Math.Clamp(_plugin.Snapshot.ActivePresetIndex,
            0, cfg.Presets.Count - 1);
        WrapText(string.Format(T(Txt.ActivePreset),
            cfg.Presets[activeIdx].DisplayName(activeIdx, En)));
        if (ImGui.CollapsingHeader(T(Txt.DisplayOnOff) + "##displaySection",
                ImGuiTreeNodeFlags.DefaultOpen))
        {

        if (ImGui.RadioButton(T(Txt.OnLabel) + "##dispOn", cfg.OverlayEnabled))
        { cfg.OverlayEnabled = true; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.OffLabel) + "##dispOff", !cfg.OverlayEnabled))
        { cfg.OverlayEnabled = false; cfg.Save(); }
        ImGui.SameLine();
        v = cfg.PreviewMode;
        if (ImGui.Checkbox(T(Txt.PreviewMode), ref v)) { cfg.PreviewMode = v; cfg.Save(); }

        ImGui.TextUnformatted(T(Txt.EnemyListLabel) + ":");
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.OnLabel) + "##enemyOn", cfg.EnemyListDisplay))
        { cfg.EnemyListDisplay = true; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.OffLabel) + "##enemyOff", !cfg.EnemyListDisplay))
        { cfg.EnemyListDisplay = false; cfg.Save(); }

        ImGui.TextUnformatted(T(Txt.DutyLabel) + ":");
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.AlwaysShow) + "##dutyAlways",
                cfg.DutyDisplay == 0))
        { cfg.DutyDisplay = 0; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.CombatOnlyShow) + "##dutyCombat",
                cfg.DutyDisplay == 1))
        { cfg.DutyDisplay = 1; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.HideLabel) + "##dutyHide",
                cfg.DutyDisplay == 2))
        { cfg.DutyDisplay = 2; cfg.Save(); }

        ImGui.TextUnformatted(T(Txt.NonCombatLabel) + ":");
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.AlwaysShow) + "##outAlways",
                cfg.OutsideDisplay == 0))
        { cfg.OutsideDisplay = 0; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.CombatOnlyShow) + "##outCombat",
                cfg.OutsideDisplay == 1))
        { cfg.OutsideDisplay = 1; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.HideLabel) + "##outHide",
                cfg.OutsideDisplay == 2))
        { cfg.OutsideDisplay = 2; cfg.Save(); }

        int side = cfg.OverlaySide;
        if (ImGui.RadioButton(T(Txt.OverlayLeft), side == 0)) { cfg.OverlaySide = 0; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.OverlayRight), side == 1)) { cfg.OverlaySide = 1; cfg.Save(); }
        ImGui.SameLine();
        v = cfg.ShowBreakdownTooltip;
        if (ImGui.Checkbox(T(Txt.ShowBreakdown), ref v)) { cfg.ShowBreakdownTooltip = v; cfg.Save(); }

        }
        ImGui.Separator();
        ImGui.TextUnformatted(T(Txt.PositionTitle));

        OffsetRow(T(Txt.PartyOffsetX), cfg.OverlayOffsetX, x => cfg.OverlayOffsetX = x, cfg);
        OffsetRow(T(Txt.PartyOffsetY), cfg.OverlayOffsetY, y => cfg.OverlayOffsetY = y, cfg);
        if (cfg.EnemyListDisplay)
        {
            OffsetRow(T(Txt.EnemyOffsetX), cfg.EnemyOffsetX, x => cfg.EnemyOffsetX = x, cfg);
            OffsetRow(T(Txt.EnemyOffsetY), cfg.EnemyOffsetY, y => cfg.EnemyOffsetY = y, cfg);
        }

        float f = cfg.OverlayWidth;
        if (ImGui.SliderFloat(T(Txt.OverlayWidth), ref f, 80f, 640f, "%.0f"))
        { cfg.OverlayWidth = f; cfg.Save(); }
        f = cfg.OverlayPadding;
        if (ImGui.SliderFloat(T(Txt.ChipPadding), ref f, 0f, 20f, "%.0f"))
        { cfg.OverlayPadding = f; cfg.Save(); }
        f = cfg.ChipPaddingY;
        if (ImGui.SliderFloat(T(Txt.ChipPaddingY), ref f, -20f, 20f, "%.0f"))
        { cfg.ChipPaddingY = f; cfg.Save(); }
        f = cfg.CommonChipSizeScale
            ?? cfg.Presets[Math.Clamp(_plugin.Snapshot.ActivePresetIndex,
                0, cfg.Presets.Count - 1)].ChipSizeScale;
        ImGui.SetNextItemWidth(220f);
        if (ImGui.SliderFloat(T(Txt.ChipSize), ref f, 0.4f, 3f, "%.2f"))
        { cfg.CommonChipSizeScale = f; cfg.Save(); }
        ImGui.SameLine();
        f = cfg.CommonChipSizeScale
            ?? cfg.Presets[Math.Clamp(_plugin.Snapshot.ActivePresetIndex,
                0, cfg.Presets.Count - 1)].ChipSizeScale;
        ImGui.SetNextItemWidth(90f);
        if (ImGui.InputFloat("##chipSize", ref f, 0.05f, 0.25f, "%.2f"))
        { cfg.CommonChipSizeScale = Math.Clamp(f, 0.4f, 3f); cfg.Save(); }

        DrawCommonExtras(cfg);
        DrawRowOffsets(cfg);
    }

    private void DrawPresetSettings(Configuration cfg, int index)
    {
        var preset = cfg.Presets[index];
        // Name edit with explicit save: typing does not rename the
        // tab until the save button is pressed.
        if (_presetNameFor != index)
        {
            _presetNameFor = index;
            _presetNameEdit = preset.Name;
        }
        ImGui.SetNextItemWidth(220f);
        ImGui.InputText(T(Txt.PresetName), ref _presetNameEdit, 64);
        ImGui.SameLine();
        if (ImGui.Button(T(Txt.SavePresetName) + "##savePresetName"))
        {
            preset.Name = _presetNameEdit;
            preset.Normalize();
            _presetNameEdit = preset.Name;
            cfg.Save();
            _nameSavedAt = ImGui.GetTime();
        }
        if (ImGui.GetTime() - _nameSavedAt < 2.0)
        {
            ImGui.SameLine();
            ImGui.TextUnformatted(T(Txt.PresetNameSaved));
        }
        // Copy another preset's settings into this tab, keeping
        // this preset's own name.
        for (int i = 0; i < cfg.Presets.Count; i++)
        {
            if (i == index) continue;
            if (ImGui.SmallButton(string.Format(T(Txt.CopyPresetFrom),
                    cfg.Presets[i].DisplayName(i, En)) + $"##copyPreset{i}"))
            {
                string keepName = preset.Name;
                cfg.Presets[index] = cfg.Presets[i].Clone();
                cfg.Presets[index].Name = keepName;
                preset = cfg.Presets[index];
                cfg.Save();
            }
            ImGui.SameLine();
        }
        ImGui.NewLine();
        ImGui.Separator();

        int palette = preset.ColorPalette;
        string[] paletteNames =
        {
            T(Txt.PaletteStandard), T(Txt.PaletteColorblind1),
            T(Txt.PaletteColorblind2),
        };
        ImGui.SetNextItemWidth(260f);
        if (ImGui.Combo(T(Txt.Palette), ref palette, paletteNames, paletteNames.Length))
        {
            preset.ColorPalette = palette;
            cfg.Save();
        }

        bool v;
        v = preset.SelfOnly;
        if (ImGui.Checkbox(T(Txt.SelfOnly), ref v)) { preset.SelfOnly = v; cfg.Save(); }
        v = preset.AlwaysSplitMit;
        if (ImGui.Checkbox(T(Txt.AlwaysSplitMit), ref v)) { preset.AlwaysSplitMit = v; cfg.Save(); }
        ImGui.SameLine();
        v = preset.IncludeTankMastery;
        if (ImGui.Checkbox(T(Txt.IncludeTankMastery), ref v)) { preset.IncludeTankMastery = v; cfg.Save(); }
        ImGui.TextUnformatted(cfg.IsEnglish() ? "Crit/DH chips:" : "クリ・ダイの表示:");
        string[] critDhModes = cfg.IsEnglish()
            ? new[] { "Hidden (attack frame blinks)", "Separate chips", "Combined chip", "Larger value only" }
            : new[] { "表示しない（攻撃枠が点滅）", "分けたチップ", "横に併記", "大きい方だけ" };
        for (int i = 0; i < critDhModes.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            if (ImGui.RadioButton(critDhModes[i] + "##critDhMode" + i,
                    preset.CritDhMode == i))
            { preset.CritDhMode = i; cfg.Save(); }
        }
        v = preset.SynergyOnly;
        if (ImGui.Checkbox(T(Txt.SynergyOnly), ref v)) { preset.SynergyOnly = v; cfg.Save(); }

        ImGui.TextUnformatted(T(Txt.ChipAlignLabel) + ":");
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.AlignRight) + "##alignRight",
                preset.ChipAlignment == 0))
        { preset.ChipAlignment = 0; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton(T(Txt.AlignLeft) + "##alignLeft",
                preset.ChipAlignment == 1))
        { preset.ChipAlignment = 1; cfg.Save(); }

        DrawPresetExtras(cfg, preset);
    }

    // Job -> preset assignment (decision 40): every job listed with
    // a preset choice (number or custom name) per row.
    private void DrawJobPresets(Configuration cfg)
    {
        ImGui.Separator();
        ImGui.TextUnformatted(T(Txt.JobPresetsTitle));
        for (int j = 0; j < Presets.Jobs.Length; j++)
        {
            var job = Presets.Jobs[j];
            ImGui.TextUnformatted(En ? job.En : job.Jp);
            for (int i = 0; i < cfg.Presets.Count; i++)
            {
                ImGui.SameLine();
                if (ImGui.RadioButton(
                        $"{cfg.Presets[i].DisplayName(i, En)}##job{j}preset{i}",
                        cfg.JobPreset[j] == i))
                {
                    cfg.JobPreset[j] = i;
                    cfg.Save();
                }
            }
        }
    }

    // Decisions 30-35 settings: remaining bar, attack highlight
    // thresholds, solo display, chip order, background opacity,
    // settings export/import. Collapsed by default to keep the
    // main tab short.
    private void DrawPresetExtras(Configuration cfg, DisplayPreset preset)
    {
        bool v;
        if (ImGui.CollapsingHeader(T(Txt.ShowRemainingBar) + " / "
                + T(Txt.AttackHighlight) + "##extras1"))
        {
            v = preset.ShowRemainingBar;
            if (ImGui.Checkbox(T(Txt.ShowRemainingBar), ref v))
            { preset.ShowRemainingBar = v; cfg.Save(); }
            v = preset.AttackHighlight;
            if (ImGui.Checkbox(T(Txt.AttackHighlight), ref v))
            { preset.AttackHighlight = v; cfg.Save(); }
            float f = preset.Highlight1;
            if (ImGui.SliderFloat(T(Txt.Highlight1), ref f, 0f, 60f, "%.0f"))
            { preset.Highlight1 = f; cfg.Normalize(); cfg.Save(); }
            f = preset.Highlight2;
            if (ImGui.SliderFloat(T(Txt.Highlight2), ref f, 0f, 60f, "%.0f"))
            { preset.Highlight2 = f; cfg.Normalize(); cfg.Save(); }
            f = preset.Highlight3;
            if (ImGui.SliderFloat(T(Txt.Highlight3), ref f, 0f, 60f, "%.0f"))
            { preset.Highlight3 = f; cfg.Normalize(); cfg.Save(); }
            f = preset.ChipBackgroundAlpha;
            if (ImGui.SliderFloat(T(Txt.ChipBackgroundAlpha), ref f, 0.1f, 1f, "%.2f"))
            { preset.ChipBackgroundAlpha = f; cfg.Save(); }
        }

        if (ImGui.CollapsingHeader(T(Txt.ChipOrderTitle) + "##extras3"))
        {
            WrapText(T(Txt.ChipOrderNote));
            preset.ChipOrder = Chips.NormalizeOrder(preset.ChipOrder);
            for (int i = 0; i < preset.ChipOrder.Length; i++)
            {
                var kind = (ChipKind)preset.ChipOrder[i];
                ImGui.TextUnformatted($"{i + 1}. {T(KindLabel(kind))}");
                ImGui.SameLine(320f);
                if (i > 0 && ImGui.SmallButton($"{T(Txt.MoveUp)}##ord{i}"))
                {
                    (preset.ChipOrder[i - 1], preset.ChipOrder[i]) =
                        (preset.ChipOrder[i], preset.ChipOrder[i - 1]);
                    cfg.Save();
                }
                ImGui.SameLine();
                if (i < preset.ChipOrder.Length - 1
                    && ImGui.SmallButton($"{T(Txt.MoveDown)}##ord{i}"))
                {
                    (preset.ChipOrder[i + 1], preset.ChipOrder[i]) =
                        (preset.ChipOrder[i], preset.ChipOrder[i + 1]);
                    cfg.Save();
                }
            }
        }

    }

    private void DrawCommonExtras(Configuration cfg)
    {
        bool v;
        if (ImGui.CollapsingHeader(T(Txt.SoloTitle) + "##extras2"))
        {
            v = cfg.SoloHideOwnChip;
            if (ImGui.Checkbox(T(Txt.SoloDisplay), ref v))
            { cfg.SoloHideOwnChip = v; cfg.Save(); }
            v = cfg.SoloCustomPosition;
            if (ImGui.Checkbox(T(Txt.SoloCustomPos), ref v))
            { cfg.SoloCustomPosition = v; cfg.Save(); }
            if (cfg.SoloCustomPosition)
            {
                OffsetRow(T(Txt.SoloPosX), cfg.SoloPosX,
                    x => { cfg.SoloPosX = x; cfg.SoloPosCustomized = true; }, cfg, 0f, 3840f);
                OffsetRow(T(Txt.SoloPosY), cfg.SoloPosY,
                    y => { cfg.SoloPosY = y; cfg.SoloPosCustomized = true; }, cfg, 0f, 2160f);
            }
        }

        if (ImGui.CollapsingHeader(T(Txt.SettingsFileTitle) + "##extras4"))
        {
            WrapText(string.Format(T(Txt.SettingsFileNote), "settings-export.json"));
            if (ImGui.Button(T(Txt.ExportSettings)))
                _settingsStatus = _plugin.ExportSettings(out var err)
                    ? string.Format(T(Txt.ExportDone), "settings-export.json")
                    : string.Format(T(Txt.ExportFailed), err);
            ImGui.SameLine();
            if (ImGui.Button(T(Txt.ImportSettings)))
                _settingsStatus = _plugin.ImportSettings(out var err)
                    ? string.Format(T(Txt.ImportDone), "settings-export.json")
                    : string.Format(T(Txt.ImportFailed), err);
            if (_settingsStatus.Length > 0) WrapText(_settingsStatus);
        }
    }

    // Legend gauge sample times (decision 36): 20s cycle like the
    // overlay preview, constituents dropping out one by one.
    private static System.Collections.Generic.List<TimedStatus> LegendSampleTimes()
    {
        float phase = (float)(ImGui.GetTime() % 20.0);
        var times = new System.Collections.Generic.List<TimedStatus>();
        float[] durations = { 20f, 12f, 5f };
        for (int i = 0; i < durations.Length; i++)
            if (durations[i] - phase > 0f)
                times.Add(new TimedStatus(9200u + (uint)i, durations[i] - phase));
        return times;
    }

    private static Txt KindLabel(ChipKind kind) => kind switch
    {
        ChipKind.Mitigation => Txt.LegendMitAll,
        ChipKind.DamageUp => Txt.LegendDmgAll,
        ChipKind.Guaranteed => Txt.LegendGuaranteedCd,
        ChipKind.CritDh => Txt.LegendCritDh,
        ChipKind.Crit => Txt.LegendCrit,
        ChipKind.DirectHit => Txt.LegendDh,
        ChipKind.Invuln => Txt.LegendInvuln,
        ChipKind.InvulnPre => Txt.LegendInvulnPre,
        ChipKind.Medicine => Txt.LegendMedicine,
        _ => Txt.LegendUnknown,
    };

    // Per display-row offsets (Q18): pick a row, adjust with the same
    // slider + numeric input as the global offset. Preview mode shows
    // all 8 rows with numbers so each row can be aligned live.
    private void DrawRowOffsets(Configuration cfg)
    {
        if (cfg.RowOffsetX.Length != Offsets.RowCount
            || cfg.RowOffsetY.Length != Offsets.RowCount)
            cfg.Normalize();

        if (!ImGui.CollapsingHeader(T(Txt.RowOffsetTitle) + "##rowOffsets"))
            return;
        for (int i = 0; i < Offsets.RowCount; i++)
        {
            if (i > 0) ImGui.SameLine();
            if (ImGui.RadioButton($"{i + 1}##row", _editRow == i)) _editRow = i;
        }
        int row = _editRow;
        OffsetRow(string.Format(T(Txt.RowOffsetX), row + 1),
            cfg.RowOffsetX[row], x => cfg.RowOffsetX[row] = x, cfg);
        OffsetRow(string.Format(T(Txt.RowOffsetY), row + 1),
            cfg.RowOffsetY[row], y => cfg.RowOffsetY[row] = y, cfg);
        if (ImGui.Button(T(Txt.RowReset)))
        { cfg.RowOffsetX[row] = 0f; cfg.RowOffsetY[row] = 0f; cfg.Save(); }
        ImGui.SameLine();
        if (ImGui.Button(T(Txt.RowResetAll)))
        {
            cfg.RowOffsetX = new float[Offsets.RowCount];
            cfg.RowOffsetY = new float[Offsets.RowCount];
            cfg.Save();
        }
        WrapText(T(Txt.RowOffsetNote));
    }

    // Legend (Q16) with per-kind show/hide switches (decision 26):
    // real sample chips drawn by the overlay renderer, so the legend
    // can never drift from the actual design. Rows that are the same
    // chip kind (mitigation all/split, guaranteed C/D/CD) share one
    // switch and stay in sync. Mark rows (enemy-included, conditional)
    // are annotations, not chip kinds, so they have no switch.
    private void DrawLegend(Configuration cfg)
    {
        // Legend edits the selected preset (decision 40) and draws
        // with its palette/opacity/size (decision 43).
        var preset = cfg.Presets[_editingPreset];
        float scale = Overlay.EffectiveScale(cfg, preset);
        var dl = ImGui.GetWindowDrawList();
        var vis = preset.ChipVisibility;
        (Chip Chip, Txt Label, Func<bool>? Get, Action<bool>? Set)[] entries =
        {
            (new Chip { Kind = ChipKind.Mitigation, Scope = Scope.All, Text = "20" }, Txt.LegendMitAll,
                () => vis.Mitigation, x => vis.Mitigation = x),
            (new Chip { Kind = ChipKind.Mitigation, Split = true, PhysValue = 28, MagValue = 10 }, Txt.LegendMitSplit,
                () => vis.Mitigation, x => vis.Mitigation = x),
            (new Chip { Kind = ChipKind.DamageUp, Scope = Scope.All, Text = "10" }, Txt.LegendDmgAll,
                () => vis.DamageUp, x => vis.DamageUp = x),
            (new Chip { Kind = ChipKind.DamageUp, Split = true, PhysValue = 10, MagValue = 5 }, Txt.LegendDmgSplit,
                () => vis.DamageUp, x => vis.DamageUp = x),
            (new Chip { Kind = ChipKind.Crit, Text = "10" }, Txt.LegendCrit,
                () => vis.Crit, x => vis.Crit = x),
            (new Chip { Kind = ChipKind.DirectHit, Text = "10" }, Txt.LegendDh,
                () => vis.DirectHit, x => vis.DirectHit = x),
            (new Chip { Kind = ChipKind.CritDh, CritValue = 10, DhValue = 10 }, Txt.LegendCritDh,
                () => vis.CritDh, x => vis.CritDh = x),
            (new Chip { Kind = ChipKind.Guaranteed, Guaranteed = true, GuaranteedCrit = true,
                Text = T(Txt.ChipGuaranteedC) }, Txt.LegendGuaranteed,
                () => vis.Guaranteed, x => vis.Guaranteed = x),
            (new Chip { Kind = ChipKind.Guaranteed, Guaranteed = true, GuaranteedDh = true,
                Text = T(Txt.ChipGuaranteedD) }, Txt.LegendGuaranteedDh,
                () => vis.Guaranteed, x => vis.Guaranteed = x),
            (new Chip { Kind = ChipKind.Guaranteed, Guaranteed = true, GuaranteedCrit = true, GuaranteedDh = true,
                Text = T(Txt.ChipGuaranteedCd) }, Txt.LegendGuaranteedCd,
                () => vis.Guaranteed, x => vis.Guaranteed = x),
            (new Chip { Kind = ChipKind.Invuln, Text = T(Txt.ChipInvuln) }, Txt.LegendInvuln,
                () => vis.Invuln, x => vis.Invuln = x),
            (new Chip { Kind = ChipKind.InvulnPre, Text = T(Txt.ChipInvulnPre) }, Txt.LegendInvulnPre,
                () => vis.InvulnPre, x => vis.InvulnPre = x),
            (new Chip { Kind = ChipKind.EnemyDebuff, Scope = Scope.All, Text = "10" }, Txt.LegendEnemyDebuff,
                () => vis.EnemyDebuff, x => vis.EnemyDebuff = x),
            (new Chip { Kind = ChipKind.Medicine, Text = T(Txt.ChipMedicine) }, Txt.LegendMedicine,
                () => vis.Medicine, x => vis.Medicine = x),
            (new Chip { Kind = ChipKind.Mitigation, Scope = Scope.All, Text = "28", EnemyMark = true }, Txt.LegendEnemyMark,
                null, null),
            (new Chip { Kind = ChipKind.Mitigation, Scope = Scope.All, Text = "20", ConditionalMark = true }, Txt.LegendConditional,
                null, null),
            (new Chip { Kind = ChipKind.Unknown, Text = "?" }, Txt.LegendUnknown,
                () => vis.Unknown, x => vis.Unknown = x),
            // Annotation rows (no switch): remaining gauge + highlight.
            // Gauge sample animates on a 20s cycle (decision 36).
            (new Chip { Kind = ChipKind.Mitigation, Scope = Scope.All, Text = "20",
                Times = LegendSampleTimes() }, Txt.LegendRemainingBar, null, null),
            (new Chip { Kind = ChipKind.DamageUp, Scope = Scope.All, Text = "30",
                HighlightLevel = 3 }, Txt.LegendHighlight, null, null),
        };
        foreach (var (chip, label, get, set) in entries)
        {
            float avail = ImGui.GetContentRegionAvail().X;
            var pos = ImGui.GetCursorScreenPos();
            var size = Overlay.ChipSize(chip, scale);
            bool gaugeRow = preset.ShowRemainingBar && chip.Times.Count > 0;
            Overlay.DrawChip(dl, chip, pos, scale,
                preset.ChipBackgroundAlpha, preset.ShowRemainingBar,
                gaugeRow ? _legendGauge : null, preset.ColorPalette);
            ImGui.Dummy(new Vector2(size.X + 8f,
                size.Y + (gaugeRow ? Overlay.GaugeHeight(scale) : 0f)));
            ImGui.SameLine();
            ImGui.TextUnformatted(T(label));
            if (get != null && set != null)
            {
                ImGui.SameLine(Math.Max(avail - 80f, size.X + 16f));
                bool v = get();
                if (ImGui.Checkbox($"{T(Txt.LegendShow)}##{label}", ref v))
                { set(v); cfg.Save(); }
            }
        }
    }

    // Target/excluded list (decisions 27/28): grouped by job at load
    // (Plugin.TableGroups); only the open job's rows are drawn, and
    // nothing is drawn while another tab is selected, so combat
    // overlay cost is unaffected.
    private void DrawTableList()
    {
        var table = _plugin.Table;
        WrapText(string.Format(T(Txt.TableListHeader),
            table.TableVersion, table.VerifiedPatch,
            table.Entries.Count, table.IgnoreList.Count));
        foreach (var group in _plugin.TableGroups)
        {
            string job = group.Job == TableList.CommonJob ? T(Txt.CommonJob) : group.Job;
            string header = string.Format(T(Txt.JobGroupHeader),
                job, group.Included.Count, group.Excluded.Count);
            if (!ImGui.CollapsingHeader($"{header}##{group.Job}")) continue;
            // Color split (decision 28): target = bright mint,
            // excluded = gray, headings stronger than rows. All
            // readable on the dark window background.
            if (group.Included.Count > 0)
            {
                WrapTextColored(T(Txt.IncludedHeader), new Vector4(0.35f, 1f, 0.55f, 1f));
                foreach (var row in group.Included)
                    WrapTextColored($"  {row.Name} — {row.Effect}",
                        new Vector4(0.75f, 1f, 0.82f, 1f));
            }
            if (group.Excluded.Count > 0)
            {
                WrapTextColored(T(Txt.ExcludedHeader), new Vector4(0.72f, 0.72f, 0.72f, 1f));
                foreach (var row in group.Excluded)
                    WrapTextColored($"  {row.Name} — {row.Effect}",
                        new Vector4(0.58f, 0.58f, 0.58f, 1f));
            }
        }
    }

    private static void OffsetRow(string label, float value, Action<float> set,
        Configuration cfg, float min = -400f, float max = 400f)
    {
        float f = value;
        ImGui.SetNextItemWidth(220f);
        if (ImGui.SliderFloat(label, ref f, min, max, "%.0f")) { set(f); cfg.Save(); }
        ImGui.SameLine();
        f = value;
        ImGui.SetNextItemWidth(90f);
        if (ImGui.InputFloat($"##{label}", ref f, 1f, 10f, "%.0f")) { set(f); cfg.Save(); }
    }
}

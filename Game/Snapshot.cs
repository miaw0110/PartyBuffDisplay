using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PartyBuffDisplay.Core;

namespace PartyBuffDisplay.Game;

// One frame of read-only game state shared by the debug window and the
// overlay. All FFXIVClientStructs access is confined to this file,
// read-only, with null/range checks; anything unexpected yields no
// geometry (overlay draws nothing) rather than a guess.
public sealed class RawStatus
{
    public uint StatusId;
    public float Remaining;
    public int Param;
    public uint SourceId;
}

public sealed class MemberSnap
{
    public string Name = "";
    public uint JobId;
    public uint EntityId;
    public bool IsSelf;
    public MemberResult Result = new();
    public List<string> RawLines = new();
    public List<RawStatus> RawStatuses = new(); // decision 41 copy
    public Vector2 RowPos;      // screen coords of the party-list row
    public Vector2 RowSize;
    public bool HasRow;
    public int RowIndex = -1;   // party-list display row 0-7 (Q18 offsets)
}

public sealed class EnemySnap
{
    public string Name = "";
    public uint EntityId;
    public List<TableEntry> Debuffs = new();
    public List<float> DebuffRemaining = new(); // aligned with Debuffs (Q30)
    public List<uint> DebuffSourceIds = new();  // aligned, decision 39
    public List<uint> RawIds = new();
    public Vector2 RowPos;
    public Vector2 RowSize;
    public bool HasRow;
}

public sealed class Snapshot
{
    public List<MemberSnap> Members = new();
    public List<EnemySnap> Enemies = new();
    public int EnemyCount;        // enemy-list count this frame
    public int StableEnemyCount;  // after flicker guard (Q2)
    public bool IsSolo;           // no party entries, built from LocalPlayer (Q32)
    public bool PartyAddonVisible;
    public float PartyRowSpacing; // addon row height * scale
    public bool EnemyAddonVisible;
    public List<string> Calibration = new();
    // Active job preset (decision 40), duty/combat context and
    // unknown occurrences for the copy report (decision 41).
    public int ActivePresetIndex;
    public bool InDuty;
    public bool InCombat;
    public List<UnknownOccurrence> UnknownOccurrences = new();
}

public static class SnapshotBuilder
{
    private static readonly HashSet<uint> TankJobs = new() { 19, 21, 32, 37 };

    private static bool Sane(float v) => float.IsFinite(v) && v > -10000f && v < 20000f;

    // Pointer sanity before any dereference: stale/uninitialized
    // component slots can hold small integers or misaligned values
    // (2026-12-15 crash attacking several enemies at once).
    private static unsafe bool SanePtr(void* p)
    {
        nint v = (nint)p;
        return v > 0x10000 && (v & 7) == 0;
    }

    // Enemy-row geometry is only read once the enemy count has
    // been unchanged for a few frames, so freshly added rows
    // whose components are not built yet are never dereferenced.
    private static int _lastEnemyCount = -1;
    private static int _enemyCountStableFrames;

    // Node screen position: ScreenX/ScreenY first (unverified that they
    // equal ImGui coords; calibration dump records both candidates),
    // fallback to addon position + local node position * addon scale.
    private static unsafe bool NodeGeometry(AtkResNode* node, AtkUnitBase* addon,
        out Vector2 pos, out Vector2 size, out string dump)
    {
        pos = default; size = default; dump = "";
        if (!SanePtr(node) || !SanePtr(addon)) return false;
        // The node must be a member of the addon's own node list.
        // Comparing pointer values only: a stale/garbage node
        // pointer is rejected without dereferencing it
        // (2026-12-15, repeated crash with several enemies).
        var uld = &addon->UldManager;
        if (!SanePtr(uld->NodeList)) return false;
        int nodeCount = uld->NodeListCount;
        if (nodeCount <= 0 || nodeCount > 1024) return false;
        bool member = false;
        for (int i = 0; i < nodeCount; i++)
            if (uld->NodeList[i] == node) { member = true; break; }
        if (!member) return false;
        float scale = addon->Scale;
        if (!Sane(scale) || scale <= 0f || scale > 10f) scale = 1f;
        dump = $"nodeXY=({node->X:F1},{node->Y:F1}) screenXY=({node->ScreenX:F1},{node->ScreenY:F1}) " +
               $"wh=({node->Width},{node->Height}) nodeScale=({node->ScaleX:F2},{node->ScaleY:F2})";
        if (Sane(node->ScreenX) && Sane(node->ScreenY) &&
            (node->ScreenX != 0f || node->ScreenY != 0f))
            pos = new Vector2(node->ScreenX, node->ScreenY);
        else if (Sane(node->X) && Sane(node->Y))
            pos = new Vector2(addon->X + node->X * scale, addon->Y + node->Y * scale);
        else
            return false;
        float w = node->Width * Math.Max(node->ScaleX, 0.01f) * scale;
        float h = node->Height * Math.Max(node->ScaleY, 0.01f) * scale;
        size = new Vector2(Sane(w) ? w : 0f, Sane(h) ? h : 0f);
        return true;
    }

    // Find the component node for a component pointer without
    // dereferencing the component itself: freshly added enemy
    // rows can hold stale/freed component pointers, and reading
    // OwnerNode through one is an AccessViolation (2026-12-19
    // crash with ~9 enemies at once). Only nodes from the
    // addon's own node list are dereferenced.
    private static unsafe AtkResNode* NodeForComponent(
        AtkUnitBase* addon, void* component)
    {
        if (!SanePtr(addon) || !SanePtr(component)) return null;
        var uld = &addon->UldManager;
        if (!SanePtr(uld->NodeList)) return null;
        int nodeCount = uld->NodeListCount;
        if (nodeCount <= 0 || nodeCount > 1024) return null;
        for (int i = 0; i < nodeCount; i++)
        {
            var node = uld->NodeList[i];
            if (!SanePtr(node)) continue;
            var compNode = node->GetAsAtkComponentNode();
            if (compNode != null && compNode->Component == component)
                return node;
        }
        return null;
    }

    public static unsafe Snapshot Build(Plugin plugin)
    {
        var cfg = plugin.Config;
        var snap = new Snapshot();
        var cal = snap.Calibration;

        // --- Enemies from the enemy list (Q2), replacing stage-1 scan ---
        var enemyAddon = Plugin.GameGui.GetAddonByName<AddonEnemyList>("_EnemyList");
        var enemyArray = EnemyListNumberArray.Instance();
        int enemyCount = 0;
        if (enemyAddon != null)
        {
            snap.EnemyAddonVisible = enemyAddon->IsVisible;
            enemyCount = enemyAddon->EnemyCount;
            cal.Add($"_EnemyList visible={snap.EnemyAddonVisible} pos=({enemyAddon->X},{enemyAddon->Y}) " +
                    $"scale={enemyAddon->Scale:F2} enemyCount={enemyCount}");
        }
        else cal.Add("_EnemyList addon not found");
        if (enemyCount < 0 || enemyCount > 8) enemyCount = 0;
        snap.EnemyCount = enemyCount;
        if (enemyCount == _lastEnemyCount) _enemyCountStableFrames++;
        else { _lastEnemyCount = enemyCount; _enemyCountStableFrames = 0; }
        bool enemyRowsReady = _enemyCountStableFrames >= 10;

        for (int i = 0; i < enemyCount; i++)
        {
            var es = new EnemySnap();
            int entityId = 0;
            if (enemyArray != null && i < enemyArray->Enemies.Length)
                entityId = enemyArray->Enemies[i].EntityId;
            es.EntityId = entityId > 0 ? (uint)entityId : 0;
            if (es.EntityId != 0 &&
                Plugin.ObjectTable.SearchByEntityId(es.EntityId) is IBattleChara bc)
            {
                es.Name = bc.Name.ToString();
                foreach (var st in bc.StatusList)
                {
                    if (st == null || st.StatusId == 0) continue;
                    es.RawIds.Add(st.StatusId);
                    if (plugin.TableById.TryGetValue(st.StatusId, out var entries))
                        foreach (var e in entries)
                            if (e.IsEnemyDebuff)
                            {
                                es.Debuffs.Add(e);
                                es.DebuffRemaining.Add(st.RemainingTime);
                                es.DebuffSourceIds.Add(st.SourceId);
                            }
                }
            }
            // Enemy row geometry via the button component array.
            // shortcut: EnemyOneComponent array semantics unverified;
            // calibration dump shows whether rows line up.
            if (enemyRowsReady && enemyAddon != null && enemyAddon->IsVisible
                && SanePtr(enemyAddon->EnemyOneComponent))
            {
                var btn = enemyAddon->EnemyOneComponent[i];
                var btnNode = NodeForComponent(
                    (AtkUnitBase*)enemyAddon, btn);
                if (btnNode != null)
                    es.HasRow = NodeGeometry(btnNode,
                        (AtkUnitBase*)enemyAddon, out es.RowPos, out es.RowSize, out var dump);
                cal.Add($"enemy[{i}] entity={es.EntityId} name={es.Name} hasRow={es.HasRow} " +
                        $"pos=({es.RowPos.X:F1},{es.RowPos.Y:F1}) size=({es.RowSize.X:F1},{es.RowSize.Y:F1})");
            }
            snap.Enemies.Add(es);
        }
        snap.StableEnemyCount = plugin.Branch.Update(enemyCount, Environment.TickCount64);

        // --- Party members (Dalamud API) ---
        uint selfId = Plugin.ObjectTable.LocalPlayer?.EntityId ?? 0;
        // Active preset from the local player's job (decision 40);
        // class jobs map to their job, unknown = preset 1.
        uint selfJobId = Plugin.ObjectTable.LocalPlayer?.ClassJob.RowId ?? 0;
        snap.ActivePresetIndex =
            Presets.PresetIndexForJob(selfJobId, cfg.JobPreset);
        var preset = cfg.Presets[snap.ActivePresetIndex];
        snap.InDuty = Plugin.Condition[ConditionFlag.BoundByDuty];
        snap.InCombat = Plugin.Condition[ConditionFlag.InCombat];
        var opt = new CalcOptions
        {
            IncludeTankMastery = preset.IncludeTankMastery,
            SynergyOnly = preset.SynergyOnly,
            EnemyCount = snap.StableEnemyCount,
            SingleEnemyDebuffs = snap.StableEnemyCount == 1 && snap.Enemies.Count == 1
                ? snap.Enemies[0].Debuffs : new List<TableEntry>(),
            SingleEnemyDebuffRemaining = snap.StableEnemyCount == 1 && snap.Enemies.Count == 1
                ? snap.Enemies[0].DebuffRemaining : new List<float>(),
            SingleEnemyDebuffSourceIds = snap.StableEnemyCount == 1 && snap.Enemies.Count == 1
                ? snap.Enemies[0].DebuffSourceIds : new List<uint>(),
            IgnoreIds = plugin.IgnoreIds,
        };

        foreach (var member in Plugin.PartyList)
        {
            if (member == null) continue;
            var ms = new MemberSnap
            {
                Name = member.Name.ToString(),
                JobId = member.ClassJob.RowId,
                EntityId = member.EntityId,
                IsSelf = selfId != 0 && member.EntityId == selfId,
            };
            var input = new MemberInput { IsTank = TankJobs.Contains(ms.JobId) };
            foreach (var st in member.Statuses)
            {
                if (st == null || st.StatusId == 0) continue;
                input.StatusIds.Add(st.StatusId);
                input.RemainingTimes.Add(st.RemainingTime);
                input.SourceIds.Add(st.SourceId);
                input.Params.Add(st.Param);
                ms.RawStatuses.Add(new RawStatus
                {
                    StatusId = st.StatusId, Remaining = st.RemainingTime,
                    Param = st.Param, SourceId = st.SourceId,
                });
                ms.RawLines.Add($"{st.StatusId} rem={st.RemainingTime:F1} src={st.SourceId} param={st.Param}");
            }
            ms.Result = Calculator.Calculate(input, plugin.TableById, opt);
            plugin.LogUnknownOnce(ms.Result.UnknownStatusIds);
            snap.Members.Add(ms);
        }

        // A party list containing only yourself is solo too: the
        // HUD shows your own row in the field, and the solo
        // display switch must govern that chip as well.
        if (snap.Members.Count == 1 && snap.Members[0].IsSelf)
            snap.IsSolo = true;

        // Solo fallback: no party list entries but a local player exists.
        // Row geometry may still come from the addon; if not, overlay
        // draws nothing outside preview mode (safe side).
        if (snap.Members.Count == 0 && Plugin.ObjectTable.LocalPlayer is IBattleChara self)
        {
            snap.IsSolo = true;
            var ms = new MemberSnap
            {
                Name = self.Name.ToString(),
                JobId = self.ClassJob.RowId,
                EntityId = self.EntityId,
                IsSelf = true,
                RowIndex = 0,
            };
            var input = new MemberInput { IsTank = TankJobs.Contains(ms.JobId) };
            foreach (var st in self.StatusList)
            {
                if (st == null || st.StatusId == 0) continue;
                input.StatusIds.Add(st.StatusId);
                input.RemainingTimes.Add(st.RemainingTime);
                input.SourceIds.Add(st.SourceId);
                input.Params.Add(st.Param);
                ms.RawStatuses.Add(new RawStatus
                {
                    StatusId = st.StatusId, Remaining = st.RemainingTime,
                    Param = st.Param, SourceId = st.SourceId,
                });
                ms.RawLines.Add($"{st.StatusId} rem={st.RemainingTime:F1} src={st.SourceId} param={st.Param}");
            }
            ms.Result = Calculator.Calculate(input, plugin.TableById, opt);
            plugin.LogUnknownOnce(ms.Result.UnknownStatusIds);
            snap.Members.Add(ms);
            cal.Add("solo fallback: member built from LocalPlayer");
        }

        // Unknown occurrences for the copy report (decision 41):
        // member/solo owners only, no character names.
        foreach (var ms in snap.Members)
        {
            if (ms.Result.UnknownStatusIds.Count == 0) continue;
            var unknown = new HashSet<uint>(ms.Result.UnknownStatusIds);
            foreach (var raw in ms.RawStatuses)
                if (unknown.Contains(raw.StatusId))
                    snap.UnknownOccurrences.Add(new UnknownOccurrence
                    {
                        StatusId = raw.StatusId, JobId = ms.JobId,
                        IsSelf = ms.IsSelf, Remaining = raw.Remaining,
                        Param = raw.Param,
                    });
        }

        // --- Party row geometry + identity matching ---
        var partyAddon = Plugin.GameGui.GetAddonByName<AddonPartyList>("_PartyList");
        var partyArray = PartyListNumberArray.Instance();
        if (partyAddon == null)
        {
            cal.Add("_PartyList addon not found");
            return snap;
        }
        snap.PartyAddonVisible = partyAddon->IsVisible;
        float partyScale = partyAddon->Scale;
        if (!Sane(partyScale) || partyScale <= 0f || partyScale > 10f)
            partyScale = 1f;
        snap.PartyRowSpacing = partyAddon->RowHeight * partyScale;
        int memberCount = partyAddon->MemberCount;
        cal.Add($"_PartyList visible={snap.PartyAddonVisible} pos=({partyAddon->X},{partyAddon->Y}) " +
                $"scale={partyAddon->Scale:F2} memberCount={memberCount} rowHeight={partyAddon->RowHeight} " +
                $"trustCount={partyAddon->TrustCount} alliance={Plugin.PartyList.IsAlliance}");
        if (memberCount < 0 || memberCount > 8) memberCount = 0;

        var byEntity = new Dictionary<uint, MemberSnap>();
        foreach (var ms in snap.Members)
            if (ms.EntityId != 0) byEntity[ms.EntityId] = ms;

        for (int i = 0; i < memberCount; i++)
        {
            ref var row = ref partyAddon->PartyMembers[i];
            uint entityId = 0;
            int displayRow = -1;
            if (partyArray != null && i < partyArray->PartyMembers.Length)
            {
                entityId = partyArray->PartyMembers[i].EntityId;
                displayRow = partyArray->PartyMembers[i].DisplayRow;
            }
            MemberSnap? ms = null;
            string matched = "none";
            if (entityId != 0 && byEntity.TryGetValue(entityId, out var found))
            { ms = found; matched = "entityId"; }
            else if (i < snap.Members.Count)
            { ms = snap.Members[i]; matched = "index-fallback"; }

            var comp = snap.PartyAddonVisible ? row.PartyMemberComponent : null;
            bool has = false;
            Vector2 pos = default, size = default;
            string dump = "no component";
            var compNode = NodeForComponent(
                (AtkUnitBase*)partyAddon, comp);
            if (compNode != null)
                has = NodeGeometry(compNode,
                    (AtkUnitBase*)partyAddon, out pos, out size, out dump);
            cal.Add($"party[{i}] entity={entityId} displayRow={displayRow} addonDisplayRow={row.DisplayRow} " +
                    $"matched={matched} name={ms?.Name} hasRow={has} pos=({pos.X:F1},{pos.Y:F1}) " +
                    $"size=({size.X:F1},{size.Y:F1}) {dump}");
            if (ms != null && ms.RowIndex < 0) ms.RowIndex = i;
            if (ms != null && has && !ms.HasRow)
            {
                ms.RowPos = pos;
                ms.RowSize = size;
                ms.HasRow = true;
            }
        }
        return snap;
    }

    // Overlay visibility gates (Q8, Q10): PvP out, HUD hidden out,
    // cutscene out, party addon hidden out; combat/duty per config.
    // Preview mode bypasses combat/duty/addon gates for alignment,
    // but never PvP.
    public static bool OverlayVisible(Plugin plugin, Snapshot snap)
    {
        // Combination logic is Core.DisplayGate (decision 42 adds
        // duty-only as an outer gate); this only reads game flags.
        var cfg = plugin.Config;
        bool cutscene = Plugin.Condition[ConditionFlag.WatchingCutscene]
            || Plugin.Condition[ConditionFlag.WatchingCutscene78]
            || Plugin.Condition[ConditionFlag.BetweenAreas];
        return DisplayGate.ShouldShow(
            cfg.OverlayEnabled, Plugin.ClientState.IsPvP, cfg.PreviewMode,
            Plugin.GameGui.GameUiHidden, snap.PartyAddonVisible,
            snap.IsSolo, !cfg.SoloHideOwnChip, cutscene,
            Plugin.Condition[ConditionFlag.InCombat],
            Plugin.Condition[ConditionFlag.BoundByDuty],
            cfg.OutsideDisplay ?? 1, cfg.DutyDisplay ?? 1);
    }
}

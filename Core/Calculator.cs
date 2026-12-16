using System;
using System.Collections.Generic;

namespace PartyBuffDisplay.Core;

// Pure calculation core. No Dalamud dependency, so it can be self-checked
// without the game.

public enum Category { Mitigation, DamageUp, CritRate, DirectHitRate, Invuln, InvulnPre, Medicine }
public enum Scope { Physical, Magical, All }

public sealed class TableEntry
{
    public uint? StatusId { get; set; }      // null = ID unconfirmed, never matched
    public string Name { get; set; } = "";
    public string Job { get; set; } = "";
    public Category Category { get; set; }
    public Scope Scope { get; set; } = Scope.All;
    public double Percent { get; set; }      // e.g. 10 means 10%
    public bool IsSynergy { get; set; }      // party-wide buff (vs self buff)
    public bool IsEnemyDebuff { get; set; }  // applied to enemy, not to member
    public bool Conditional { get; set; }    // value depends on condition
    // Guaranteed crit/DH (decision 19): only meaningful on CritRate /
    // DirectHitRate entries. Such entries do not add to the rate; they
    // set the guaranteed flag instead. Absent in old tables = false.
    public bool Guaranteed { get; set; }
    // Main-effect summary for the included/excluded list tab (table
    // v0.8.0+). Absent in old tables = "" and the list falls back to a
    // category summary, so old data never breaks the display.
    public string Effect { get; set; } = "";
    public string Note { get; set; } = "";
    public string Source { get; set; } = ""; // official job guide URL etc.
    public string IdConfidence { get; set; } = "unconfirmed"; // high/medium/low/unconfirmed
}

// Explicitly registered statuses unrelated to mitigation/damage/crit/DH/
// invuln (stances, FC actions, ...). Only listed ids are ignored, so a
// genuinely new buff still raises the unknown mark (spec Q12).
public sealed class IgnoreEntry
{
    public uint StatusId { get; set; }
    public string Name { get; set; } = "";
    // Job / main-effect summary (table v0.8.0+); absent = "" and the
    // list tab groups the row under 共通 with Reason as the summary.
    public string Job { get; set; } = "";
    public string Effect { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Source { get; set; } = "";
}

public sealed class StatusTable
{
    public string TableVersion { get; set; } = "";
    public string VerifiedPatch { get; set; } = "";
    public List<TableEntry> Entries { get; set; } = new();
    public List<IgnoreEntry> IgnoreList { get; set; } = new();

    public HashSet<uint> IgnoreIds()
    {
        var set = new HashSet<uint>();
        foreach (var e in IgnoreList) set.Add(e.StatusId);
        return set;
    }

    // One status can carry several effects (e.g. phys 5% + mag 10%),
    // so the map holds a list per id.
    public Dictionary<uint, List<TableEntry>> ById()
    {
        var map = new Dictionary<uint, List<TableEntry>>();
        foreach (var e in Entries)
        {
            if (!e.StatusId.HasValue) continue;
            if (!map.TryGetValue(e.StatusId.Value, out var list))
                map[e.StatusId.Value] = list = new List<TableEntry>();
            list.Add(e);
        }
        return map;
    }
}

public sealed class MemberInput
{
    public bool IsTank { get; set; }
    public List<uint> StatusIds { get; set; } = new();
    // Remaining seconds aligned with StatusIds (decision 30);
    // missing or <= 0 means permanent / unknown, no time bar.
    public List<float> RemainingTimes { get; set; } = new();
    // Applying entity / param aligned with StatusIds (decision 39
    // breakdown, decision 41 unknown report); missing = unknown.
    public List<uint> SourceIds { get; set; } = new();
    public List<int> Params { get; set; } = new();
}

public sealed class CalcOptions
{
    public bool IncludeTankMastery { get; set; } // default false (spec Q3)
    public bool SynergyOnly { get; set; }        // default false (spec Q4)
    public int EnemyCount { get; set; }          // enemies on enemy list (spec Q2)
    // Enemy debuff entries present on the single enemy. Only used when
    // EnemyCount == 1; with multiple enemies they are shown on enemy list.
    public List<TableEntry> SingleEnemyDebuffs { get; set; } = new();
    // Remaining seconds aligned with SingleEnemyDebuffs (decision 30).
    public List<float> SingleEnemyDebuffRemaining { get; set; } = new();
    // Applying entity aligned with SingleEnemyDebuffs (decision 39).
    public List<uint> SingleEnemyDebuffSourceIds { get; set; } = new();
    // Known-irrelevant status ids; they raise no unknown mark.
    public IReadOnlySet<uint> IgnoreIds { get; set; } = new HashSet<uint>();
}

// One timed constituent status feeding a chip gauge (decision 37):
// id + remaining seconds. The id lets the gauge tell a new
// application (reset to full) from an extension of the same status
// (戦嵐 extension, +30s combo bonus / +10s バーサク・原初の解放:
// extend the basis, do not reset to full).
public readonly struct TimedStatus
{
    public uint Id { get; }
    public float Remaining { get; }
    public TimedStatus(uint id, float remaining) { Id = id; Remaining = remaining; }
}

public sealed class MemberResult
{
    public double MitPhysical, MitMagical;   // percent, multiplicative
    public double DmgPhysical, DmgMagical;   // percent, multiplicative
    public double CritRate, DirectHitRate;  // points, additive (spec Q5)
    public bool Invuln, InvulnPre;
    public bool Medicine; // medicine buff present (decision 25); never added to damage %
    public bool GuaranteedCrit, GuaranteedDirectHit; // decision 19, not rate points
    public bool IncludesEnemyDebuff;         // mark: value includes enemy debuff
    // Conditional marks are per category (decision 19): a conditional
    // crit effect must not mark the mitigation chip, and vice versa.
    public bool ConditionalMit, ConditionalDmg, ConditionalCrit, ConditionalDh, ConditionalInvuln;
    public bool HasConditionalUnknown =>
        ConditionalMit || ConditionalDmg || ConditionalCrit || ConditionalDh || ConditionalInvuln;
    public List<uint> UnknownStatusIds { get; } = new();
    // Remaining seconds of every timed status feeding each category
    // (decision 36): the gauge under a chip drains from the last
    // application to the last expiry, with a tick at each expiry.
    // Permanent statuses (<= 0) are not listed; empty = no gauge.
    public List<TimedStatus> MitTimes { get; } = new();
    public List<TimedStatus> DmgTimes { get; } = new();
    public List<TimedStatus> CritTimes { get; } = new();
    public List<TimedStatus> DhTimes { get; } = new();
    public List<TimedStatus> GuaranteedTimes { get; } = new();
    public List<TimedStatus> InvulnTimes { get; } = new();
    public List<TimedStatus> MedicineTimes { get; } = new();
    // Constituent effects for the hover breakdown (decision 39),
    // in application order. Synergy-only excluded effects and
    // unknown/ignored statuses are not listed.
    public List<BreakdownEntry> Breakdown { get; } = new();
}

public static class Calculator
{
    public static MemberResult Calculate(
        MemberInput member, IReadOnlyDictionary<uint, List<TableEntry>> table, CalcOptions opt)
    {
        double mitP = 1.0, mitM = 1.0, dmgP = 1.0, dmgM = 1.0;
        var r = new MemberResult();

        // One entry per status id: a phys/mag split status applies
        // twice and must not double-count (decisions 36/37).
        void Track(List<TimedStatus> slot, uint id, float remaining)
        {
            if (remaining <= 0f) return;
            for (int i = 0; i < slot.Count; i++)
                if (slot[i].Id == id)
                {
                    if (remaining > slot[i].Remaining)
                        slot[i] = new TimedStatus(id, remaining);
                    return;
                }
            slot.Add(new TimedStatus(id, remaining));
        }

        void Apply(TableEntry e, uint id, float remaining = -1f, uint sourceId = 0)
        {
            // Breakdown (decision 39): record every effect that
            // actually feeds a chip. Synergy-only exclusion is the
            // one skip, mirroring the value/mark logic below.
            bool synergyExcluded = e.Category == Category.DamageUp
                && opt.SynergyOnly && !e.IsSynergy && !e.IsEnemyDebuff;
            if (!synergyExcluded)
                r.Breakdown.Add(new BreakdownEntry
                {
                    StatusId = id, Name = e.Name, Category = e.Category,
                    Scope = e.Scope, Percent = e.Percent,
                    Remaining = remaining,
                    Conditional = e.Conditional && !e.Guaranteed,
                    Guaranteed = e.Guaranteed,
                    IsEnemyDebuff = e.IsEnemyDebuff, SourceId = sourceId,
                });
            // Guaranteed crit/DH (decision 19): separate from rate
            // addition, and never conditional-marked (the effect on the
            // covered actions is certain).
            if (e.Guaranteed && e.Category == Category.CritRate)
            { r.GuaranteedCrit = true; Track(r.GuaranteedTimes, id, remaining); return; }
            if (e.Guaranteed && e.Category == Category.DirectHitRate)
            { r.GuaranteedDirectHit = true; Track(r.GuaranteedTimes, id, remaining); return; }
            // Medicine (decision 25): presence flag only. Percent is 0
            // and it is not added to damage %, synergy-only does not
            // hide it, and it carries no conditional mark.
            if (e.Category == Category.Medicine)
            { r.Medicine = true; Track(r.MedicineTimes, id, remaining); return; }
            // Excluded by synergy-only: no value, and no conditional mark.
            if (synergyExcluded) return;
            if (e.Conditional)
            {
                switch (e.Category)
                {
                    case Category.Mitigation: r.ConditionalMit = true; break;
                    case Category.DamageUp: r.ConditionalDmg = true; break;
                    case Category.CritRate: r.ConditionalCrit = true; break;
                    case Category.DirectHitRate: r.ConditionalDh = true; break;
                    default: r.ConditionalInvuln = true; break;
                }
            }
            switch (e.Category)
            {
                case Category.Mitigation: Track(r.MitTimes, id, remaining); break;
                case Category.DamageUp: Track(r.DmgTimes, id, remaining); break;
                case Category.CritRate: Track(r.CritTimes, id, remaining); break;
                case Category.DirectHitRate: Track(r.DhTimes, id, remaining); break;
                case Category.Invuln:
                case Category.InvulnPre: Track(r.InvulnTimes, id, remaining); break;
            }
            double f = e.Percent / 100.0;
            switch (e.Category)
            {
                case Category.Mitigation:
                    if (e.Scope != Scope.Magical) mitP *= 1.0 - f;
                    if (e.Scope != Scope.Physical) mitM *= 1.0 - f;
                    break;
                case Category.DamageUp:
                    if (e.Scope != Scope.Magical) dmgP *= 1.0 + f;
                    if (e.Scope != Scope.Physical) dmgM *= 1.0 + f;
                    break;
                case Category.CritRate: r.CritRate += e.Percent; break;
                case Category.DirectHitRate: r.DirectHitRate += e.Percent; break;
                case Category.Invuln: r.Invuln = true; break;
                case Category.InvulnPre: r.InvulnPre = true; break;
            }
        }

        for (int i = 0; i < member.StatusIds.Count; i++)
        {
            uint id = member.StatusIds[i];
            float remaining = i < member.RemainingTimes.Count
                ? member.RemainingTimes[i] : -1f;
            uint sourceId = i < member.SourceIds.Count ? member.SourceIds[i] : 0;
            if (table.TryGetValue(id, out var entries))
                foreach (var e in entries) Apply(e, id, remaining, sourceId);
            else if (!opt.IgnoreIds.Contains(id)) r.UnknownStatusIds.Add(id);
        }

        // Spec Q2: single enemy -> fold its debuffs into member values.
        if (opt.EnemyCount == 1 && opt.SingleEnemyDebuffs.Count > 0)
        {
            for (int i = 0; i < opt.SingleEnemyDebuffs.Count; i++)
                Apply(opt.SingleEnemyDebuffs[i],
                    opt.SingleEnemyDebuffs[i].StatusId ?? 0,
                    i < opt.SingleEnemyDebuffRemaining.Count
                        ? opt.SingleEnemyDebuffRemaining[i] : -1f,
                    i < opt.SingleEnemyDebuffSourceIds.Count
                        ? opt.SingleEnemyDebuffSourceIds[i] : 0);
            r.IncludesEnemyDebuff = true;
        }

        if (member.IsTank && opt.IncludeTankMastery)
        {
            mitP *= 0.80; mitM *= 0.80; // tank mastery: flat 20%
            r.Breakdown.Add(new BreakdownEntry
            {
                Name = "タンクマスタリー", Category = Category.Mitigation,
                Scope = Scope.All, Percent = 20,
            });
        }

        r.MitPhysical = (1.0 - mitP) * 100.0;
        r.MitMagical = (1.0 - mitM) * 100.0;
        r.DmgPhysical = (dmgP - 1.0) * 100.0;
        r.DmgMagical = (dmgM - 1.0) * 100.0;
        return r;
    }
}


// Included/excluded list tab data (decision 27), grouped by job once
// at load so the tab costs nothing per frame beyond the open job.
// Rows with the same job+name (phys/mag split, candidate ids) merge
// into one line joining distinct effect summaries.
public sealed class TableListRow
{
    public string Name { get; set; } = "";
    public string Effect { get; set; } = "";
}

public sealed class TableJobGroup
{
    public string Job { get; set; } = "";
    public List<TableListRow> Included { get; } = new();
    public List<TableListRow> Excluded { get; } = new();
}

public static class TableList
{
    public const string CommonJob = "共通";

    // Fallback summary when the table has no effect text yet. Data
    // names/effects are Japanese regardless of UI language, so this
    // stays Japanese too.
    private static string Summarize(TableEntry e)
    {
        string scope = e.Scope switch
        {
            Scope.Physical => "物理", Scope.Magical => "魔法", _ => "全体",
        };
        string pct = e.Percent.ToString("0.#");
        string core = e.Category switch
        {
            Category.Mitigation => $"軽減 {pct}%（{scope}）",
            Category.DamageUp => $"与ダメージ +{pct}%（{scope}）",
            Category.CritRate => e.Guaranteed ? "クリティカル確定" : $"クリティカル発動率 +{pct}",
            Category.DirectHitRate => e.Guaranteed ? "ダイレクトヒット確定" : $"ダイレクトヒット発動率 +{pct}",
            Category.Invuln => "無敵",
            Category.InvulnPre => "無敵前段階",
            Category.Medicine => "薬品",
            _ => e.Category.ToString(),
        };
        return e.IsEnemyDebuff ? $"敵デバフ: {core}" : core;
    }

    public static List<TableJobGroup> Build(StatusTable table)
    {
        var order = new List<TableJobGroup>();
        var byJob = new Dictionary<string, TableJobGroup>();
        TableJobGroup Group(string job)
        {
            if (string.IsNullOrWhiteSpace(job)) job = CommonJob;
            if (!byJob.TryGetValue(job, out var g))
            {
                g = new TableJobGroup { Job = job };
                byJob[job] = g;
                order.Add(g);
            }
            return g;
        }
        static void Add(List<TableListRow> rows, string name, string effect)
        {
            foreach (var row in rows)
            {
                if (row.Name != name) continue;
                if (effect.Length > 0 && !row.Effect.Contains(effect))
                    row.Effect = row.Effect.Length > 0 ? row.Effect + " / " + effect : effect;
                return;
            }
            rows.Add(new TableListRow { Name = name, Effect = effect });
        }
        foreach (var e in table.Entries)
            Add(Group(e.Job).Included, e.Name,
                string.IsNullOrWhiteSpace(e.Effect) ? Summarize(e) : e.Effect);
        foreach (var e in table.IgnoreList)
            Add(Group(e.Job).Excluded, e.Name,
                string.IsNullOrWhiteSpace(e.Effect) ? e.Reason : e.Effect);
        // 共通 (medicine, food, unknown job) goes last; other jobs keep
        // first-appearance order.
        if (byJob.TryGetValue(CommonJob, out var common))
        {
            order.Remove(common);
            order.Add(common);
        }
        return order;
    }
}

// Spec Q2 flicker guard: only switch single/multi mode after the enemy
// count has been stable for the delay. Caller passes timestamps (ms).
public sealed class EnemyBranchState
{
    private readonly long _delayMs;
    private int _pendingCount = -1;
    private long _pendingSince;
    public int StableEnemyCount { get; private set; }

    public EnemyBranchState(long delayMs = 1000) => _delayMs = delayMs;

    public int Update(int enemyCount, long nowMs)
    {
        if (enemyCount != _pendingCount)
        {
            _pendingCount = enemyCount;
            _pendingSince = nowMs;
        }
        else if (nowMs - _pendingSince >= _delayMs)
        {
            StableEnemyCount = enemyCount;
        }
        return StableEnemyCount;
    }
}

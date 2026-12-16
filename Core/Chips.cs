using System;
using System.Collections.Generic;

namespace PartyBuffDisplay.Core;

// Pure chip-building logic for the overlay. No Dalamud dependency.
// Decisions 16/19/21/22 + icon redesign (decision 24): square number
// chips, category by color, physical/magical in ONE chip as two
// stacked rows (sword row over pentagram row; equal values collapse
// to one number under a shield / double chevron). Crit+DH rates
// present together merge into one left/right chip (decision 24);
// guaranteed crit/DH merge into one two-line chip (確定/C, 確定/D,
// 確定/CD; decision 29) and keep
// the other side's rate chip when only one side is guaranteed.
// Every chip kind has a show/hide switch in the legend tab
// (decision 26); a hidden chip is simply not built.
public enum ChipKind
{
    Mitigation, DamageUp, Crit, DirectHit, CritDh, Guaranteed,
    Invuln, InvulnPre, EnemyDebuff, Medicine, Unknown,
}

// Per-kind show/hide switches (decision 26), edited in the legend
// tab and saved in Configuration. This replaces the old ShowCritDh /
// ShowEnemyChips toggles; Configuration migrates those values in.
// Each switch controls that chip form only: e.g. Crit off + CritDh
// on still shows the combined chip when both rates are present, and
// hiding Guaranteed does not resurrect the guaranteed side's rate.
public sealed class ChipVisibility
{
    public bool Mitigation { get; set; } = true;
    public bool DamageUp { get; set; } = true;
    public bool Crit { get; set; } = true;
    public bool DirectHit { get; set; } = true;
    public bool CritDh { get; set; } = true;
    public bool Guaranteed { get; set; } = true;
    public bool Invuln { get; set; } = true;
    public bool InvulnPre { get; set; } = true;
    public bool EnemyDebuff { get; set; } = true;
    public bool Medicine { get; set; } = true;
    public bool Unknown { get; set; } // default hidden

    public bool Shows(ChipKind kind) => kind switch
    {
        ChipKind.Mitigation => Mitigation,
        ChipKind.DamageUp => DamageUp,
        ChipKind.Crit => Crit,
        ChipKind.DirectHit => DirectHit,
        ChipKind.CritDh => CritDh,
        ChipKind.Guaranteed => Guaranteed,
        ChipKind.Invuln => Invuln,
        ChipKind.InvulnPre => InvulnPre,
        ChipKind.EnemyDebuff => EnemyDebuff,
        ChipKind.Medicine => Medicine,
        ChipKind.Unknown => Unknown,
        _ => true,
    };
}

public sealed class Chip
{
    public ChipKind Kind { get; set; }
    public Scope Scope { get; set; } = Scope.All; // glyph for single chips
    public int Value { get; set; }
    public string Text { get; set; } = "";
    public bool Split { get; set; }        // two rows: physical over magical
    public int PhysValue { get; set; }
    public int MagValue { get; set; }
    public int CritValue { get; set; }     // CritDh chip: left half
    public int DhValue { get; set; }       // CritDh chip: right half
    public bool EnemyMark { get; set; }       // value includes enemy debuff (Q2)
    public bool ConditionalMark { get; set; } // conditional value assumed (Q11)
    public bool Guaranteed { get; set; }      // guaranteed crit/DH chip (filled)
    public bool GuaranteedCrit { get; set; }
    public bool GuaranteedDh { get; set; }
    // Timed constituent statuses feeding this chip (decisions
    // 36/37); empty = permanent only, no gauge.
    public List<TimedStatus> Times { get; set; } = new();
    // Attack-buff threshold highlight level 0-3 (decision 31).
    public int HighlightLevel { get; set; }
    public bool Blink { get; set; } // frame blinks (crit/DH active)
    // Constituent effects for the hover breakdown (decision 39).
    public List<BreakdownEntry> Breakdown { get; set; } = new();
}

public sealed class ChipOptions
{
    public bool AlwaysSplitMit { get; set; }
    public bool AlwaysSplitDmg { get; set; }
    // Crit/DH display: 0=hidden (default, attack frame blinks),
    // 1=separate chips, 2=combined chip, 3=larger value only.
    public int CritDhMode { get; set; }
    public bool English { get; set; }
    public ChipVisibility Visibility { get; set; } = new();
    // Attack highlight thresholds in percent (decision 31).
    public bool AttackHighlight { get; set; } = true;
    public float Highlight1 { get; set; } = 10f;
    public float Highlight2 { get; set; } = 20f;
    public float Highlight3 { get; set; } = 30f;
    // Chip kind order (decision 34); null/invalid = default order.
    public int[]? Order { get; set; }
}

public static class Chips
{
    private static int Round(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    // Default chip order (decision 34). EnemyDebuff chips live on the
    // enemy list, so they are not part of the party-chip order.
    public static readonly ChipKind[] DefaultOrder =
    {
        ChipKind.Mitigation, ChipKind.DamageUp, ChipKind.Guaranteed,
        ChipKind.CritDh, ChipKind.Crit, ChipKind.DirectHit,
        ChipKind.Invuln, ChipKind.InvulnPre, ChipKind.Medicine,
        ChipKind.Unknown,
    };

    // Repair a saved/imported order into a permutation of DefaultOrder:
    // keep valid kinds in saved order, append missing ones (decision 34).
    public static int[] NormalizeOrder(int[]? order)
    {
        var result = new List<int>();
        if (order != null)
            foreach (int k in order)
                if (Enum.IsDefined(typeof(ChipKind), k)
                    && (ChipKind)k != ChipKind.EnemyDebuff
                    && !result.Contains(k))
                    result.Add(k);
        foreach (var kind in DefaultOrder)
            if (!result.Contains((int)kind)) result.Add((int)kind);
        return result.ToArray();
    }


    // Attack highlight level (decision 31): 0 below threshold 1,
    // then 1/2/3 at each threshold. Value is the larger of phys/mag.
    public static int HighlightLevelFor(double value, ChipOptions opt)
    {
        if (!opt.AttackHighlight) return 0;
        if (value >= opt.Highlight3) return 3;
        if (value >= opt.Highlight2) return 2;
        if (value >= opt.Highlight1) return 1;
        return 0;
    }

    // Merge constituent statuses of two categories (guaranteed chip,
    // crit+DH chip), one entry per status id like Calculator does.
    private static List<TimedStatus> MergeTimes(params List<TimedStatus>[] lists)
    {
        var merged = new List<TimedStatus>();
        foreach (var list in lists)
            foreach (var t in list)
            {
                bool dup = false;
                for (int i = 0; i < merged.Count; i++)
                    if (merged[i].Id == t.Id)
                    {
                        if (t.Remaining > merged[i].Remaining) merged[i] = t;
                        dup = true; break;
                    }
                if (!dup) merged.Add(t);
            }
        return merged;
    }

    // One chip total: equal phys/mag collapses to a single number
    // unless alwaysSplit, which forces the two rows.
    private static void AddSplit(List<Chip> chips, ChipKind kind,
        double phys, double mag, bool alwaysSplit,
        bool enemyMark, bool conditionalMark,
        List<TimedStatus>? times = null, int highlightLevel = 0,
        List<BreakdownEntry>? breakdown = null)
    {
        int p = Round(phys), m = Round(mag);
        if (p == 0 && m == 0) return; // Q1: 0% category hidden
        if (!alwaysSplit || p == m)
        {
            int v = Math.Max(p, m);
            chips.Add(new Chip { Kind = kind, Scope = Scope.All, Value = v, Text = v.ToString(),
                EnemyMark = enemyMark, ConditionalMark = conditionalMark,
                Times = times ?? new List<TimedStatus>(), HighlightLevel = highlightLevel,
                Breakdown = breakdown ?? new List<BreakdownEntry>() });
            return;
        }
        chips.Add(new Chip { Kind = kind, Split = true, PhysValue = p, MagValue = m,
            EnemyMark = enemyMark, ConditionalMark = conditionalMark,
            Times = times ?? new List<TimedStatus>(), HighlightLevel = highlightLevel,
            Breakdown = breakdown ?? new List<BreakdownEntry>() });
    }

    // Breakdown entries of the given categories (decision 39).
    private static List<BreakdownEntry> BreakdownFor(
        MemberResult r, params Category[] categories)
    {
        var list = new List<BreakdownEntry>();
        foreach (var e in r.Breakdown)
            foreach (var c in categories)
                if (e.Category == c) { list.Add(e); break; }
        return list;
    }

    public static List<Chip> Build(MemberResult r, ChipOptions opt)
    {
        var vis = opt.Visibility ?? new ChipVisibility();
        var chips = new List<Chip>();
        // Conditional marks are per category (decision 19).
        if (vis.Mitigation)
            AddSplit(chips, ChipKind.Mitigation, r.MitPhysical, r.MitMagical,
                opt.AlwaysSplitMit, r.IncludesEnemyDebuff, r.ConditionalMit,
                r.MitTimes, 0, BreakdownFor(r, Category.Mitigation));
        if (vis.DamageUp)
            AddSplit(chips, ChipKind.DamageUp, r.DmgPhysical, r.DmgMagical,
                false, false, r.ConditionalDmg, r.DmgTimes,
                HighlightLevelFor(Math.Max(r.DmgPhysical, r.DmgMagical), opt),
                BreakdownFor(r, Category.DamageUp));

        // Guaranteed (entry flag or additive rate >= 100) replaces
        // that side's rate chip; the other side's rate stays
        // (decisions 19/21). Both guaranteed = 確定/CD chip only.
        bool gCrit = r.GuaranteedCrit || r.CritRate >= 100;
        bool gDh = r.GuaranteedDirectHit || r.DirectHitRate >= 100;
        if ((gCrit || gDh) && vis.Guaranteed && opt.CritDhMode != 0)
            chips.Add(new Chip
            {
                Kind = ChipKind.Guaranteed, Guaranteed = true,
                GuaranteedCrit = gCrit, GuaranteedDh = gDh,
                Text = Texts.Get(opt.English,
                    gCrit && gDh ? Txt.ChipGuaranteedCd
                    : gCrit ? Txt.ChipGuaranteedC : Txt.ChipGuaranteedD),
                // Only an additive-MAX side can carry a conditional
                // mark; guaranteed entries never do (decision 19).
                ConditionalMark = (!r.GuaranteedCrit && r.CritRate >= 100 && r.ConditionalCrit)
                               || (!r.GuaranteedDirectHit && r.DirectHitRate >= 100 && r.ConditionalDh),
                Times = MergeTimes(
                    gCrit ? (r.GuaranteedCrit ? r.GuaranteedTimes : r.CritTimes) : new List<TimedStatus>(),
                    gDh ? (r.GuaranteedDirectHit ? r.GuaranteedTimes : r.DhTimes) : new List<TimedStatus>()),
                Breakdown = r.Breakdown.FindAll(e => e.Guaranteed
                    || (!r.GuaranteedCrit && r.CritRate >= 100 && e.Category == Category.CritRate)
                    || (!r.GuaranteedDirectHit && r.DirectHitRate >= 100 && e.Category == Category.DirectHitRate)),
            });

        // Remaining rates: both present = one left/right chip
        // (decision 24); one present (or combined switched off) =
        // single chips per their own switches.
        int crit = gCrit ? 0 : Round(r.CritRate);
        int dh = gDh ? 0 : Round(r.DirectHitRate);
        if (opt.CritDhMode == 2 && crit > 0 && dh > 0 && vis.CritDh)
            chips.Add(new Chip
            {
                Kind = ChipKind.CritDh, CritValue = crit, DhValue = dh,
                ConditionalMark = r.ConditionalCrit || r.ConditionalDh,
                Times = MergeTimes(r.CritTimes, r.DhTimes),
                Breakdown = BreakdownFor(r, Category.CritRate, Category.DirectHitRate)
                    .FindAll(e => !e.Guaranteed),
            });
        else if (opt.CritDhMode == 3 && (crit > 0 || dh > 0))
        {
            bool critWins = crit >= dh;
            chips.Add(new Chip
            {
                Kind = critWins ? ChipKind.Crit : ChipKind.DirectHit,
                Value = Math.Max(crit, dh), Text = Math.Max(crit, dh).ToString(),
                ConditionalMark = critWins ? r.ConditionalCrit : r.ConditionalDh,
                Times = critWins ? r.CritTimes : r.DhTimes,
                Breakdown = BreakdownFor(r, critWins ? Category.CritRate : Category.DirectHitRate)
                    .FindAll(e => !e.Guaranteed),
            });
        }
        else if (opt.CritDhMode == 1 || opt.CritDhMode == 2)
        {
            if (crit > 0 && vis.Crit)
                chips.Add(new Chip { Kind = ChipKind.Crit, Value = crit,
                    Text = crit.ToString(), ConditionalMark = r.ConditionalCrit,
                    Times = r.CritTimes,
                    Breakdown = BreakdownFor(r, Category.CritRate).FindAll(e => !e.Guaranteed) });
            if (dh > 0 && vis.DirectHit)
                chips.Add(new Chip { Kind = ChipKind.DirectHit, Value = dh,
                    Text = dh.ToString(), ConditionalMark = r.ConditionalDh,
                    Times = r.DhTimes,
                    Breakdown = BreakdownFor(r, Category.DirectHitRate).FindAll(e => !e.Guaranteed) });
        }

        if (r.Invuln && vis.Invuln)
            chips.Add(new Chip { Kind = ChipKind.Invuln, ConditionalMark = r.ConditionalInvuln,
                Text = Texts.Get(opt.English, Txt.ChipInvuln), Times = r.InvulnTimes,
                Breakdown = BreakdownFor(r, Category.Invuln, Category.InvulnPre) });
        else if (r.InvulnPre && vis.InvulnPre)
            chips.Add(new Chip { Kind = ChipKind.InvulnPre, ConditionalMark = r.ConditionalInvuln,
                Text = Texts.Get(opt.English, Txt.ChipInvulnPre), Times = r.InvulnTimes,
                Breakdown = BreakdownFor(r, Category.Invuln, Category.InvulnPre) });
        if (r.Medicine && vis.Medicine)
            chips.Add(new Chip { Kind = ChipKind.Medicine,
                Text = Texts.Get(opt.English, Txt.ChipMedicine), Times = r.MedicineTimes,
                Breakdown = BreakdownFor(r, Category.Medicine) });
        if (r.UnknownStatusIds.Count > 0 && vis.Unknown)
        {
            var unknown = new Chip { Kind = ChipKind.Unknown, Text = "?" };
            foreach (var id in r.UnknownStatusIds)
                unknown.Breakdown.Add(new BreakdownEntry { StatusId = id });
            chips.Add(unknown);
        }

        // Category order (decision 34), stable within a kind.
        var order = NormalizeOrder(opt.Order);
        chips.Sort((a, b) => Array.IndexOf(order, (int)a.Kind)
            .CompareTo(Array.IndexOf(order, (int)b.Kind)));
        // Crit/DH active (rate or guaranteed): blink the attack
        // chip frame instead of showing crit/DH chips by default.
        if (r.CritRate > 0 || r.DirectHitRate > 0
            || r.GuaranteedCrit || r.GuaranteedDirectHit)
            foreach (var c in chips)
                if (c.Kind == ChipKind.DamageUp) c.Blink = true;
        return chips;
    }

    // Enemy-list side chip (Q2, multiple enemies): aggregate debuff entries.
    // EnemyMark stays false: that mark means "folded into party mitigation";
    // here the purple EnemyDebuff category itself says where it came from.
    public static List<Chip> BuildEnemy(IReadOnlyList<TableEntry> debuffs,
        ChipVisibility? visibility = null,
        IReadOnlyList<float>? remaining = null,
        IReadOnlyList<uint>? sourceIds = null)
    {
        var chips = new List<Chip>();
        if (visibility != null && !visibility.EnemyDebuff) return chips;
        double p = 1.0, m = 1.0;
        bool conditional = false;
        var times = new List<TimedStatus>();
        var breakdown = new List<BreakdownEntry>();
        for (int i = 0; i < debuffs.Count; i++)
        {
            var e = debuffs[i];
            if (e.Category != Category.Mitigation) continue;
            if (e.Conditional) conditional = true;
            breakdown.Add(new BreakdownEntry
            {
                StatusId = e.StatusId ?? 0, Name = e.Name,
                Category = e.Category, Scope = e.Scope,
                Percent = e.Percent, Conditional = e.Conditional,
                IsEnemyDebuff = true,
                Remaining = remaining != null && i < remaining.Count
                    ? remaining[i] : -1f,
                SourceId = sourceIds != null && i < sourceIds.Count
                    ? sourceIds[i] : 0,
            });
            if (remaining != null && i < remaining.Count && remaining[i] > 0f)
            {
                uint id = e.StatusId ?? 0;
                bool dup = false;
                for (int j = 0; j < times.Count; j++)
                    if (times[j].Id == id)
                    {
                        if (remaining[i] > times[j].Remaining)
                            times[j] = new TimedStatus(id, remaining[i]);
                        dup = true; break;
                    }
                if (!dup) times.Add(new TimedStatus(id, remaining[i]));
            }
            double f = e.Percent / 100.0;
            if (e.Scope != Scope.Magical) p *= 1.0 - f;
            if (e.Scope != Scope.Physical) m *= 1.0 - f;
        }
        AddSplit(chips, ChipKind.EnemyDebuff,
            (1.0 - p) * 100.0, (1.0 - m) * 100.0, false, false, conditional,
            times, 0, breakdown);
        return chips;
    }
}

// Remaining-time gauge state for one chip (decision 37, fixing
// decision 36 after live feedback: 戦嵐 barely drained and
// ランパート never reached empty).
//
// Decision 36 reset the basis to full whenever the longest
// remaining time grew. 戦嵐 is extended by +30s on the combo
// bonus (シュトルムブレハ/ミスリルテンペスト) and by +10s on
// バーサク/原初の解放, capped at 60s, so the gauge snapped back
// to full on every extension and barely drained; and the fraction was max/basis read straight
// from RemainingTime, so a stepped or lagging remaining value made
// the gauge crawl and vanish with gauge left over.
//
// Decision 37 model, driven by a monotonic clock (seconds, passed
// in; ImGui.GetTime in the overlay):
// - A constituent status id appearing that was not there last
//   frame is a new application: that moment is full, basis is the
//   longest remaining then (user spec: last application = full,
//   last expiry = empty, ticks at each expiry).
// - The same statuses with remaining jumping up is an extension
//   or refresh of an existing status (e.g. 戦嵐 +30s combo-bonus
//   extension or +10s from バーサク/原初の解放):
//   the basis grows by the jump, the start does not move, so the
//   gauge rises partway instead of snapping to full and keeps
//   draining to empty at the real last expiry.
// - The fraction comes from elapsed clock time over the basis,
//   not from RemainingTime, so it drains smoothly and reaches
//   empty on time even if RemainingTime updates in steps.
// - If the longest remaining falls far below prediction (dispel,
//   correction), the basis shrinks to elapsed + max.
// Ending = only the last constituent is left (or under 5s), red.
public sealed class ChipGauge
{
    private float _basis;
    private double _start;
    private double _prevNow;
    private float _prevMax;
    private readonly HashSet<uint> _prevIds = new();

    // Diagnostics for the debug window (decision 37).
    public float Basis => _basis;
    public float Max { get; private set; }
    public float Fraction { get; private set; } = -1f;
    public IReadOnlyList<TimedStatus> LastTimes { get; private set; }
        = Array.Empty<TimedStatus>();

    // Fraction < 0 = no timed status, draw no gauge.
    public (float Fraction, float[] Ticks, bool Ending) Update(
        IReadOnlyList<TimedStatus> times, double now)
    {
        var live = new List<TimedStatus>();
        float max = 0f;
        foreach (var t in times)
            if (t.Remaining > 0f)
            {
                live.Add(t);
                if (t.Remaining > max) max = t.Remaining;
            }
        LastTimes = live;
        Max = max;
        if (live.Count == 0)
        {
            _basis = 0f; _prevMax = 0f; _prevIds.Clear();
            Fraction = -1f;
            return (-1f, Array.Empty<float>(), false);
        }

        bool newConstituent = _basis <= 0f;
        if (!newConstituent)
            foreach (var t in live)
                if (!_prevIds.Contains(t.Id)) { newConstituent = true; break; }

        if (newConstituent)
        {
            // New application: this moment is full.
            _basis = max;
            _start = now;
        }
        else
        {
            double elapsed = now - _start;
            double dt = now - _prevNow;
            // Extension/refresh: the longest remaining itself
            // jumped up frame-to-frame (戦嵐 +30s/+10s extension,
            // amount-independent). Grow the basis
            // by the jump plus elapsed dt; do not reset to full.
            // A merely frozen/stepped remaining never triggers
            // this, so the clock fraction keeps draining (Q37).
            if (max > _prevMax + 0.5f)
                _basis += (float)(max - _prevMax + dt);
            // Longest remaining far below prediction: shrink the
            // basis so the gauge still empties at the real expiry.
            double predicted = _basis - elapsed;
            if (predicted - max > 1.5) _basis = (float)(elapsed + max);
            if (_basis < max) _basis = max; // safety, fraction <= 1
        }

        double el = now - _start;
        float fraction = Math.Clamp((float)(1.0 - el / _basis), 0f, 1f);
        var ticks = new float[live.Count];
        for (int i = 0; i < live.Count; i++)
            ticks[i] = Math.Clamp(
                (float)(1.0 - (el + live[i].Remaining) / _basis), 0f, 1f);
        Array.Sort(ticks);

        _prevIds.Clear();
        foreach (var t in live) _prevIds.Add(t.Id);
        _prevMax = max;
        _prevNow = now;
        Fraction = fraction;
        return (fraction, ticks, live.Count <= 1 || max < 5f);
    }
}

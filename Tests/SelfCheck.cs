using System;
using System.Collections.Generic;
using PartyBuffDisplay.Core;

// Run on a machine with the .NET SDK:  dotnet run --project Tests
// No test framework dependency; plain asserts, exit code 1 on failure.
internal static class SelfCheck
{
    private static int _failures;

    private static void Close(string name, double actual, double expected)
    {
        if (Math.Abs(actual - expected) > 1e-9)
        {
            Console.WriteLine($"FAIL {name}: got {actual}, want {expected}");
            _failures++;
        }
    }

    private static TableEntry E(uint id, Category c, double pct,
        Scope s = Scope.All, bool synergy = false, bool enemy = false, bool cond = false) =>
        new() { StatusId = id, Category = c, Percent = pct, Scope = s,
                IsSynergy = synergy, IsEnemyDebuff = enemy, Conditional = cond };

    private static int Main()
    {
        var table = new StatusTable
        {
            Entries =
            {
                E(1, Category.Mitigation, 20),                 // Rampart-like
                E(2, Category.Mitigation, 10, Scope.Physical),
                E(2, Category.Mitigation, 20, Scope.Magical),  // same id, split scope
                E(4, Category.DamageUp, 10),                   // self buff
                E(5, Category.DamageUp, 10, synergy: true),
                E(6, Category.CritRate, 10, synergy: true),
                E(7, Category.DirectHitRate, 20, synergy: true),
                E(8, Category.Invuln, 0),
            },
        }.ById();
        var reprisal = E(100, Category.Mitigation, 10, enemy: true);

        // Q1: 20% + (phys10%/mag20% same id) -> phys 28, mag 36
        var r = Calculator.Calculate(
            new MemberInput { StatusIds = { 1, 2 } }, table, new CalcOptions());
        Close("mit phys", r.MitPhysical, 28.0);
        Close("mit mag", r.MitMagical, 36.0);

        // Q4: synergy+self = 21; synergy-only = 10
        r = Calculator.Calculate(
            new MemberInput { StatusIds = { 4, 5 } }, table, new CalcOptions());
        Close("dmg all", r.DmgPhysical, 21.0);
        r = Calculator.Calculate(new MemberInput { StatusIds = { 4, 5 } }, table,
            new CalcOptions { SynergyOnly = true });
        Close("dmg synergy only", r.DmgPhysical, 10.0);

        // Q5: crit/DH additive
        r = Calculator.Calculate(
            new MemberInput { StatusIds = { 6, 6, 7 } }, table, new CalcOptions());
        Close("crit additive", r.CritRate, 20.0);
        Close("dh", r.DirectHitRate, 20.0);

        // Q3: tank mastery toggle
        r = Calculator.Calculate(new MemberInput { IsTank = true, StatusIds = { 1 } },
            table, new CalcOptions { IncludeTankMastery = true });
        Close("mastery on", r.MitPhysical, 36.0);
        r = Calculator.Calculate(new MemberInput { IsTank = true, StatusIds = { 1 } },
            table, new CalcOptions());
        Close("mastery off", r.MitPhysical, 20.0);

        // Q2: single enemy folds debuff in + mark; multiple enemies do not
        r = Calculator.Calculate(new MemberInput { StatusIds = { 1 } }, table,
            new CalcOptions { EnemyCount = 1, SingleEnemyDebuffs = { reprisal } });
        Close("single enemy mit", r.MitPhysical, 28.0);
        if (!r.IncludesEnemyDebuff) { Console.WriteLine("FAIL enemy mark"); _failures++; }
        r = Calculator.Calculate(new MemberInput { StatusIds = { 1 } }, table,
            new CalcOptions { EnemyCount = 2, SingleEnemyDebuffs = { reprisal } });
        Close("multi enemy mit", r.MitPhysical, 20.0);

        // Q2 flicker guard: stable only after delay
        var branch = new EnemyBranchState(1000);
        branch.Update(1, 0);
        if (branch.Update(1, 500) != 0) { Console.WriteLine("FAIL branch early"); _failures++; }
        if (branch.Update(1, 1000) != 1) { Console.WriteLine("FAIL branch stable"); _failures++; }
        branch.Update(2, 1100);
        if (branch.Update(1, 1200) != 1) { Console.WriteLine("FAIL branch flicker"); _failures++; }

        // Unknown status + invuln
        r = Calculator.Calculate(
            new MemberInput { StatusIds = { 8, 999 } }, table, new CalcOptions());
        if (!r.Invuln) { Console.WriteLine("FAIL invuln"); _failures++; }
        if (r.UnknownStatusIds.Count != 1) { Console.WriteLine("FAIL unknown"); _failures++; }

        // Ignore list: registered id raises no unknown mark, others still do
        r = Calculator.Calculate(
            new MemberInput { StatusIds = { 91, 999 } }, table,
            new CalcOptions { IgnoreIds = new HashSet<uint> { 91 } });
        if (r.UnknownStatusIds.Count != 1 || r.UnknownStatusIds[0] != 999)
        { Console.WriteLine("FAIL ignore list"); _failures++; }

        // Chips (decisions 16/21/22): phys/mag share ONE chip as two
        // rows; equal values collapse to a single Scope.All number.
        var chips = Chips.Build(new MemberResult
        {
            MitPhysical = 28, MitMagical = 36, DmgPhysical = 10, DmgMagical = 5,
            CritRate = 10, IncludesEnemyDebuff = true,
            ConditionalMit = true, ConditionalCrit = true,
        }, new ChipOptions());
        // Defaults (2026-12-16): mitigation/damage unified to the
        // larger value, crit/DH chips hidden, attack frame blinks.
        if (chips.Count != 2) { Console.WriteLine($"FAIL chips count {chips.Count}"); _failures++; }
        if (chips[0].Split || chips[0].Text != "36"
            || !chips[0].EnemyMark || !chips[0].ConditionalMark)
        { Console.WriteLine("FAIL chip mit unified/mark"); _failures++; }
        if (chips[1].Split || chips[1].Text != "10" || !chips[1].Blink
            || chips[1].ConditionalMark)
        { Console.WriteLine("FAIL chip dmg unified/blink"); _failures++; }
        chips = Chips.Build(new MemberResult(), new ChipOptions());
        if (chips.Count != 0) { Console.WriteLine("FAIL chips zero hidden"); _failures++; }
        chips = Chips.Build(new MemberResult { MitPhysical = 20, MitMagical = 20 },
            new ChipOptions());
        if (chips.Count != 1 || chips[0].Split || chips[0].Scope != Scope.All || chips[0].Text != "20")
        { Console.WriteLine("FAIL chip equal collapse"); _failures++; }
        // Split toggle: differing values show two rows, equal collapse.
        chips = Chips.Build(new MemberResult { MitPhysical = 28, MitMagical = 36 },
            new ChipOptions { AlwaysSplitMit = true });
        if (chips.Count != 1 || !chips[0].Split || chips[0].PhysValue != 28 || chips[0].MagValue != 36)
        { Console.WriteLine("FAIL chips split rows"); _failures++; }
        chips = Chips.Build(new MemberResult { MitPhysical = 10 }, new ChipOptions());
        if (chips.Count != 1 || chips[0].Split || chips[0].Text != "10")
        { Console.WriteLine("FAIL chip one-sided unified"); _failures++; }
        // Additive rate >= 100 merges into the guaranteed chip (確定/CD two lines, decision 29).
        chips = Chips.Build(new MemberResult { CritRate = 100, DirectHitRate = 110 },
            new ChipOptions { CritDhMode = 1 });
        if (chips.Count != 1 || chips[0].Kind != ChipKind.Guaranteed
            || chips[0].Text != "確定\nCD" || !chips[0].GuaranteedCrit || !chips[0].GuaranteedDh)
        { Console.WriteLine("FAIL chip guaranteed CD merge"); _failures++; }
        chips = Chips.Build(new MemberResult { CritRate = 99 },
            new ChipOptions { CritDhMode = 1 });
        if (chips.Count != 1 || chips[0].Text != "99" || chips[0].Guaranteed)
        { Console.WriteLine("FAIL chip 99 not guaranteed"); _failures++; }
        // Invuln chip label follows the language setting (Q15); unknown is "?"
        var inv = new MemberResult { Invuln = true };
        inv.UnknownStatusIds.Add(999);
        // Unknown chip is hidden by default; opt in to see "?"
        chips = Chips.Build(inv, new ChipOptions());
        if (chips.Count != 1 || chips[0].Text != "無敵")
        { Console.WriteLine("FAIL chip unknown default hidden"); _failures++; }
        chips = Chips.Build(inv, new ChipOptions
            { Visibility = new ChipVisibility { Unknown = true } });
        if (chips.Count != 2 || chips[0].Text != "無敵" || chips[1].Text != "?")
        { Console.WriteLine("FAIL chip invuln jp/unknown"); _failures++; }
        chips = Chips.Build(inv, new ChipOptions { English = true });
        if (chips[0].Text != "INV") { Console.WriteLine("FAIL chip invuln en"); _failures++; }
        chips = Chips.Build(new MemberResult { InvulnPre = true }, new ChipOptions { English = true });
        if (chips.Count != 1 || chips[0].Kind != ChipKind.InvulnPre || chips[0].Text != "PRE")
        { Console.WriteLine("FAIL chip invuln-pre en"); _failures++; }
        // Enemy chips aggregate multiplicatively into one chip; no
        // EnemyMark (that mark means folded into party mitigation).
        chips = Chips.BuildEnemy(new List<TableEntry> { reprisal, reprisal });
        if (chips.Count != 1 || chips[0].Text != "19" || chips[0].Kind != ChipKind.EnemyDebuff
            || chips[0].EnemyMark || chips[0].Split)
        { Console.WriteLine("FAIL enemy chips"); _failures++; }
        chips = Chips.BuildEnemy(new List<TableEntry>
            { E(101, Category.Mitigation, 10, Scope.Physical, enemy: true) });
        if (chips.Count != 1 || chips[0].Split || chips[0].Text != "10")
        { Console.WriteLine("FAIL enemy chip split"); _failures++; }

        // Conditional flags per category + synergy-only exclusion (Q19):
        // conditional crit must not flag mitigation; an excluded
        // conditional self damage buff must not flag anything.
        var condTable = new StatusTable
        {
            Entries =
            {
                E(1, Category.Mitigation, 20),
                E(2, Category.CritRate, 10, cond: true),
                E(3, Category.DamageUp, 10, cond: true), // self buff
            },
        }.ById();
        r = Calculator.Calculate(new MemberInput { StatusIds = { 1, 2, 3 } },
            condTable, new CalcOptions { SynergyOnly = true });
        if (!r.ConditionalCrit || r.ConditionalMit || r.ConditionalDmg || !r.HasConditionalUnknown)
        { Console.WriteLine("FAIL conditional per-category"); _failures++; }
        r = Calculator.Calculate(new MemberInput { StatusIds = { 3 } },
            condTable, new CalcOptions());
        if (!r.ConditionalDmg) { Console.WriteLine("FAIL conditional dmg"); _failures++; }

        // Guaranteed crit/DH (Q19): no rate addition, no conditional
        // mark even if the entry says conditional, separate chip that
        // replaces the rate chip.
        var guarTable = new StatusTable
        {
            Entries =
            {
                new TableEntry { StatusId = 1, Category = Category.CritRate, Percent = 100,
                                 Guaranteed = true, Conditional = true },
                new TableEntry { StatusId = 1, Category = Category.DirectHitRate, Percent = 100,
                                 Guaranteed = true, Conditional = true },
                E(2, Category.CritRate, 10, synergy: true),
            },
        }.ById();
        r = Calculator.Calculate(new MemberInput { StatusIds = { 1, 2 } },
            guarTable, new CalcOptions());
        if (!r.GuaranteedCrit || !r.GuaranteedDirectHit || r.CritRate != 10.0
            || r.DirectHitRate != 0.0 || r.HasConditionalUnknown)
        { Console.WriteLine("FAIL guaranteed calc"); _failures++; }
        chips = Chips.Build(r, new ChipOptions { CritDhMode = 1 });
        if (chips.Count != 1 || chips[0].Kind != ChipKind.Guaranteed
            || chips[0].Text != "確定\nCD" || !chips[0].Guaranteed
            || chips[0].ConditionalMark)
        { Console.WriteLine("FAIL guaranteed chips jp"); _failures++; }
        chips = Chips.Build(r, new ChipOptions { English = true, CritDhMode = 1 });
        if (chips.Count != 1 || chips[0].Text != "100%\nCD")
        { Console.WriteLine("FAIL guaranteed chips en"); _failures++; }
        // Single-side guaranteed keeps the other side's rate chip.
        chips = Chips.Build(new MemberResult { GuaranteedCrit = true, DirectHitRate = 10 },
            new ChipOptions { CritDhMode = 1 });
        if (chips.Count != 2 || chips[0].Text != "確定\nC" || chips[0].GuaranteedDh
            || chips[1].Kind != ChipKind.DirectHit || chips[1].Text != "10")
        { Console.WriteLine("FAIL guaranteed C only"); _failures++; }
        chips = Chips.Build(new MemberResult { GuaranteedDirectHit = true },
            new ChipOptions { English = true, CritDhMode = 1 });
        if (chips.Count != 1 || chips[0].Text != "100%\nD" || chips[0].GuaranteedCrit)
        { Console.WriteLine("FAIL guaranteed D only en"); _failures++; }

        // Medicine (decision 25): flag only, never added to damage %,
        // synergy-only does not hide it, chip text follows language.
        var medTable = new StatusTable
        {
            Entries =
            {
                E(1, Category.Medicine, 0),
                E(2, Category.DamageUp, 10),
            },
        }.ById();
        r = Calculator.Calculate(new MemberInput { StatusIds = { 1, 2 } },
            medTable, new CalcOptions { SynergyOnly = true });
        if (!r.Medicine || r.DmgPhysical != 0.0)
        { Console.WriteLine("FAIL medicine flag/no-dmg"); _failures++; }
        chips = Chips.Build(new MemberResult { Medicine = true }, new ChipOptions());
        if (chips.Count != 1 || chips[0].Kind != ChipKind.Medicine || chips[0].Text != "薬")
        { Console.WriteLine("FAIL medicine chip jp"); _failures++; }
        chips = Chips.Build(new MemberResult { Medicine = true },
            new ChipOptions { English = true });
        if (chips[0].Text != "MED") { Console.WriteLine("FAIL medicine chip en"); _failures++; }

        // Crit+DH combined chip (decision 24): both rates = one
        // left/right chip; one rate = single; guaranteed side keeps
        // the other side's single rate chip, never a combined chip.
        chips = Chips.Build(new MemberResult { CritRate = 10, DirectHitRate = 5 },
            new ChipOptions { CritDhMode = 2 });
        if (chips.Count != 1 || chips[0].Kind != ChipKind.CritDh
            || chips[0].CritValue != 10 || chips[0].DhValue != 5)
        { Console.WriteLine("FAIL critdh combined"); _failures++; }
        chips = Chips.Build(new MemberResult { DirectHitRate = 5 },
            new ChipOptions { CritDhMode = 1 });
        if (chips.Count != 1 || chips[0].Kind != ChipKind.DirectHit)
        { Console.WriteLine("FAIL dh single"); _failures++; }
        chips = Chips.Build(new MemberResult
            { GuaranteedCrit = true, CritRate = 10, DirectHitRate = 5 },
            new ChipOptions { CritDhMode = 1 });
        if (chips.Count != 2 || chips[0].Text != "確定\nC"
            || chips[1].Kind != ChipKind.DirectHit || chips[1].Text != "5")
        { Console.WriteLine("FAIL guaranteed C + dh rate"); _failures++; }
        chips = Chips.Build(new MemberResult
            { GuaranteedCrit = true, GuaranteedDirectHit = true,
              CritRate = 10, DirectHitRate = 5 }, new ChipOptions { CritDhMode = 1 });
        if (chips.Count != 1 || chips[0].Text != "確定\nCD")
        { Console.WriteLine("FAIL guaranteed CD only"); _failures++; }

        // Show/hide switches (decision 26): hidden kinds are not
        // built; combined off falls back to singles; hiding
        // guaranteed does not resurrect its rate chip.
        var vis = new ChipVisibility { Mitigation = false, Medicine = false, Unknown = false };
        var visResult = new MemberResult { MitPhysical = 20, MitMagical = 20, Medicine = true };
        visResult.UnknownStatusIds.Add(999);
        chips = Chips.Build(visResult, new ChipOptions { Visibility = vis });
        if (chips.Count != 0) { Console.WriteLine("FAIL visibility hide"); _failures++; }
        chips = Chips.Build(new MemberResult { CritRate = 10, DirectHitRate = 5 },
            new ChipOptions { CritDhMode = 2, Visibility = new ChipVisibility { CritDh = false } });
        if (chips.Count != 2 || chips[0].Kind != ChipKind.Crit
            || chips[1].Kind != ChipKind.DirectHit)
        { Console.WriteLine("FAIL visibility combined off -> singles"); _failures++; }
        chips = Chips.Build(new MemberResult { CritRate = 10, DirectHitRate = 5 },
            new ChipOptions { CritDhMode = 2, Visibility = new ChipVisibility { Crit = false } });
        if (chips.Count != 1 || chips[0].Kind != ChipKind.CritDh)
        { Console.WriteLine("FAIL visibility crit off, combined on"); _failures++; }
        chips = Chips.Build(new MemberResult { GuaranteedCrit = true, DirectHitRate = 5 },
            new ChipOptions { CritDhMode = 1, Visibility = new ChipVisibility { Guaranteed = false } });
        if (chips.Count != 1 || chips[0].Kind != ChipKind.DirectHit)
        { Console.WriteLine("FAIL visibility guaranteed hidden"); _failures++; }
        chips = Chips.BuildEnemy(new List<TableEntry> { reprisal },
            new ChipVisibility { EnemyDebuff = false });
        if (chips.Count != 0) { Console.WriteLine("FAIL visibility enemy hidden"); _failures++; }
        if (!new ChipVisibility().Shows(ChipKind.Medicine)
            || new ChipVisibility { Medicine = false }.Shows(ChipKind.Medicine))
        { Console.WriteLine("FAIL visibility Shows"); _failures++; }

        // Included/excluded grouping (decision 27): job groups,
        // phys/mag split rows merge, effect fallback, missing
        // job/effect -> 共通 last with reason summary.
        var listTable = new StatusTable
        {
            Entries =
            {
                new TableEntry { StatusId = 1, Name = "牽制", Job = "近接DPS",
                    Category = Category.Mitigation, Scope = Scope.Physical, Percent = 10,
                    IsEnemyDebuff = true },
                new TableEntry { StatusId = 1, Name = "牽制", Job = "近接DPS",
                    Category = Category.Mitigation, Scope = Scope.Magical, Percent = 5,
                    IsEnemyDebuff = true },
                new TableEntry { StatusId = 2, Name = "薬品A", Job = "共通",
                    Category = Category.Medicine, Percent = 0, Effect = "主ステータス上昇" },
            },
            IgnoreList =
            {
                new IgnoreEntry { StatusId = 3, Name = "食事", Reason = "食事効果" },
                new IgnoreEntry { StatusId = 4, Name = "スタンス", Job = "戦士",
                    Effect = "敵視上昇", Reason = "長い理由" },
            },
        };
        var groups = TableList.Build(listTable);
        if (groups.Count != 3 || groups[0].Job != "近接DPS"
            || groups[2].Job != TableList.CommonJob)
        { Console.WriteLine("FAIL table list groups/common last"); _failures++; }
        if (groups[0].Included.Count != 1
            || groups[0].Included[0].Effect != "敵デバフ: 軽減 10%（物理） / 敵デバフ: 軽減 5%（魔法）")
        { Console.WriteLine($"FAIL table list merge/fallback: {groups[0].Included[0].Effect}"); _failures++; }
        if (groups[2].Included.Count != 1 || groups[2].Included[0].Effect != "主ステータス上昇"
            || groups[2].Excluded.Count != 1 || groups[2].Excluded[0].Effect != "食事効果")
        { Console.WriteLine("FAIL table list common rows"); _failures++; }
        if (groups[1].Job != "戦士" || groups[1].Excluded[0].Effect != "敵視上昇")
        { Console.WriteLine("FAIL table list ignore effect"); _failures++; }

        // Remaining times (decisions 36/37): every timed constituent
        // per category with its status id; permanent (<=0) and
        // synergy-excluded do not count, phys/mag split duplicates
        // collapse to one entry per id.
        r = Calculator.Calculate(new MemberInput
            { StatusIds = { 1, 2, 4, 5 }, RemainingTimes = { 20f, 12f, 30f, 8f } },
            table, new CalcOptions());
        if (r.MitTimes.Count != 2
            || !r.MitTimes.Exists(t => t.Id == 1 && t.Remaining == 20f)
            || !r.MitTimes.Exists(t => t.Id == 2 && t.Remaining == 12f)
            || r.DmgTimes.Count != 2
            || !r.DmgTimes.Exists(t => t.Id == 4 && t.Remaining == 30f)
            || !r.DmgTimes.Exists(t => t.Id == 5 && t.Remaining == 8f))
        { Console.WriteLine("FAIL remaining constituents"); _failures++; }
        r = Calculator.Calculate(new MemberInput
            { StatusIds = { 4, 5 }, RemainingTimes = { 30f, 8f } },
            table, new CalcOptions { SynergyOnly = true });
        if (r.DmgTimes.Count != 1 || r.DmgTimes[0].Id != 5
            || r.DmgTimes[0].Remaining != 8f)
        { Console.WriteLine("FAIL remaining synergy-only"); _failures++; }
        r = Calculator.Calculate(new MemberInput
            { StatusIds = { 1 }, RemainingTimes = { 0f } },
            table, new CalcOptions { EnemyCount = 1,
                SingleEnemyDebuffs = { reprisal },
                SingleEnemyDebuffRemaining = { 9f } });
        if (r.MitTimes.Count != 1 || r.MitTimes[0].Remaining != 9f)
        { Console.WriteLine("FAIL remaining enemy fold"); _failures++; }
        var mitResult = new MemberResult { MitPhysical = 20 };
        mitResult.MitTimes.Add(new TimedStatus(1, 20f));
        mitResult.MitTimes.Add(new TimedStatus(2, 12f));
        chips = Chips.Build(mitResult, new ChipOptions());
        if (chips.Count != 1 || chips[0].Times.Count != 2)
        { Console.WriteLine("FAIL chip times"); _failures++; }
        // Same enemy debuff listed twice = one constituent (Q37).
        chips = Chips.BuildEnemy(new List<TableEntry> { reprisal, reprisal },
            null, new List<float> { 20f, 7f });
        if (chips.Count != 1 || chips[0].Times.Count != 1
            || chips[0].Times[0].Remaining != 20f)
        { Console.WriteLine("FAIL enemy chip times"); _failures++; }

        // Gauge (decision 37): clock-driven, full at a new
        // constituent application, extension of the same status
        // grows the basis instead of snapping back to full.
        static List<TimedStatus> TS(params (uint, float)[] xs)
        {
            var list = new List<TimedStatus>();
            foreach (var (id, rem) in xs) list.Add(new TimedStatus(id, rem));
            return list;
        }
        var gauge = new ChipGauge();
        var (frac, ticks, ending) = gauge.Update(TS((1, 20f), (2, 12f), (3, 5f)), 0);
        // Ticks sit where the draining fill edge passes each
        // expiry: rem 5/12/20 on basis 20 -> 0.75/0.4/0.
        if (frac != 1f || ticks.Length != 3 || ending
            || ticks[0] != 0f || Math.Abs(ticks[1] - 0.4f) > 1e-6
            || Math.Abs(ticks[2] - 0.75f) > 1e-6)
        { Console.WriteLine("FAIL gauge full/ticks"); _failures++; }
        (frac, ticks, ending) = gauge.Update(TS((1, 10f), (2, 2f)), 10);
        if (Math.Abs(frac - 0.5f) > 1e-6 || ticks.Length != 2 || ending)
        { Console.WriteLine("FAIL gauge drain"); _failures++; }
        (frac, ticks, ending) = gauge.Update(TS((1, 3f)), 17);
        if (Math.Abs(frac - 0.15f) > 1e-6 || !ending)
        { Console.WriteLine("FAIL gauge ending"); _failures++; }
        (frac, ticks, ending) = gauge.Update(new List<TimedStatus>(), 20);
        if (frac != -1f || ticks.Length != 0)
        { Console.WriteLine("FAIL gauge permanent"); _failures++; }
        // After emptying, the next application starts full again.
        (frac, ticks, ending) = gauge.Update(TS((1, 8f)), 25);
        if (frac != 1f || !ending)
        { Console.WriteLine("FAIL gauge reapply"); _failures++; }

        // ランパート 20s: drains by clock to empty at expiry even
        // if RemainingTime freezes or steps (live bug, Q37).
        gauge = new ChipGauge();
        (frac, _, _) = gauge.Update(TS((1191, 20f)), 100);
        if (frac != 1f) { Console.WriteLine("FAIL rampart full"); _failures++; }
        (frac, _, _) = gauge.Update(TS((1191, 20f)), 105); // frozen remaining
        if (Math.Abs(frac - 0.75f) > 1e-6)
        { Console.WriteLine($"FAIL rampart frozen remaining frac={frac}"); _failures++; }
        (frac, _, ending) = gauge.Update(TS((1191, 1f)), 119);
        if (Math.Abs(frac - 0.05f) > 1e-6 || !ending)
        { Console.WriteLine($"FAIL rampart near empty frac={frac}"); _failures++; }
        (frac, _, _) = gauge.Update(TS((1191, 0.1f)), 119.9);
        if (frac > 0.01f)
        { Console.WriteLine($"FAIL rampart reaches empty frac={frac}"); _failures++; }

        // 戦嵐 real spec: combo bonus applies 30s / extends +30s,
        // バーサク/原初の解放 extends +10s, capped at 60s (ウォークライ
        // itself does not extend). Gauge must not snap back to full
        // on either extension; basis is elapsed + remaining, so it
        // still empties at the real expiry (live bug, Q37). The
        // implementation is extension-amount independent.
        gauge = new ChipGauge();
        (frac, _, _) = gauge.Update(TS((2677, 30f)), 0);
        if (frac != 1f) { Console.WriteLine("FAIL surging full"); _failures++; }
        gauge.Update(TS((2677, 20.1f)), 9.9);
        // Remaining 20s, combo bonus +30s -> 50s. Basis 30 -> 60,
        // fraction 1 - 10/60, not full.
        (frac, _, _) = gauge.Update(TS((2677, 50f)), 10);
        if (Math.Abs(frac - (1f - 10f / 60f)) > 1e-6
            || Math.Abs(gauge.Basis - 60f) > 1e-6)
        { Console.WriteLine($"FAIL surging +30 extension frac={frac} basis={gauge.Basis}"); _failures++; }
        // 原初の解放 +10s -> 60s cap. Basis 60 -> 70 (10s elapsed
        // + 60s remaining), fraction 1 - 10/70, still not full.
        (frac, _, _) = gauge.Update(TS((2677, 60f)), 10);
        if (Math.Abs(frac - (1f - 10f / 70f)) > 1e-6
            || Math.Abs(gauge.Basis - 70f) > 1e-6)
        { Console.WriteLine($"FAIL surging +10 extension frac={frac} basis={gauge.Basis}"); _failures++; }
        (frac, _, _) = gauge.Update(TS((2677, 0.1f)), 69.9); // expiry
        if (frac > 0.01f)
        { Console.WriteLine($"FAIL surging reaches empty frac={frac}"); _failures++; }

        // A new (even shorter) constituent is a new application:
        // full at that moment, empty at the last expiry (Q37).
        gauge = new ChipGauge();
        gauge.Update(TS((1, 20f)), 0);
        (frac, ticks, _) = gauge.Update(TS((1, 15f), (2, 10f)), 5);
        if (frac != 1f || Math.Abs(gauge.Basis - 15f) > 1e-6
            || Math.Abs(ticks[1] - 1f / 3f) > 1e-6)
        { Console.WriteLine($"FAIL gauge new constituent frac={frac}"); _failures++; }
        (frac, _, _) = gauge.Update(TS((1, 0.1f)), 19.9);
        if (frac > 0.01f)
        { Console.WriteLine($"FAIL gauge new constituent empty frac={frac}"); _failures++; }

        // Solo anchor (decision 38): legacy default migrates to
        // following the party position, hand-adjusted is kept,
        // current row anchor beats the cached one.
        if (SoloAnchor.MigrateCustomized(false, 80f, 420f)
            || !SoloAnchor.MigrateCustomized(false, 100f, 420f)
            || !SoloAnchor.MigrateCustomized(true, 80f, 420f))
        { Console.WriteLine("FAIL solo migrate"); _failures++; }
        var cur = new ChipAnchor(300f, 200f, true);
        var cached = new ChipAnchor(310f, 210f, true);
        var a = SoloAnchor.Resolve(false, 80f, 420f, cur, cached);
        if (a.X != 300f || a.Y != 200f || !a.GrowLeft)
        { Console.WriteLine("FAIL solo current anchor"); _failures++; }
        a = SoloAnchor.Resolve(false, 80f, 420f, null, cached);
        if (a.X != 310f || a.Y != 210f || !a.GrowLeft)
        { Console.WriteLine("FAIL solo cached anchor"); _failures++; }
        a = SoloAnchor.Resolve(true, 500f, 600f, cur, cached);
        if (a.X != 500f || a.Y != 600f || a.GrowLeft)
        { Console.WriteLine("FAIL solo customized kept"); _failures++; }
        a = SoloAnchor.Resolve(false, 80f, 420f, null, null);
        if (a.X != 80f || a.Y != 420f)
        { Console.WriteLine("FAIL solo fallback"); _failures++; }

        // Attack highlight (decision 31): levels at thresholds, attack
        // chip only, off switch respected.
        var hlOpt = new ChipOptions();
        if (Chips.HighlightLevelFor(9, hlOpt) != 0
            || Chips.HighlightLevelFor(10, hlOpt) != 1
            || Chips.HighlightLevelFor(25, hlOpt) != 2
            || Chips.HighlightLevelFor(30, hlOpt) != 3
            || Chips.HighlightLevelFor(50, new ChipOptions { AttackHighlight = false }) != 0)
        { Console.WriteLine("FAIL highlight levels"); _failures++; }
        chips = Chips.Build(new MemberResult
            { MitPhysical = 50, DmgPhysical = 5, DmgMagical = 22 }, new ChipOptions());
        if (chips.Count != 2 || chips[0].HighlightLevel != 0
            || chips[1].HighlightLevel != 2)
        { Console.WriteLine("FAIL highlight attack only"); _failures++; }

        // Chip order (decision 34): normalize repairs, build sorts.
        var order = Chips.NormalizeOrder(new[]
            { (int)ChipKind.Medicine, (int)ChipKind.Medicine, 999,
              (int)ChipKind.EnemyDebuff, (int)ChipKind.Mitigation });
        if (order.Length != Chips.DefaultOrder.Length
            || order[0] != (int)ChipKind.Medicine
            || order[1] != (int)ChipKind.Mitigation)
        { Console.WriteLine("FAIL order normalize"); _failures++; }
        chips = Chips.Build(new MemberResult
            { MitPhysical = 20, Medicine = true },
            new ChipOptions { Order = order });
        if (chips.Count != 2 || chips[0].Kind != ChipKind.Medicine
            || chips[1].Kind != ChipKind.Mitigation)
        { Console.WriteLine("FAIL chip order build"); _failures++; }

        // Texts (Q15): every key has both languages; spot-check the switch
        foreach (Txt key in Enum.GetValues(typeof(Txt)))
            if (Texts.Get(false, key).Length == 0 || Texts.Get(true, key).Length == 0)
            { Console.WriteLine($"FAIL texts missing {key}"); _failures++; }
        if (Texts.Get(false, Txt.OverlayEnabled) == Texts.Get(true, Txt.OverlayEnabled))
        { Console.WriteLine("FAIL texts language switch"); _failures++; }

        // Row offsets (Q18): normalize old/short arrays, compose with global
        var norm = Offsets.Normalize(null);
        if (norm.Length != Offsets.RowCount || norm[7] != 0f)
        { Console.WriteLine("FAIL offsets normalize null"); _failures++; }
        norm = Offsets.Normalize(new float[] { 1f, 2f });
        if (norm.Length != 8 || norm[0] != 1f || norm[1] != 2f || norm[2] != 0f)
        { Console.WriteLine("FAIL offsets normalize short"); _failures++; }
        var rowX = new float[8]; rowX[2] = 5f;
        var rowY = new float[8]; rowY[2] = -3f;
        var (cx, cy) = Offsets.Compose(10f, 20f, rowX, rowY, 2);
        if (cx != 15f || cy != 17f) { Console.WriteLine("FAIL offsets compose"); _failures++; }
        (cx, cy) = Offsets.Compose(10f, 20f, rowX, rowY, 0);
        if (cx != 10f || cy != 20f) { Console.WriteLine("FAIL offsets compose zero row"); _failures++; }
        (cx, cy) = Offsets.Compose(10f, 20f, null, null, 99);
        if (cx != 10f || cy != 20f) { Console.WriteLine("FAIL offsets compose out of range"); _failures++; }

        // Breakdown (decision 39): constituents recorded, synergy-
        // only exclusion omitted, enemy fold marked, chip carries it
        r = Calculator.Calculate(
            new MemberInput { StatusIds = { 1, 4, 5 },
                SourceIds = { 11, 0, 12 },
                RemainingTimes = { 15f, 30f, 20f } },
            table, new CalcOptions
            {
                SynergyOnly = true, EnemyCount = 1,
                SingleEnemyDebuffs = { reprisal },
                SingleEnemyDebuffRemaining = { 10f },
                SingleEnemyDebuffSourceIds = { 11 },
            });
        if (r.Breakdown.Count != 3
            || r.Breakdown.Find(e => e.StatusId == 4) != null
            || r.Breakdown.Find(e => e.IsEnemyDebuff) == null)
        { Console.WriteLine("FAIL breakdown collect"); _failures++; }
        chips = Chips.Build(r, new ChipOptions());
        var mitChip = chips.Find(c => c.Kind == ChipKind.Mitigation);
        if (mitChip == null || mitChip.Breakdown.Count != 2)
        { Console.WriteLine("FAIL breakdown chip"); _failures++; }
        var lines = Breakdown.Format(r.Breakdown, false,
            id => id == 11 ? "タンク" : null);
        if (lines.Count != 3 || !lines[0].Contains("付与:タンク")
            || !lines.Exists(l => l.Contains("敵デバフ")))
        { Console.WriteLine("FAIL breakdown format"); _failures++; }
        // Tank mastery synthetic row only when included
        r = Calculator.Calculate(new MemberInput { IsTank = true },
            table, new CalcOptions { IncludeTankMastery = true });
        if (r.Breakdown.Count != 1 || r.Breakdown[0].Percent != 20)
        { Console.WriteLine("FAIL breakdown tank mastery"); _failures++; }

        // Presets (decision 40): job mapping, class mapping,
        // normalize list/assignment, name clamp
        if (Presets.Jobs.Length != 21 || Presets.JobIndex(21) < 0
            || Presets.JobIndex(999) != -1
            || Presets.JobName(21, false) != "戦士")
        { Console.WriteLine("FAIL presets jobs"); _failures++; }
        var jobPreset = Presets.NormalizeJobPreset(null);
        jobPreset[Presets.JobIndex(21)] = 2;
        if (Presets.PresetIndexForJob(21, jobPreset) != 2
            || Presets.PresetIndexForJob(3, jobPreset) != 2
            || Presets.PresetIndexForJob(999, jobPreset) != 0
            || Presets.PresetIndexForJob(21, null) != 0)
        { Console.WriteLine("FAIL presets index"); _failures++; }
        var presetList = Presets.NormalizeList(new List<DisplayPreset>
        {
            new() { Name = "  タンク用  ", ChipSizeScale = 99f,
                    ColorPalette = 9, Highlight1 = 30f, Highlight2 = 10f },
        });
        if (presetList.Count != Presets.Count
            || presetList[0].Name != "タンク用"
            || presetList[1].Name != "タンク用"
            || presetList[0].ChipSizeScale != 3f
            || presetList[0].ColorPalette != 0
            || presetList[0].Highlight2 < presetList[0].Highlight1
            || presetList[0].DisplayName(0, false) != "タンク用"
            || new DisplayPreset().DisplayName(1, false) != "プリセット2")
        { Console.WriteLine("FAIL presets normalize"); _failures++; }
        if (Presets.NormalizeJobPreset(new[] { 0, 99 }).Length != 21)
        { Console.WriteLine("FAIL presets job normalize"); _failures++; }

        // Unknown report (decision 41): dedupe, no names, context
        string report = UnknownReport.Format(new List<UnknownOccurrence>
        {
            new() { StatusId = 4242, JobId = 21, IsSelf = true,
                    Remaining = 5f, Param = 1 },
            new() { StatusId = 4242, JobId = 21, Remaining = 9f, Param = 1 },
            new() { StatusId = 777, JobId = 24, Remaining = 3f, Param = 0 },
        }, "0.8.0", "7.5", false, 4, true, true);
        if (!report.Contains("ID=4242") || !report.Contains("戦士(21)")
            || !report.Contains("残り=9.0秒") || !report.Contains("0.8.0")
            || report.Split("ID=4242").Length != 2)
        { Console.WriteLine("FAIL unknown report"); _failures++; }

        // Display gate: non-combat choice outside duties,
        // always/combat-only/hide inside, preview exempt, PvP never
        bool Gate(int outside, int duty, bool inDuty,
            bool preview = false, bool pvp = false,
            bool combat = false) => DisplayGate.ShouldShow(
                true, pvp, preview, false, true, false, true, false,
                combat, inDuty, outside, duty);
        if (Gate(1, 0, false) || !Gate(0, 0, false)
            || !Gate(1, 0, false, combat: true)
            || !Gate(1, 0, true) || Gate(1, 1, true)
            || !Gate(1, 1, true, combat: true)
            || Gate(0, 2, true, combat: true)
            || Gate(2, 0, false, combat: true)
            || !Gate(1, 2, false, preview: true)
            || Gate(0, 0, true, pvp: true, preview: true))
        { Console.WriteLine("FAIL display gate"); _failures++; }

        // Palettes (decision 43): every category foreground distinct
        // within each palette; out-of-range palette = standard
        var kinds = new[]
        {
            ChipKind.Mitigation, ChipKind.DamageUp, ChipKind.Crit,
            ChipKind.DirectHit, ChipKind.Invuln, ChipKind.InvulnPre,
            ChipKind.EnemyDebuff, ChipKind.Medicine, ChipKind.Unknown,
        };
        for (int pal = 0; pal < Palettes.Count; pal++)
        {
            var seenColors = new HashSet<(int, int, int)>();
            foreach (var kind in kinds)
                if (!seenColors.Add(Palettes.Colors(kind, pal).Fg))
                { Console.WriteLine($"FAIL palette distinct {pal} {kind}"); _failures++; }
        }
        if (Palettes.Colors(ChipKind.Mitigation, 99)
            != Palettes.Colors(ChipKind.Mitigation, 0))
        { Console.WriteLine("FAIL palette fallback"); _failures++; }

        Console.WriteLine(_failures == 0 ? "SelfCheck: all passed" : $"SelfCheck: {_failures} failures");
        return _failures == 0 ? 0 : 1;
    }
}

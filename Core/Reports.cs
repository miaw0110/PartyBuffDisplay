using System;
using System.Collections.Generic;

namespace PartyBuffDisplay.Core;

// Breakdown tooltip lines, unknown-status report text and the
// overlay visibility gate (decisions 39/41/42). Pure logic so the
// wording and gate combinations can be self-checked.

// One constituent effect feeding a chip, for the hover breakdown
// (decision 39). SourceId is the applying entity when known;
// the overlay resolves it to a party member name locally.
public sealed class BreakdownEntry
{
    public uint StatusId { get; set; }
    public string Name { get; set; } = "";
    public Category Category { get; set; }
    public Scope Scope { get; set; } = Scope.All;
    public double Percent { get; set; }
    public float Remaining { get; set; } = -1f; // <=0 = permanent/unknown
    public bool Conditional { get; set; }
    public bool Guaranteed { get; set; }
    public bool IsEnemyDebuff { get; set; }
    public uint SourceId { get; set; }
}

public static class Breakdown
{
    private static string ScopeText(Scope scope, bool english) => scope switch
    {
        Scope.Physical => english ? "phys" : "物理",
        Scope.Magical => english ? "mag" : "魔法",
        _ => english ? "all" : "全体",
    };

    // "ランパート 軽減20%（全体） 残り15.0秒" style lines. The
    // source name is appended only when the caller resolved one.
    public static List<string> Format(IReadOnlyList<BreakdownEntry> entries,
        bool english, Func<uint, string?>? sourceName = null)
    {
        var lines = new List<string>();
        foreach (var e in entries)
        {
            string name = e.Name.Length > 0 ? e.Name
                : english ? $"status {e.StatusId}" : $"ステータス{e.StatusId}";
            string pct = e.Percent.ToString("0.#");
            string effect = e.Category switch
            {
                Category.Mitigation => english
                    ? $"mit {pct}% ({ScopeText(e.Scope, true)})"
                    : $"軽減{pct}%（{ScopeText(e.Scope, false)}）",
                Category.DamageUp => english
                    ? $"dmg +{pct}% ({ScopeText(e.Scope, true)})"
                    : $"与ダメージ+{pct}%（{ScopeText(e.Scope, false)}）",
                Category.CritRate => e.Guaranteed
                    ? (english ? "crit guaranteed" : "クリティカル確定")
                    : (english ? $"crit rate +{pct}" : $"クリティカル発動率+{pct}"),
                Category.DirectHitRate => e.Guaranteed
                    ? (english ? "DH guaranteed" : "ダイレクトヒット確定")
                    : (english ? $"DH rate +{pct}" : $"ダイレクトヒット発動率+{pct}"),
                Category.Invuln => english ? "invulnerable" : "無敵",
                Category.InvulnPre => english ? "invuln pre-stage" : "無敵前段階",
                Category.Medicine => english ? "medicine" : "薬品",
                _ => e.Category.ToString(),
            };
            string line = $"{name} {effect}";
            if (e.IsEnemyDebuff)
                line += english ? " [enemy debuff]" : "［敵デバフ］";
            if (e.Conditional)
                line += english ? " [conditional?]" : "［条件付き?］";
            if (e.Remaining > 0f)
                line += english ? $" {e.Remaining:F1}s left" : $" 残り{e.Remaining:F1}秒";
            string? src = e.SourceId != 0 ? sourceName?.Invoke(e.SourceId) : null;
            if (!string.IsNullOrEmpty(src))
                line += english ? $" from {src}" : $" 付与:{src}";
            lines.Add(line);
        }
        return lines;
    }
}

// One unknown status occurrence for the copy report (decision 41).
// Deliberately carries no character name: job, id, remaining time
// and param are enough to identify the status.
public sealed class UnknownOccurrence
{
    public uint StatusId { get; set; }
    public uint JobId { get; set; }
    public bool IsSelf { get; set; }
    public float Remaining { get; set; }
    public int Param { get; set; }
}

public static class UnknownReport
{
    // Plain-text report for pasting into a chat. Same id+job rows
    // collapse to the longest remaining time.
    public static string Format(IReadOnlyList<UnknownOccurrence> occurrences,
        string tableVersion, string verifiedPatch, bool english,
        int enemyCount = -1, bool? inDuty = null, bool? inCombat = null)
    {
        var best = new Dictionary<(uint, uint), UnknownOccurrence>();
        foreach (var o in occurrences)
        {
            var key = (o.StatusId, o.JobId);
            if (!best.TryGetValue(key, out var cur) || o.Remaining > cur.Remaining)
                best[key] = o;
        }
        var lines = new List<string>
        {
            english
                ? $"PartyBuffDisplay unknown statuses (table {tableVersion}, verified patch {verifiedPatch})"
                : $"PartyBuffDisplay 未知ステータス（対応表 {tableVersion}、検証パッチ {verifiedPatch}）",
        };
        if (enemyCount >= 0 || inDuty.HasValue || inCombat.HasValue)
        {
            string ctx = english ? "context:" : "状況:";
            if (inDuty.HasValue)
                ctx += english ? $" inDuty={inDuty.Value}" : $" コンテンツ内={inDuty.Value}";
            if (inCombat.HasValue)
                ctx += english ? $" inCombat={inCombat.Value}" : $" 戦闘中={inCombat.Value}";
            if (enemyCount >= 0)
                ctx += english ? $" enemies={enemyCount}" : $" 敵数={enemyCount}";
            lines.Add(ctx);
        }
        var rows = new List<UnknownOccurrence>(best.Values);
        rows.Sort((a, b) => a.StatusId != b.StatusId
            ? a.StatusId.CompareTo(b.StatusId) : a.JobId.CompareTo(b.JobId));
        foreach (var o in rows)
        {
            string job = Presets.JobName(o.JobId, english);
            string self = o.IsSelf ? (english ? " self" : " 自分") : "";
            lines.Add(english
                ? $"id={o.StatusId} job={job}({o.JobId}){self} remaining={o.Remaining:F1}s param={o.Param}"
                : $"ID={o.StatusId} ジョブ={job}({o.JobId}){self} 残り={o.Remaining:F1}秒 param={o.Param}");
        }
        return string.Join("\n", lines);
    }
}

// Overlay visibility gate (decision 42 adds duty-only). Pure
// combination of the flags SnapshotBuilder reads from the game:
// preview bypasses combat/duty/addon gates for alignment but
// never PvP; duty-only is an outer gate, and inside a duty the
// hide-out-of-combat / always-show-in-duty pair still applies.
public static class DisplayGate
{
    public static bool ShouldShow(
        bool overlayEnabled, bool isPvp, bool previewMode,
        bool gameUiHidden, bool partyAddonVisible, bool isSolo,
        bool soloEnabled, bool cutscene, bool inCombat, bool inDuty,
        int outsideDisplay, int dutyDisplay)
    {
        if (!overlayEnabled) return false;
        if (isPvp) return false;
        if (previewMode) return true;
        if (gameUiHidden) return false;
        if (!partyAddonVisible && !(isSolo && soloEnabled)) return false;
        if (cutscene) return false;
        int gate = inDuty ? dutyDisplay : outsideDisplay;
        if (gate == 2) return false;
        if (gate == 1 && !inCombat) return false;
        return true;
    }
}

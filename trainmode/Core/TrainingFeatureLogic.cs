using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace TrainMode.Core;

internal sealed record CardChoiceOptionSpec(
    string CardId,
    string Title,
    int UpgradeLevel,
    bool WasPicked,
    int OptionIndex);

internal sealed record DeckCardSpec(
    int DeckIndex,
    string CardId,
    int UpgradeLevel,
    int? FloorAddedToDeck);

internal sealed record ObservedReward(
    int HistoryStart,
    IReadOnlyList<(string CardId, int Upgrade)> Options);

internal static class LastCardChoiceLogic
{
    public static IReadOnlyList<CardChoiceOptionSpec> ExtractLastRewardSlice(
        IReadOnlyList<CardChoiceOptionSpec> floorChoices, ObservedReward? observed = null)
    {
        // The log flattens a whole floor and writes the chosen card first, regardless
        // of display order. Only a witnessed boundary can separate multiple offers.
        if (observed == null || observed.HistoryStart < 0 ||
            floorChoices.Count - observed.HistoryStart != observed.Options.Count)
            return Array.Empty<CardChoiceOptionSpec>();
        var slice = floorChoices.Skip(observed.HistoryStart).ToArray();
        if (slice.Length < 2 || slice.Count(c => c.WasPicked) > 1 ||
            !observed.Options.ToHashSet().SetEquals(slice.Select(c => (c.CardId, c.UpgradeLevel))) ||
            slice.Any(c => string.IsNullOrEmpty(c.CardId)) ||
            slice.Select(c => c.CardId).Distinct(StringComparer.Ordinal).Count() != slice.Length)
            return Array.Empty<CardChoiceOptionSpec>();
        return slice;
    }

    public static (int? MatchedDeckIndex, bool UpgradedSince) MatchPickedDeckIndex(
        IReadOnlyList<DeckCardSpec> deck,
        CardChoiceOptionSpec picked,
        int choiceFloor)
    {
        // Two copies gained on the same floor cannot be distinguished by today's
        // upgrade level: the player could have upgraded either one since then.
        DeckCardSpec? match = null;
        foreach (DeckCardSpec d in deck)
        {
            if (!string.Equals(d.CardId, picked.CardId, StringComparison.Ordinal) ||
                d.FloorAddedToDeck != choiceFloor || d.UpgradeLevel < picked.UpgradeLevel)
                continue;
            if (match != null)
                return (null, false);
            match = d;
        }
        return match == null ? (null, false) : (match.DeckIndex, match.UpgradeLevel > picked.UpgradeLevel);
    }
}

internal sealed record DebriefMetrics(
    string RealHeadline,
    string ComparisonHeadline,
    IReadOnlyList<SandboxRunSummary> MatchingSims,
    IReadOnlyList<SandboxRunSummary> AllWithReal);

internal static class PostCombatDebriefLogic
{
    public static DebriefMetrics Build(
        SandboxRunSummary realOutcome,
        IReadOnlyList<SandboxRunSummary> stagedSims,
        string? encounterId)
    {
        var real = realOutcome with
        {
            IsReal = true,
            IsCrossRun = false,
            CandidateLabel = "Real fight",
            SourceKind = TrialSourceKind.RealCombat,
        };
        var practice = stagedSims.Where(s => !s.IsReal && !s.IsCrossRun &&
            s.SourceKind is TrialSourceKind.StagingPractice or TrialSourceKind.WhatIfSim);
        List<SandboxRunSummary> matching = TrialComparison.Scored(practice).Where(s =>
            real.EncounterId == encounterId &&
            TrialComparison.Matches(s, encounterId, real.EffectiveStateId, real.StartHp, real.StartMaxHp, real.StartGold)).ToList();

        static string Result(string source, SandboxRunSummary s)
        {
            string turns = s.TurnsTaken == 1 ? "1 turn" : $"{s.TurnsTaken} turns";
            string potions = s.PotionsUsed.Count == 1 ? "1 potion" : $"{s.PotionsUsed.Count} potions";
            string hp = s.IsWin ? $" · {s.EndHpFinal} HP left ({TrialTableLogic.FormatHpDelta(s)})" : "";
            return $"{source} · {TrialTableLogic.FormatOutcome(s)}{hp} · {turns} · {potions}";
        }
        string realHeadline = Result("Live", real);

        OutcomeRangeStats stats = AltSeedSession.ComputeOutcomeRangeStats(matching);
        string comparison;
        if (stats.Trials == 0)
        {
            comparison = "";
        }
        else if (matching.Count == 1)
        {
            var only = matching[0];
            comparison = Result("Practice", only);
            if (real.IsWin && only.IsWin)
                comparison += $"\nLive vs practice · {AttemptPair.WinDifference(real, only)}";
        }
        else if (stats.Wins > 0)
        {
            string avgStr = TrialTableLogic.FormatSignedOneDecimal(stats.AvgNetHpDelta);
            comparison = stats.Defeats > 0
                ? $"{stats.Wins}/{stats.Trials} practice wins · {stats.Deaths} · average HP change on wins: {avgStr} HP"
                : $"{stats.Wins}/{stats.Trials} practice wins · average HP change: {avgStr} HP";
        }
        else
        {
            comparison = $"{stats.Wins}/{stats.Trials} practice wins · {stats.Deaths}";
        }

        var allWithReal = new List<SandboxRunSummary>(matching.Count + 1);
        allWithReal.AddRange(matching);
        allWithReal.Add(real);
        return new DebriefMetrics(realHeadline, comparison, matching, allWithReal);
    }
}

internal sealed record ShopCartItemSpec(
    string Key,
    string Kind,
    string ShortTitle,
    int Cost,
    bool IsPotion,
    decimal NextPriceFactor = 1m,
    int ExtraPotionSlots = 0);

internal sealed record ShopCartEvaluation(
    int TotalCost,
    int RemainingGold,
    int SelectedPotions,
    int PotionSlots,
    bool LegalOrder,
    string CompactLabel,
    string FullDescription,
    string PackageKey,
    IReadOnlyList<ShopCartItemSpec> Purchases,
    decimal PriceFactor);

internal static class ShopPackageLogic
{
    public static bool CanAddItem(
        int playerGold,
        int currentPotions,
        int maxPotionSlots,
        IReadOnlyList<ShopCartItemSpec> selected,
        int removalCostIfActive,
        ShopCartItemSpec candidate)
    {
        var quote = EvaluateCart(playerGold, currentPotions, maxPotionSlots, selected,
            removalCostIfActive > 0 ? "Removal" : null, removalCostIfActive);
        return CanAppend(quote, currentPotions, candidate);
    }

    public static bool CanAppend(ShopCartEvaluation quote, int currentPotions, ShopCartItemSpec item) =>
        quote.LegalOrder && quote.RemainingGold >= (int)(item.Cost * quote.PriceFactor) &&
        (!item.IsPotion || currentPotions + quote.SelectedPotions < quote.PotionSlots);

    public static ShopCartEvaluation EvaluateCart(
        int playerGold,
        int currentPotions,
        int maxPotionSlots,
        IReadOnlyList<ShopCartItemSpec> selected,
        string? removedCardTitle,
        int removalCost,
        bool hasShopRefillRelic = false,
        int? removalIndex = null)
    {
        // Apply discounts and new slots only to later purchases. The sandbox
        // validates this quote against vanilla hooks before charging each item.
        var ordered = selected.ToList();
        if (!string.IsNullOrEmpty(removedCardTitle))
            ordered.Insert(removalIndex ?? ordered.Count, new ShopCartItemSpec(
                "remove", "Remove", removedCardTitle, removalCost, false));

        var purchases = new List<ShopCartItemSpec>(ordered.Count);
        int total = 0, potions = 0, slots = maxPotionSlots;
        decimal factor = 1m;
        bool legal = true;
        foreach (ShopCartItemSpec item in ordered)
        {
            int cost = (int)(item.Cost * factor);
            purchases.Add(item with { Cost = cost });
            total += cost;
            if (item.IsPotion) potions++;
            if (currentPotions + potions > slots || total > playerGold) legal = false;
            factor *= item.NextPriceFactor;
            slots += item.ExtraPotionSlots;
        }

        static string Token(ShopCartItemSpec item) => (item.Kind == "Remove" ? "-" : "+") + item.ShortTitle;
        string packageKey = purchases.Count == 0 ? "BUY_NOTHING" : string.Join("|",
            purchases.Select(item => $"{item.Key}:{item.Kind}:{item.ShortTitle}:{item.Cost}"));
        string compact = purchases.Count == 0 ? "Buy Nothing" :
            $"{string.Join(", ", purchases.Select(Token))} ({total}g)";
        string details = purchases.Count == 0 ? $"Buy Nothing (0g / {playerGold}g)" :
            string.Join(" → ", purchases.Select(item => $"{Token(item)} ({item.Cost}g)")) +
            $" · Total {total}g (left {playerGold - total}g)";
        if (hasShopRefillRelic && total < playerGold)
            details += " · visible stock only";
        return new ShopCartEvaluation(total, playerGold - total, potions, slots, legal, compact,
            details, packageKey, purchases, factor);
    }
}

internal sealed record MonsterPatternChain(
    IReadOnlyList<string> PrefixStateIds,
    IReadOnlyList<string> LoopStateIds,
    string? TerminalBranchId);

internal static class MonsterPatternLogic
{
    public static string HumanizeStateName(string? stateId)
    {
        if (string.IsNullOrWhiteSpace(stateId))
            return string.Empty;

        string s = stateId.Trim();
        if (s.Equals("randomBranchState", StringComparison.OrdinalIgnoreCase)
            || s.Equals("RANDOM_BRANCH", StringComparison.OrdinalIgnoreCase)
            || s.Equals("RANDOM_MOVE", StringComparison.OrdinalIgnoreCase))
        {
            return "Random";
        }

        // Split camelCase boundaries before normalizing underscores.
        var expanded = new StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (i > 0 && char.IsUpper(c) && char.IsLower(s[i - 1]))
                expanded.Append('_');
            expanded.Append(c);
        }

        List<string> parts = expanded
            .ToString()
            .Split(new[] { '_', '-', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .ToList();

        // Drop noisy suffix/infix tokens like MOVE, STATE, BRANCH when other descriptive words exist.
        var cleaned = new List<string>(parts.Count);
        foreach (string p in parts)
        {
            if ((p.Equals("MOVE", StringComparison.OrdinalIgnoreCase)
                 || p.Equals("STATE", StringComparison.OrdinalIgnoreCase)
                 || p.Equals("BRANCH", StringComparison.OrdinalIgnoreCase))
                && parts.Count > 1)
            {
                continue;
            }
            cleaned.Add(p);
        }
        if (cleaned.Count == 0)
            cleaned = parts;

        for (int i = 0; i < cleaned.Count; i++)
        {
            string w = cleaned[i];
            if (w.Length == 0 || char.IsDigit(w[0]))
                continue;
            cleaned[i] = w.Length == 1
                ? w.ToUpperInvariant()
                : char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant();
        }
        return string.Join(" ", cleaned);
    }

    public static string CleanEffectText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string[] segments = raw.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var formatted = new List<string>(segments.Length);
        foreach (string seg in segments)
        {
            string s = seg.Trim();
            if (s.EndsWith(" -> Player", StringComparison.OrdinalIgnoreCase))
                s = s[..^" -> Player".Length].Trim();
            else if (s.EndsWith(" -> Self", StringComparison.OrdinalIgnoreCase))
                s = s[..^" -> Self".Length].Trim() + " (self)";
            else if (s.EndsWith(" (Self)", StringComparison.OrdinalIgnoreCase))
                s = s[..^" (Self)".Length].Trim();

            if (s.StartsWith("Block +", StringComparison.OrdinalIgnoreCase))
                s = "+" + s["Block +".Length..].Trim() + " Block";
            else if (s.StartsWith("Add ", StringComparison.OrdinalIgnoreCase))
                s = s["Add ".Length..].Trim().Replace(" -> ", " → ", StringComparison.Ordinal);
            else
                s = s.Replace(" -> ", " → ", StringComparison.Ordinal);

            if (!string.IsNullOrEmpty(s))
                formatted.Add(s);
        }
        return string.Join(", ", formatted);
    }

    public static string FormatCombatEffect(string? raw, int? ascensionLevel)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string cleaned = CleanEffectText(raw);
        if (string.IsNullOrWhiteSpace(cleaned))
            return string.Empty;

        if (ascensionLevel.HasValue)
        {
            bool highAsc = ascensionLevel.Value >= 9;
            cleaned = System.Text.RegularExpressions.Regex.Replace(
                cleaned,
                @"([A-Za-z0-9_+.\-]+)\s*\(Asc:([A-Za-z0-9_+.\-]+)\)",
                m => highAsc ? m.Groups[2].Value : m.Groups[1].Value);
        }

        cleaned = cleaned
            .Replace(" * base.CombatState.Players.Count", " × players", StringComparison.Ordinal)
            .Replace("base.CombatState.Players.Count", "players", StringComparison.Ordinal)
            .Replace(" (self)", "", StringComparison.Ordinal)
            .Replace(" → Target", "", StringComparison.Ordinal)
            .Replace("Thorns -", "-", StringComparison.Ordinal)
            .Trim();

        // Compact symbolic fallback identifiers in GeneratedGuideData (e.g. IncreasingIntensityTotalStrength)
        cleaned = System.Text.RegularExpressions.Regex.Replace(
            cleaned,
            @"\b[A-Z][a-z]+(?:[A-Z][a-z0-9]+){2,}\b",
            "scaling");

        return cleaned;
    }

    public static string HumanizeBranchCondition(string? rawCondition)
    {
        if (string.IsNullOrWhiteSpace(rawCondition))
            return string.Empty;

        string s = rawCondition.Trim();
        int whenIdx = s.IndexOf(" when ", StringComparison.Ordinal);
        if (whenIdx >= 0)
            s = s[(whenIdx + " when ".Length)..].Trim();

        if (s.Contains("SlotName == \"first\"", StringComparison.Ordinal) ||
            s.Contains("SlotName == \"wriggler1\"", StringComparison.Ordinal))
            return "Slot 1";
        if (s.Contains("SlotName == \"second\"", StringComparison.Ordinal) ||
            s.Contains("SlotName == \"wriggler2\"", StringComparison.Ordinal))
            return "Slot 2";
        if (s.Contains("SlotName == \"third\"", StringComparison.Ordinal) ||
            s.Contains("SlotName == \"wriggler3\"", StringComparison.Ordinal))
            return "Slot 3";
        if (s.Contains("SlotName == \"fourth\"", StringComparison.Ordinal) ||
            s.Contains("SlotName == \"wriggler4\"", StringComparison.Ordinal))
            return "Slot 4";

        if (s == "IsFront") return "Front";
        if (s == "!IsFront") return "Back";
        if (s == "IsAlone") return "Alone";
        if (s == "IsOffBalance") return "Off-Balance";
        if (s == "!IsOffBalance") return "Balanced";
        if (s == "CanFabricate") return "Can summon";
        if (s == "!CanFabricate") return "Board full";
        if (s == "CanLay") return "Can lay";
        if (s == "!CanLay") return "Board full";
        if (s == "HasAmalgamDied") return "Minion dead";
        if (s == "!HasAmalgamDied") return "Minion alive";
        if (s == "Respawns < 2") return "Respawns < 2";
        if (s == "Respawns >= 2") return "Phase 3";
        if (s == "_curseOfKnowledgeCounter < 3") return "Uses < 3";
        if (s == "_curseOfKnowledgeCounter >= 3") return "Uses 3+";

        if (s.Contains("CurrentHp < ", StringComparison.Ordinal) && s.Contains("MaxHp / 2", StringComparison.Ordinal))
            return s.Contains("!HasBeetleCharged", StringComparison.Ordinal) ? "1st <50% HP" : "< 50% HP";
        if (s.Contains("CurrentHp >= ", StringComparison.Ordinal) && s.Contains("MaxHp / 2", StringComparison.Ordinal))
            return s.Contains("HasBeetleCharged", StringComparison.Ordinal) ? "Charged / ≥50%" : "≥ 50% HP";

        s = s.Replace("Creature.", "", StringComparison.Ordinal)
             .Replace("base.", "", StringComparison.Ordinal)
             .Replace("_", " ", StringComparison.Ordinal)
             .Trim();
        return s.Length > 22 ? s[..21] + "…" : s;
    }

    public static Dictionary<string, string> ParsePerTargetBranchConditions(
        IReadOnlyList<string>? rawBranchConditions,
        string? branchId = null)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (rawBranchConditions == null)
            return map;

        foreach (string raw in rawBranchConditions)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            int arrow = raw.IndexOf("->", StringComparison.Ordinal);
            int whenIdx = raw.IndexOf(" when ", StringComparison.Ordinal);
            if (arrow <= 0 || whenIdx <= arrow + 2)
                continue;

            string src = raw[..arrow].Trim();
            if (!string.IsNullOrEmpty(branchId) && !string.Equals(src, branchId, StringComparison.OrdinalIgnoreCase))
                continue;

            string target = raw[(arrow + 2)..whenIdx].Trim();
            string cond = HumanizeBranchCondition(raw[(whenIdx + 6)..]);
            if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(cond))
                continue;

            if (map.TryGetValue(target, out string? existing))
            {
                if (!existing.Contains(cond, StringComparison.OrdinalIgnoreCase))
                    map[target] = $"{existing} / {cond}";
            }
            else
            {
                map[target] = cond;
            }
        }
        return map;
    }

    public static MonsterPatternChain AnalyzePatternChain(
        string? initialStateId,
        IReadOnlyList<(string StateId, string NextStateId)> moves)
    {
        if (string.IsNullOrEmpty(initialStateId) || moves.Count == 0)
            return new MonsterPatternChain(Array.Empty<string>(), Array.Empty<string>(), initialStateId);

        var nextByState = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string sid, string nid) in moves)
            nextByState[sid] = nid;

        var visitedIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var path = new List<string>();
        string current = initialStateId;

        while (!string.IsNullOrEmpty(current) && path.Count < 16)
        {
            if (visitedIndex.TryGetValue(current, out int loopStart))
            {
                List<string> prefix = path.Take(loopStart).ToList();
                List<string> loop = path.Skip(loopStart).ToList();
                return new MonsterPatternChain(prefix, loop, null);
            }

            if (!nextByState.TryGetValue(current, out string? next))
            {
                // Hit a random or conditional branch state
                return new MonsterPatternChain(path, Array.Empty<string>(), current);
            }

            visitedIndex[current] = path.Count;
            path.Add(current);
            current = next;
        }

        return new MonsterPatternChain(path, Array.Empty<string>(), null);
    }
}

internal enum BehaviorNodeKind
{
    Move,
    RandomBranch,
    ConditionalBranch,
}

internal enum BehaviorIntentKind
{
    Unknown,
    Attack,
    MultiAttack,
    Debuff,
    Buff,
    Block,
    Status,
    Summon,
    Escape,
    Sleep,
}

internal enum BehaviorRepeatType
{
    CannotRepeat,
    UseOnlyOnce,
    CanRepeatXTimes,
    CanRepeatForever,
}

internal enum BehaviorEdgeSide
{
    Left,
    Right,
    Top,
    Bottom,
}

internal sealed record BehaviorIntentSpec(
    int IntentTypeInt,
    string Label,
    int LiveDamage,
    int BaseDamage,
    int Repeats,
    bool IsAttack);

internal sealed record BehaviorRandomRule(
    string StateId,
    double BaseProbability,
    BehaviorRepeatType RepeatType,
    int MaxTimes,
    int Cooldown,
    float RawWeight);

internal readonly record struct BehaviorHistoryEntry(string Id, bool IsMove = true);

internal sealed record BehaviorLiveRandomResult(
    string StateId,
    double BaseProbability,
    double LiveNextTurnProbability,
    bool IsBlockedNextTurn,
    string RuleLabel,
    string? BlockedReason);

internal sealed record BehaviorGraphNodeInput(
    string Id,
    string Title,
    string IntentBadge,
    string DetailText,
    BehaviorNodeKind Kind,
    BehaviorIntentKind IntentKind,
    string NextStateId,
    bool MustPerformOnce,
    bool IsInitial,
    bool IsCurrent,
    IReadOnlyList<BehaviorIntentSpec>? Intents = null,
    bool IsNext = false,
    bool IsBlockedNextTurn = false,
    string? BlockedReason = null,
    string? PoolOddsText = null,
    string? PoolRuleText = null,
    string? PoolGroupId = null,
    IReadOnlyList<BehaviorRandomRule>? RandomRules = null);

internal sealed record BehaviorGraphEdgeInput(
    string FromId,
    string ToId,
    string Label,
    bool IsLoopBack,
    bool IsBranchOption);

internal sealed record BehaviorPoolGroupLayout(
    string Id,
    string Title,
    bool IsInitial,
    bool IsActiveNext,
    int Column,
    int Band,
    float X,
    float Y,
    float Width,
    float Height);

internal sealed record BehaviorGraphNodeLayout(
    BehaviorGraphNodeInput Input,
    int Column,
    int Band,
    int Row,
    float X,
    float Y,
    float Width,
    float Height,
    string? PoolGroupId = null);

internal sealed record BehaviorGraphEdgeLayout(
    string FromId,
    string ToId,
    string Label,
    bool IsLoopBack,
    bool IsBranchOption,
    bool IsHighlighted,
    int CurveLane,
    BehaviorEdgeSide FromSide,
    BehaviorEdgeSide ToSide,
    float StartX,
    float StartY,
    float EndX,
    float EndY,
    float GlobalLoopBottomY);

internal sealed record BehaviorGraphLayout(
    IReadOnlyList<BehaviorGraphNodeLayout> Nodes,
    IReadOnlyList<BehaviorGraphEdgeLayout> Edges,
    IReadOnlyList<BehaviorPoolGroupLayout> Pools,
    float TotalWidth,
    float TotalHeight);

internal static class MonsterBehaviorGraphLogic
{
    public const float MoveNodeWidth = 238f;
    public const float BranchNodeWidth = 172f;
    public const float BranchNodeHeight = 58f;
    public const float PoolMemberWidth = 232f;
    public const float PoolHeaderHeight = 34f;
    public const float PoolPadX = 12f;
    public const float PoolPadBottom = 12f;
    public const float PoolInnerGap = 10f;
    public const float ColumnGap = 64f;
    public const float RowGap = 18f;
    public const float BandGap = 62f;
    public const float PadX = 18f;
    public const float PadTop = 16f;
    public const float PadBottom = 22f;
    public const float LoopBaseOffset = 22f;
    public const float LoopLaneSpacing = 26f;

    public static float EstimateMoveNodeHeight(BehaviorGraphNodeInput node, float width)
    {
        float h = node.IsCurrent ? 88f : 72f;
        if (!string.IsNullOrEmpty(node.DetailText))
        {
            int charsPerLine = Math.Max(14, (int)MathF.Floor((width - 24f) / 8.2f));
            int lines = Math.Max(1, (int)Math.Ceiling(node.DetailText.Length / (double)charsPerLine));
            lines = Math.Min(3, lines);
            h += 10f + lines * 18f;
        }
        if (!string.IsNullOrEmpty(node.PoolOddsText))
            h += 22f;
        return h;
    }

    public static IReadOnlyDictionary<string, BehaviorLiveRandomResult> ComputeLiveRandomOdds(
        IReadOnlyList<BehaviorRandomRule> rules,
        IReadOnlyList<BehaviorHistoryEntry> stateLog)
    {
        var result = new Dictionary<string, BehaviorLiveRandomResult>(StringComparer.Ordinal);
        if (rules.Count == 0)
            return result;

        // Vanilla logs a roll before displaying its intent. Forced changes do not append a roll.
        var liveWeights = new List<(BehaviorRandomRule Rule, float LiveWeight, bool Blocked, string? Reason, string RuleLabel)>(rules.Count);
        float totalLive = 0f;

        foreach (BehaviorRandomRule rule in rules)
        {
            string baseRule = rule.RepeatType switch
            {
                BehaviorRepeatType.CannotRepeat => "no repeat",
                BehaviorRepeatType.UseOnlyOnce => "once",
                BehaviorRepeatType.CanRepeatXTimes => $"max {rule.MaxTimes}x",
                BehaviorRepeatType.CanRepeatForever => "",
                _ => "",
            };
            if (rule.Cooldown > 0)
                baseRule = string.IsNullOrEmpty(baseRule) ? $"cd {rule.Cooldown}" : $"{baseRule}, cd {rule.Cooldown}";

            bool blocked = false;
            string? reason = null;

            if (rule.RepeatType == BehaviorRepeatType.UseOnlyOnce)
            {
                blocked = stateLog.Any(entry => entry.Id == rule.StateId);
                if (blocked)
                    reason = "used";
            }
            else if (rule.RepeatType != BehaviorRepeatType.CanRepeatForever)
            {
                int limit = rule.RepeatType == BehaviorRepeatType.CannotRepeat ? 1 : rule.MaxTimes;
                blocked = stateLog.Count >= limit;
                for (int i = 1; blocked && i <= limit; i++)
                    blocked = stateLog[^i].Id == rule.StateId;
                if (blocked)
                    reason = limit == 1 ? "no repeat" : $"max {limit}x";
            }

            // Only cooldowns filter out non-move states. Repeat limits use the full log.
            int remaining = rule.Cooldown;
            for (int i = stateLog.Count - 1; !blocked && remaining > 0 && i >= 0; i--)
            {
                if (!stateLog[i].IsMove)
                    continue;
                remaining--;
                if (stateLog[i].Id == rule.StateId)
                {
                    blocked = true;
                    reason = $"cd {rule.Cooldown}";
                }
            }

            float w = blocked ? 0f : Math.Max(0f, rule.RawWeight);
            totalLive += w;
            liveWeights.Add((rule, w, blocked, reason, baseRule));
        }

        foreach (var entry in liveWeights)
        {
            double liveProb = totalLive > 0f ? entry.LiveWeight / (double)totalLive : 0.0;
            result[entry.Rule.StateId] = new BehaviorLiveRandomResult(
                entry.Rule.StateId,
                entry.Rule.BaseProbability,
                liveProb,
                entry.Blocked,
                entry.RuleLabel,
                entry.Reason);
        }

        return result;
    }

    public static BehaviorGraphLayout BuildLayout(
        IReadOnlyList<BehaviorGraphNodeInput> rawNodes,
        IReadOnlyList<BehaviorGraphEdgeInput> rawEdges,
        IReadOnlyList<BehaviorHistoryEntry>? stateLog = null)
    {
        if (rawNodes.Count == 0)
            return new BehaviorGraphLayout(Array.Empty<BehaviorGraphNodeLayout>(), Array.Empty<BehaviorGraphEdgeLayout>(), Array.Empty<BehaviorPoolGroupLayout>(), 280f, 120f);

        var byId = new Dictionary<string, BehaviorGraphNodeInput>(StringComparer.Ordinal);
        var order = new List<BehaviorGraphNodeInput>(rawNodes.Count);
        foreach (BehaviorGraphNodeInput n in rawNodes)
        {
            if (byId.TryAdd(n.Id, n))
                order.Add(n);
        }

        var rawAdj = new Dictionary<string, List<BehaviorGraphEdgeInput>>(StringComparer.Ordinal);
        foreach (BehaviorGraphNodeInput n in order)
            rawAdj[n.Id] = new List<BehaviorGraphEdgeInput>();
        foreach (BehaviorGraphEdgeInput e in rawEdges)
        {
            if (byId.ContainsKey(e.FromId) && byId.ContainsKey(e.ToId))
                rawAdj[e.FromId].Add(e);
        }

        // Identify single-turn "NOW" move and its deterministic NEXT follow-up (or next branch).
        BehaviorGraphNodeInput? nowNode = order.FirstOrDefault(n => n.IsCurrent);
        string? nowNextId = nowNode != null && !string.IsNullOrEmpty(nowNode.NextStateId) && byId.ContainsKey(nowNode.NextStateId)
            ? nowNode.NextStateId
            : null;
        stateLog ??= Array.Empty<BehaviorHistoryEntry>();

        // Collapse self-looping RandomBranch states into clean Random Pool group containers.
        var collapsedPools = new Dictionary<string, List<BehaviorGraphNodeInput>>(StringComparer.Ordinal);
        var poolLiveOddsByBranch = new Dictionary<string, IReadOnlyDictionary<string, BehaviorLiveRandomResult>>(StringComparer.Ordinal);
        var nodeToPoolId = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (BehaviorGraphNodeInput n in order)
        {
            if (n.Kind != BehaviorNodeKind.RandomBranch)
                continue;
            List<BehaviorGraphEdgeInput> outEdges = rawAdj[n.Id];
            if (n.RandomRules is { Count: > 0 })
            {
                var liveMap = ComputeLiveRandomOdds(n.RandomRules, stateLog);
                poolLiveOddsByBranch[n.Id] = liveMap;

                // Options outside a collapsed pool show odds on their connecting edges.
                if (n.Id == nowNextId)
                {
                    for (int i = 0; i < outEdges.Count; i++)
                    {
                        var edge = outEdges[i];
                        if (!liveMap.TryGetValue(edge.ToId, out var option))
                            continue;
                        string pct = $"{option.LiveNextTurnProbability * 100.0:0.#}%";
                        string label = string.IsNullOrEmpty(option.RuleLabel) ? pct : $"{pct} · {option.RuleLabel}";
                        outEdges[i] = edge with { Label = label };
                    }
                }
            }
            if (outEdges.Count < 2)
                continue;

            var directLoopMembers = new List<BehaviorGraphNodeInput>();
            foreach (BehaviorGraphEdgeInput oe in outEdges)
            {
                if (!byId.TryGetValue(oe.ToId, out BehaviorGraphNodeInput? member))
                    continue;
                if (member.Kind == BehaviorNodeKind.Move &&
                    !nodeToPoolId.ContainsKey(member.Id) &&
                    !member.IsInitial &&
                    (string.Equals(member.NextStateId, n.Id, StringComparison.Ordinal) || string.IsNullOrEmpty(member.NextStateId)))
                {
                    directLoopMembers.Add(member);
                }
            }

            // Collapse into a Pool whenever >= 2 options return straight to this RandomBranch (or all options have nowhere else to go).
            if (directLoopMembers.Count >= 2 || (directLoopMembers.Count >= 1 && directLoopMembers.Count == outEdges.Count))
            {
                collapsedPools[n.Id] = directLoopMembers;
                foreach (BehaviorGraphNodeInput m in directLoopMembers)
                    nodeToPoolId[m.Id] = n.Id;
            }
        }

        // Apply IsNext / pool odds / lockout metadata to node copies.
        var updatedById = new Dictionary<string, BehaviorGraphNodeInput>(order.Count, StringComparer.Ordinal);
        foreach (BehaviorGraphNodeInput n in order)
        {
            bool markNext = nowNextId != null && string.Equals(n.Id, nowNextId, StringComparison.Ordinal) && !n.IsCurrent;
            string? oddsText = n.PoolOddsText;
            string? ruleText = n.PoolRuleText;
            bool blockedNext = n.IsBlockedNextTurn;
            string? blockedReason = n.BlockedReason;

            if (nodeToPoolId.TryGetValue(n.Id, out string? ownerPoolId))
            {
                bool poolIsActiveNext = string.Equals(nowNextId, ownerPoolId, StringComparison.Ordinal);
                if (poolLiveOddsByBranch.TryGetValue(ownerPoolId, out IReadOnlyDictionary<string, BehaviorLiveRandomResult>? liveMap) &&
                    liveMap.TryGetValue(n.Id, out BehaviorLiveRandomResult? live))
                {
                    if (poolIsActiveNext)
                    {
                        oddsText = live.IsBlockedNextTurn ? "0%" : $"{live.LiveNextTurnProbability * 100.0:0.#}%";
                        blockedNext = live.IsBlockedNextTurn;
                        blockedReason = live.BlockedReason;
                        if (string.IsNullOrEmpty(ruleText))
                            ruleText = live.RuleLabel;
                        if (!live.IsBlockedNextTurn && live.LiveNextTurnProbability > 0.001)
                            markNext = true;
                    }
                    else
                    {
                        oddsText = live.BaseProbability > 0.0 ? $"{live.BaseProbability * 100.0:0.#}%" : "?%";
                        if (string.IsNullOrEmpty(ruleText))
                            ruleText = live.RuleLabel;
                    }
                }
                else
                {
                    BehaviorGraphEdgeInput? branchEdge = rawAdj[ownerPoolId].FirstOrDefault(e => string.Equals(e.ToId, n.Id, StringComparison.Ordinal));
                    if (branchEdge != null && !string.IsNullOrEmpty(branchEdge.Label))
                    {
                        string[] parts = branchEdge.Label.Split(" · ", 2, StringSplitOptions.None);
                        oddsText = parts[0].Trim();
                        if (parts.Length > 1)
                            ruleText = parts[1].Trim();
                    }
                }
            }

            updatedById[n.Id] = n with
            {
                IsNext = n.IsNext || markNext,
                IsBlockedNextTurn = blockedNext,
                BlockedReason = blockedReason,
                PoolOddsText = oddsText,
                PoolRuleText = ruleText,
                PoolGroupId = nodeToPoolId.TryGetValue(n.Id, out string? pid) ? pid : null,
            };
        }

        // Top-level graph items for BFS: all non-pooled nodes (note RandomBranch IDs in collapsedPools represent their Pool container).
        var topItems = new List<BehaviorGraphNodeInput>();
        foreach (BehaviorGraphNodeInput n in order)
        {
            if (nodeToPoolId.ContainsKey(n.Id))
                continue;
            topItems.Add(updatedById[n.Id]);
        }

        var topAdj = new Dictionary<string, List<BehaviorGraphEdgeInput>>(StringComparer.Ordinal);
        foreach (BehaviorGraphNodeInput item in topItems)
            topAdj[item.Id] = new List<BehaviorGraphEdgeInput>();

        foreach (BehaviorGraphNodeInput src in topItems)
        {
            foreach (BehaviorGraphEdgeInput e in rawAdj[src.Id])
            {
                // Skip RandomBranch -> its own collapsed members
                if (collapsedPools.ContainsKey(src.Id) && nodeToPoolId.TryGetValue(e.ToId, out string? mp) && mp == src.Id)
                    continue;
                string resolvedTo = nodeToPoolId.TryGetValue(e.ToId, out string? tp) ? tp : e.ToId;
                topAdj[src.Id].Add(e with { ToId = resolvedTo });
            }

            // Also lift outgoing edges from members INSIDE a collapsed pool to outside targets
            if (collapsedPools.TryGetValue(src.Id, out List<BehaviorGraphNodeInput>? members))
            {
                foreach (BehaviorGraphNodeInput member in members)
                {
                    foreach (BehaviorGraphEdgeInput me in rawAdj[member.Id])
                    {
                        if (string.Equals(me.ToId, src.Id, StringComparison.Ordinal))
                            continue; // internal pool self-loop suppressed
                        string resolvedTo = nodeToPoolId.TryGetValue(me.ToId, out string? tp) ? tp : me.ToId;
                        if (string.Equals(resolvedTo, src.Id, StringComparison.Ordinal))
                            continue;
                        topAdj[src.Id].Add(me with { FromId = src.Id, ToId = resolvedTo });
                    }
                }
            }
        }

        // Compute top-level columns via BFS from IsInitial (prefer initial non-pooled item; fallback to first).
        var colOf = new Dictionary<string, int>(StringComparer.Ordinal);
        BehaviorGraphNodeInput? startTop = topItems.FirstOrDefault(n => n.IsInitial) ?? topItems.FirstOrDefault();
        if (startTop != null)
        {
            var q = new Queue<string>();
            colOf[startTop.Id] = 0;
            q.Enqueue(startTop.Id);
            while (q.Count > 0)
            {
                string cur = q.Dequeue();
                int c = colOf[cur];
                foreach (BehaviorGraphEdgeInput edge in topAdj[cur])
                {
                    if (!colOf.ContainsKey(edge.ToId))
                    {
                        colOf[edge.ToId] = c + 1;
                        q.Enqueue(edge.ToId);
                    }
                }
            }
        }

        // Serpentine band wrapping for main reachable component (max 4 cols wide: band 0 L->R, band 1 R->L),
        // followed by clean Left-to-Right sub-bands for any disconnected phase chains (e.g. WaterfallGiant AboutToBlow->Explode).
        const int maxColsPerBand = 4;
        int mainMaxCol = colOf.Count > 0 ? colOf.Values.Max() : 0;
        int nextDisconnectedBand = (mainMaxCol / maxColsPerBand) + 1;

        var visualBandOf = new Dictionary<string, int>(StringComparer.Ordinal);
        var visualColOf = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (BehaviorGraphNodeInput n in topItems)
        {
            if (!colOf.TryGetValue(n.Id, out int rawC))
                continue;
            int band = mainMaxCol >= maxColsPerBand ? rawC / maxColsPerBand : 0;
            int localCol = rawC % maxColsPerBand;
            int visCol = (band & 1) == 1 ? (maxColsPerBand - 1 - localCol) : localCol;
            visualBandOf[n.Id] = band;
            visualColOf[n.Id] = visCol;
        }

        // Run separate BFS per unvisited connected component on its own dedicated Band (L->R),
        // seeding unvisited roots with lowest incoming degree first (e.g. AboutToBlow before Explode).
        var unvisitedInDeg = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (BehaviorGraphNodeInput n in topItems)
            unvisitedInDeg[n.Id] = 0;
        foreach (BehaviorGraphNodeInput src in topItems)
        {
            if (colOf.ContainsKey(src.Id))
                continue;
            foreach (BehaviorGraphEdgeInput e in topAdj[src.Id])
            {
                if (!colOf.ContainsKey(e.ToId) && !string.Equals(e.FromId, e.ToId, StringComparison.Ordinal))
                    unvisitedInDeg[e.ToId] = unvisitedInDeg.GetValueOrDefault(e.ToId) + 1;
            }
        }

        foreach (BehaviorGraphNodeInput seed in topItems.Where(n => !colOf.ContainsKey(n.Id)).OrderBy(n => unvisitedInDeg[n.Id]).ToList())
        {
            if (colOf.ContainsKey(seed.Id))
                continue;

            int bandIdx = nextDisconnectedBand++;
            int baseGlobalCol = bandIdx * maxColsPerBand;
            var subQ = new Queue<string>();
            colOf[seed.Id] = baseGlobalCol;
            visualBandOf[seed.Id] = bandIdx;
            visualColOf[seed.Id] = 0;
            subQ.Enqueue(seed.Id);

            while (subQ.Count > 0)
            {
                string cur = subQ.Dequeue();
                int curLocal = colOf[cur] - baseGlobalCol;
                foreach (BehaviorGraphEdgeInput edge in topAdj[cur])
                {
                    if (!colOf.ContainsKey(edge.ToId))
                    {
                        int nextLocal = curLocal + 1;
                        int extraBand = nextLocal / maxColsPerBand;
                        int b = bandIdx + extraBand;
                        nextDisconnectedBand = Math.Max(nextDisconnectedBand, b + 1);
                        int lc = nextLocal % maxColsPerBand;
                        int vc = (extraBand & 1) == 1 ? (maxColsPerBand - 1 - lc) : lc;
                        colOf[edge.ToId] = baseGlobalCol + nextLocal;
                        visualBandOf[edge.ToId] = b;
                        visualColOf[edge.ToId] = vc;
                        subQ.Enqueue(edge.ToId);
                    }
                }
            }
        }

        // Compute top-item dimensions before laying out bands/columns.
        var topWidths = new Dictionary<string, float>(StringComparer.Ordinal);
        var topHeights = new Dictionary<string, float>(StringComparer.Ordinal);
        var poolMemberCols = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (BehaviorGraphNodeInput n in topItems)
        {
            if (collapsedPools.TryGetValue(n.Id, out List<BehaviorGraphNodeInput>? members))
            {
                int colsInPool = members.Count >= 4 ? 2 : 1;
                poolMemberCols[n.Id] = colsInPool;
                float pw = colsInPool == 2
                    ? PoolPadX * 2f + PoolMemberWidth * 2f + PoolInnerGap
                    : PoolPadX * 2f + PoolMemberWidth;
                int rowsInPool = (int)Math.Ceiling(members.Count / (double)colsInPool);
                float bodyH = 0f;
                for (int r = 0; r < rowsInPool; r++)
                {
                    float rowH = 0f;
                    for (int c = 0; c < colsInPool; c++)
                    {
                        int idx = r * colsInPool + c;
                        if (idx >= members.Count) break;
                        rowH = Math.Max(rowH, EstimateMoveNodeHeight(updatedById[members[idx].Id], PoolMemberWidth));
                    }
                    bodyH += rowH + (r > 0 ? PoolInnerGap : 0f);
                }
                topWidths[n.Id] = pw;
                topHeights[n.Id] = PoolHeaderHeight + bodyH + PoolPadBottom;
            }
            else if (n.Kind == BehaviorNodeKind.Move)
            {
                topWidths[n.Id] = MoveNodeWidth;
                topHeights[n.Id] = EstimateMoveNodeHeight(n, MoveNodeWidth);
            }
            else
            {
                topWidths[n.Id] = BranchNodeWidth;
                topHeights[n.Id] = BranchNodeHeight;
            }
        }

        // Organize top-items by (Band, VisualCol) and compute consistent column X positions across bands.
        var bandColGroups = new Dictionary<(int Band, int VisCol), List<BehaviorGraphNodeInput>>();
        var maxWidthByVisCol = new Dictionary<int, float>();
        var maxBandHeight = new Dictionary<int, float>();

        foreach (BehaviorGraphNodeInput n in topItems)
        {
            int b = visualBandOf[n.Id];
            int vc = visualColOf[n.Id];
            var key = (b, vc);
            if (!bandColGroups.TryGetValue(key, out List<BehaviorGraphNodeInput>? cell))
            {
                cell = new List<BehaviorGraphNodeInput>();
                bandColGroups[key] = cell;
            }
            cell.Add(n);

            maxWidthByVisCol[vc] = Math.Max(maxWidthByVisCol.GetValueOrDefault(vc), topWidths[n.Id]);
        }

        var sortedVisCols = maxWidthByVisCol.Keys.OrderBy(x => x).ToList();
        var colXByVisCol = new Dictionary<int, float>();
        float xCursor = PadX;
        foreach (int vc in sortedVisCols)
        {
            colXByVisCol[vc] = xCursor;
            xCursor += maxWidthByVisCol[vc] + ColumnGap;
        }
        float totalW = Math.Max(340f, xCursor - ColumnGap + PadX);

        int maxBand = visualBandOf.Count > 0 ? visualBandOf.Values.Max() : 0;
        for (int b = 0; b <= maxBand; b++)
        {
            float bandH = 0f;
            foreach (int vc in sortedVisCols)
            {
                if (!bandColGroups.TryGetValue((b, vc), out List<BehaviorGraphNodeInput>? cell))
                    continue;
                float cellH = cell.Sum(item => topHeights[item.Id]) + Math.Max(0, cell.Count - 1) * RowGap;
                bandH = Math.Max(bandH, cellH);
            }
            maxBandHeight[b] = bandH;
        }

        var bandStartY = new Dictionary<int, float>();
        float yCursor = PadTop;
        for (int b = 0; b <= maxBand; b++)
        {
            bandStartY[b] = yCursor;
            yCursor += maxBandHeight[b] + BandGap;
        }

        var topBoxById = new Dictionary<string, (float X, float Y, float W, float H)>(StringComparer.Ordinal);
        var laidOutNodes = new List<BehaviorGraphNodeLayout>(order.Count);
        var laidOutPools = new List<BehaviorPoolGroupLayout>(collapsedPools.Count);

        for (int b = 0; b <= maxBand; b++)
        {
            float bTop = bandStartY[b];
            float bMaxH = maxBandHeight[b];
            foreach (int vc in sortedVisCols)
            {
                if (!bandColGroups.TryGetValue((b, vc), out List<BehaviorGraphNodeInput>? cell))
                    continue;
                float cellColW = maxWidthByVisCol[vc];
                float cellTotalH = cell.Sum(item => topHeights[item.Id]) + Math.Max(0, cell.Count - 1) * RowGap;
                float curY = bTop + Math.Max(0f, (bMaxH - cellTotalH) * 0.5f);

                for (int r = 0; r < cell.Count; r++)
                {
                    BehaviorGraphNodeInput item = cell[r];
                    float iw = topWidths[item.Id];
                    float ih = topHeights[item.Id];
                    float ix = colXByVisCol[vc] + (cellColW - iw) * 0.5f;
                    topBoxById[item.Id] = (ix, curY, iw, ih);

                    if (collapsedPools.TryGetValue(item.Id, out List<BehaviorGraphNodeInput>? members))
                    {
                        bool anyMemberCurrent = members.Any(m => updatedById[m.Id].IsCurrent);
                        bool poolActiveNext = string.Equals(nowNextId, item.Id, StringComparison.Ordinal) || anyMemberCurrent;
                        bool anyRepeatLimit = members.Any(m =>
                        {
                            string? rt = updatedById[m.Id].PoolRuleText;
                            return !string.IsNullOrEmpty(rt);
                        });
                        string poolTitle = anyRepeatLimit ? "Random Pool · Repeat Rules" : "Random Pool";

                        laidOutPools.Add(new BehaviorPoolGroupLayout(
                            item.Id,
                            poolTitle,
                            item.IsInitial,
                            poolActiveNext,
                            colOf[item.Id],
                            b,
                            ix,
                            curY,
                            iw,
                            ih));

                        int colsInPool = poolMemberCols[item.Id];
                        int rowsInPool = (int)Math.Ceiling(members.Count / (double)colsInPool);
                        float my = curY + PoolHeaderHeight;
                        for (int pr = 0; pr < rowsInPool; pr++)
                        {
                            float rowH = 0f;
                            for (int pc = 0; pc < colsInPool; pc++)
                            {
                                int midx = pr * colsInPool + pc;
                                if (midx >= members.Count) break;
                                BehaviorGraphNodeInput member = updatedById[members[midx].Id];
                                float mh = EstimateMoveNodeHeight(member, PoolMemberWidth);
                                rowH = Math.Max(rowH, mh);
                                float mx = ix + PoolPadX + pc * (PoolMemberWidth + PoolInnerGap);
                                laidOutNodes.Add(new BehaviorGraphNodeLayout(member, colOf[item.Id], b, pr, mx, my, PoolMemberWidth, mh, item.Id));
                            }
                            my += rowH + PoolInnerGap;
                        }
                    }
                    else
                    {
                        laidOutNodes.Add(new BehaviorGraphNodeLayout(item, colOf[item.Id], b, r, ix, curY, iw, ih));
                    }

                    curY += ih + RowGap;
                }
            }
        }

        var rowInCell = new Dictionary<string, int>(StringComparer.Ordinal);
        var cellCountOf = new Dictionary<(int Band, int VisCol), int>();
        foreach (var kv in bandColGroups)
        {
            cellCountOf[kv.Key] = kv.Value.Count;
            for (int r = 0; r < kv.Value.Count; r++)
                rowInCell[kv.Value[r].Id] = r;
        }
        int maxGlobalVisCol = sortedVisCols.Count > 0 ? sortedVisCols.Max() : 0;

        // Track nodes receiving a vertical incoming edge from (Band - 1, same VisCol) so BandGap return
        // edges do not exit out of that same Top edge and cross vertical branch labels (e.g. FrogKnight).
        var hasIncomingInBandGapSameCol = new HashSet<string>(StringComparer.Ordinal);
        foreach (BehaviorGraphNodeInput src in topItems)
        {
            int srcBand = visualBandOf[src.Id];
            int srcVisCol = visualColOf[src.Id];
            foreach (BehaviorGraphEdgeInput e in topAdj[src.Id])
            {
                if (visualBandOf.TryGetValue(e.ToId, out int dstBand) &&
                    visualColOf.TryGetValue(e.ToId, out int dstVisCol) &&
                    dstBand == srcBand + 1 &&
                    dstVisCol == srcVisCol)
                {
                    hasIncomingInBandGapSameCol.Add(e.ToId);
                }
            }
        }

        float globalContentBottom = PadTop;
        foreach (BehaviorGraphNodeLayout n in laidOutNodes)
            globalContentBottom = Math.Max(globalContentBottom, n.Y + n.Height);
        foreach (BehaviorPoolGroupLayout p in laidOutPools)
            globalContentBottom = Math.Max(globalContentBottom, p.Y + p.Height);

        // Build final edges with zero-card-crossing loop-back routing and outer gutters.
        var finalEdges = new List<BehaviorGraphEdgeLayout>();
        var seenEdges = new HashSet<string>(StringComparer.Ordinal);
        int bottomLoopLane = 0;
        int bandGapLane = 0;
        int sideLoopCount = 0;

        foreach (BehaviorGraphNodeInput src in topItems)
        {
            if (!topBoxById.TryGetValue(src.Id, out var fromBox))
                continue;
            int fromLogicalCol = colOf[src.Id];
            int fromVisCol = visualColOf[src.Id];
            int fromBand = visualBandOf[src.Id];
            bool hasNodeBelow = topItems.Any(other =>
                !string.Equals(other.Id, src.Id, StringComparison.Ordinal) &&
                visualColOf[other.Id] == fromVisCol &&
                (visualBandOf[other.Id] > fromBand ||
                 (visualBandOf[other.Id] == fromBand && rowInCell[other.Id] > rowInCell[src.Id])));
            bool hasNodeAbove = topItems.Any(other =>
                !string.Equals(other.Id, src.Id, StringComparison.Ordinal) &&
                visualBandOf[other.Id] == fromBand &&
                visualColOf[other.Id] == fromVisCol &&
                rowInCell[other.Id] < rowInCell[src.Id]);

            foreach (BehaviorGraphEdgeInput edge in topAdj[src.Id])
            {
                if (!topBoxById.TryGetValue(edge.ToId, out var toBox))
                    continue;
                string key = $"{edge.FromId}->{edge.ToId}|{edge.Label}";
                if (!seenEdges.Add(key))
                    continue;

                int toLogicalCol = colOf[edge.ToId];
                int toVisCol = visualColOf[edge.ToId];
                int toBand = visualBandOf[edge.ToId];

                bool isLoop = edge.IsLoopBack || toLogicalCol <= fromLogicalCol || toBand < fromBand;
                bool isHighlighted = nowNode != null &&
                                     (string.Equals(edge.FromId, nowNode.Id, StringComparison.Ordinal) ||
                                      (nodeToPoolId.TryGetValue(nowNode.Id, out string? nPid) && string.Equals(edge.FromId, nPid, StringComparison.Ordinal))) &&
                                     string.Equals(edge.ToId, nowNextId, StringComparison.Ordinal);

                BehaviorEdgeSide fromSide;
                BehaviorEdgeSide toSide;
                int lane = 0;

                if (isLoop)
                {
                    if (string.Equals(edge.FromId, edge.ToId, StringComparison.Ordinal))
                    {
                        fromSide = BehaviorEdgeSide.Right;
                        toSide = BehaviorEdgeSide.Bottom;
                        lane = sideLoopCount++;
                    }
                    else if (toBand < fromBand && !hasNodeAbove && fromBand == toBand + 1 && !hasIncomingInBandGapSameCol.Contains(src.Id))
                    {
                        // Route lower-band -> upper-band loop-back strictly through the empty BandGap corridor.
                        fromSide = BehaviorEdgeSide.Top;
                        toSide = BehaviorEdgeSide.Bottom;
                        lane = bandGapLane++;
                    }
                    else if (hasNodeBelow)
                    {
                        // Do not drop vertically through stacked row cards below src; exit via clear outer side gutter.
                        fromSide = fromVisCol >= Math.Max(1, maxGlobalVisCol) / 2 ? BehaviorEdgeSide.Right : BehaviorEdgeSide.Left;
                        toSide = BehaviorEdgeSide.Bottom;
                        lane = bottomLoopLane++;
                        if (fromSide == BehaviorEdgeSide.Right)
                            sideLoopCount++;
                    }
                    else
                    {
                        fromSide = BehaviorEdgeSide.Bottom;
                        toSide = BehaviorEdgeSide.Bottom;
                        lane = bottomLoopLane++;
                    }
                }
                else if (toBand > fromBand)
                {
                    // Serpentine wrap down between adjacent bands
                    fromSide = BehaviorEdgeSide.Bottom;
                    toSide = BehaviorEdgeSide.Top;
                }
                else if (toBand == fromBand && toVisCol == fromVisCol)
                {
                    bool down = toBox.Y >= fromBox.Y;
                    fromSide = down ? BehaviorEdgeSide.Bottom : BehaviorEdgeSide.Top;
                    toSide = down ? BehaviorEdgeSide.Top : BehaviorEdgeSide.Bottom;
                }
                else if (toVisCol > fromVisCol)
                {
                    fromSide = BehaviorEdgeSide.Right;
                    toSide = BehaviorEdgeSide.Left;
                }
                else
                {
                    // Serpentine reversed horizontal direction (band 1 right-to-left)
                    fromSide = BehaviorEdgeSide.Left;
                    toSide = BehaviorEdgeSide.Right;
                }

                float startXOffset = isLoop && fromSide is BehaviorEdgeSide.Top or BehaviorEdgeSide.Bottom ? 8f : 0f;
                float endXOffset = isLoop && toSide is BehaviorEdgeSide.Top or BehaviorEdgeSide.Bottom ? ((lane % 3) - 1) * 10f - 6f : 0f;
                (float sx, float sy) = AnchorPoint(fromBox, fromSide, startXOffset);
                (float ex, float ey) = AnchorPoint(toBox, toSide, endXOffset);

                finalEdges.Add(new BehaviorGraphEdgeLayout(
                    edge.FromId,
                    edge.ToId,
                    edge.Label,
                    isLoop,
                    edge.IsBranchOption,
                    isHighlighted,
                    lane,
                    fromSide,
                    toSide,
                    sx,
                    sy,
                    ex,
                    ey,
                    globalContentBottom));
            }
        }

        if (sideLoopCount > 0)
            totalW += 36f;
        float loopSpace = bottomLoopLane > 0 ? LoopBaseOffset + (bottomLoopLane - 1) * LoopLaneSpacing + 22f : 0f;
        float totalH = Math.Max(140f, globalContentBottom + PadBottom + loopSpace);
        return new BehaviorGraphLayout(laidOutNodes, finalEdges, laidOutPools, totalW, totalH);
    }

    private static (float X, float Y) AnchorPoint((float X, float Y, float W, float H) box, BehaviorEdgeSide side, float xOffset) => side switch
    {
        BehaviorEdgeSide.Left => (box.X, box.Y + box.H * 0.5f),
        BehaviorEdgeSide.Right => (box.X + box.W, box.Y + box.H * 0.5f),
        BehaviorEdgeSide.Top => (box.X + box.W * 0.5f + xOffset, box.Y),
        BehaviorEdgeSide.Bottom => (box.X + box.W * 0.5f + xOffset, box.Y + box.H),
        _ => (box.X + box.W * 0.5f, box.Y + box.H * 0.5f),
    };
}

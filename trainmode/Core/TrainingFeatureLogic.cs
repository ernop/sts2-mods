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

internal sealed record ResolvedCardChoiceGroup(
    int Floor,
    int? PickedOptionIndex,
    int? MatchedDeckIndex,
    bool PickedCardUpgradedSince,
    IReadOnlyList<CardChoiceOptionSpec> Options);

internal static class LastCardChoiceLogic
{
    public static IReadOnlyList<CardChoiceOptionSpec> ExtractLastRewardSlice(IReadOnlyList<CardChoiceOptionSpec> floorChoices)
    {
        if (floorChoices.Count == 0)
            return Array.Empty<CardChoiceOptionSpec>();

        var pickedIndices = new List<int>();
        for (int i = 0; i < floorChoices.Count; i++)
        {
            if (floorChoices[i].WasPicked)
                pickedIndices.Add(i);
        }

        if (pickedIndices.Count == 0)
        {
            int count = Math.Min(3, floorChoices.Count);
            return floorChoices.Count > 4
                ? floorChoices.Skip(floorChoices.Count - count).ToList()
                : floorChoices;
        }

        int lastPicked = pickedIndices[^1];
        int trailingAfterLast = floorChoices.Count - 1 - lastPicked;
        if (trailingAfterLast >= 4)
            return floorChoices.Skip(floorChoices.Count - 3).ToList();

        if (pickedIndices.Count >= 2)
        {
            int prevPicked = pickedIndices[^2];
            if (floorChoices.Count % 3 == 0)
            {
                int chunkStart = (lastPicked / 3) * 3;
                if (chunkStart > prevPicked)
                    return floorChoices.Skip(chunkStart).Take(3).ToList();
            }
            return floorChoices.Skip(prevPicked + 1).ToList();
        }

        if (floorChoices.Count > 4)
        {
            int start = Math.Max(0, Math.Min(lastPicked, floorChoices.Count - 3));
            if (floorChoices.Count % 3 == 0 && (lastPicked / 3) * 3 >= 3)
                start = (lastPicked / 3) * 3;
            return floorChoices.Skip(start).ToList();
        }

        return floorChoices;
    }

    public static (int? MatchedDeckIndex, bool UpgradedSince) MatchPickedDeckIndex(
        IReadOnlyList<DeckCardSpec> deck,
        CardChoiceOptionSpec picked,
        int choiceFloor)
    {
        // 1. Exact CardId + acquisition floor + upgrade level (prefer newest copy).
        for (int i = deck.Count - 1; i >= 0; i--)
        {
            DeckCardSpec d = deck[i];
            if (string.Equals(d.CardId, picked.CardId, StringComparison.Ordinal) &&
                d.FloorAddedToDeck == choiceFloor &&
                d.UpgradeLevel == picked.UpgradeLevel)
            {
                return (d.DeckIndex, false);
            }
        }

        // 2. Exact CardId + acquisition floor (picked card was later upgraded at Rest Site / Event).
        for (int i = deck.Count - 1; i >= 0; i--)
        {
            DeckCardSpec d = deck[i];
            if (string.Equals(d.CardId, picked.CardId, StringComparison.Ordinal) &&
                d.FloorAddedToDeck == choiceFloor)
            {
                return (d.DeckIndex, d.UpgradeLevel > picked.UpgradeLevel);
            }
        }

        // 3. Fallback: latest copy matching CardId regardless of floor metadata.
        for (int i = deck.Count - 1; i >= 0; i--)
        {
            DeckCardSpec d = deck[i];
            if (string.Equals(d.CardId, picked.CardId, StringComparison.Ordinal))
                return (d.DeckIndex, d.UpgradeLevel > picked.UpgradeLevel);
        }

        return (null, false);
    }
}

internal sealed record DebriefMetrics(
    string RealHeadline,
    string ComparisonHeadline,
    IReadOnlyList<SandboxRunSummary> MatchingSims,
    IReadOnlyList<SandboxRunSummary> BaselineSims,
    IReadOnlyList<SandboxRunSummary> AllWithReal);

internal static class PostCombatDebriefLogic
{
    public static DebriefMetrics Build(
        SandboxRunSummary realOutcome,
        IReadOnlyList<SandboxRunSummary> stagedSims,
        string? encounterId,
        string encounterName)
    {
        var matching = new List<SandboxRunSummary>();
        foreach (SandboxRunSummary s in stagedSims)
        {
            if (s.IsCancelledEffective)
                continue;
            bool idMatch = !string.IsNullOrEmpty(encounterId) && !string.IsNullOrEmpty(s.EncounterId)
                ? string.Equals(s.EncounterId, encounterId, StringComparison.Ordinal)
                : string.Equals(s.TargetName, encounterName, StringComparison.OrdinalIgnoreCase);
            if (idMatch)
                matching.Add(s);
        }

        var baseline = matching
            .Where(s => string.Equals(s.CandidateLabel, "Current State", StringComparison.Ordinal) ||
                        s.CandidateLabel.StartsWith("Current Deck", StringComparison.Ordinal))
            .ToList();

        SandboxRunSummary realTagged = realOutcome with
        {
            IsReal = true,
            IsCrossRun = false,
            CandidateLabel = "REAL (Actual)",
        };

        string outcomeStr = TrialTableLogic.FormatOutcome(realTagged);
        string hpStr = TrialTableLogic.FormatHpDelta(realTagged);
        string hpSuffix = realTagged.NetHpDelta == 0 ? "0" : hpStr;
        string potStr = TrialTableLogic.FormatPotionDelta(realTagged);
        string potSeg = potStr == "—" ? "" : $" · {potStr}";
        string stolenSeg = realTagged.HasStolenCards ? $" · Stolen: {string.Join(", ", realTagged.StolenCards)}" : "";
        string realHeadline =
            $"REAL: {outcomeStr} · {hpSuffix} HP ({realTagged.StartHp}→{realTagged.EndHpFinal}/{realTagged.EndMaxHp}) · {realTagged.TurnsTaken.ToString(CultureInfo.InvariantCulture)}t{potSeg}{stolenSeg}";

        IReadOnlyList<SandboxRunSummary> refGroup = baseline.Count > 0 ? baseline : matching;
        string refNoun = baseline.Count > 0 ? "baseline sim" : "sim";
        string comparisonHeadline;
        if (refGroup.Count == 0)
        {
            comparisonHeadline = "No matching sims on file for this encounter.";
        }
        else
        {
            OutcomeRangeStats st = AltSeedSession.ComputeOutcomeRangeStats(refGroup);
            int beatCount = 0;
            if (realTagged.Outcome != SandboxOutcome.Defeat)
            {
                int realLoss = Math.Max(0, -realTagged.NetHpDelta);
                int realNet = realTagged.NetHpDelta;
                foreach (SandboxRunSummary sim in refGroup)
                {
                    if (sim.Outcome == SandboxOutcome.Defeat)
                    {
                        beatCount++;
                    }
                    else if (!realTagged.HasStolenCards && sim.HasStolenCards)
                    {
                        beatCount++;
                    }
                    else if (realTagged.HasStolenCards && !sim.HasStolenCards)
                    {
                        // Real run lost a card to theft while the sim kept its deck intact.
                    }
                    else if (realTagged.NetHpDelta > 0)
                    {
                        if (sim.NetHpDelta < realNet)
                            beatCount++;
                    }
                    else if (Math.Max(0, -sim.NetHpDelta) > realLoss)
                    {
                        beatCount++;
                    }
                }
            }

            string medLoss = FormatCompactLoss(st.MedianHpLost);
            string rangeStr = st.MinHpLost == st.MaxHpLost
                ? FormatCompactSignedInt(-st.MinHpLost)
                : $"{FormatCompactSignedInt(-st.MinHpLost)}..{FormatCompactSignedInt(-st.MaxHpLost)}";
            string defeatPart = st.Defeats > 0 ? $", {st.Defeats.ToString(CultureInfo.InvariantCulture)}L" : "";
            string stolenPart = st.TrialsWithStolenCards > 0 ? $", {st.TrialsWithStolenCards.ToString(CultureInfo.InvariantCulture)} stolen" : "";
            string plural = refGroup.Count == 1 ? "" : "s";
            comparisonHeadline =
                $"vs {refGroup.Count.ToString(CultureInfo.InvariantCulture)} {refNoun}{plural}: median {medLoss} HP (range {rangeStr}{defeatPart}{stolenPart}) — beat {beatCount.ToString(CultureInfo.InvariantCulture)}/{refGroup.Count.ToString(CultureInfo.InvariantCulture)}";
        }

        var allWithReal = new List<SandboxRunSummary>(1 + matching.Count) { realTagged };
        allWithReal.AddRange(matching);

        return new DebriefMetrics(realHeadline, comparisonHeadline, matching, baseline, allWithReal);
    }

    private static string FormatCompactLoss(double hpLost)
    {
        if (Math.Abs(hpLost) < 0.05)
            return "0";
        double rounded = Math.Round(hpLost, 1);
        return Math.Abs(rounded - Math.Round(rounded)) < 0.05
            ? "-" + ((int)Math.Round(rounded)).ToString(CultureInfo.InvariantCulture)
            : "-" + rounded.ToString("0.0", CultureInfo.InvariantCulture);
    }

    private static string FormatCompactSignedInt(int v) =>
        v == 0 ? "0" : v.ToString(CultureInfo.InvariantCulture);
}

internal sealed record ShopCartItemSpec(
    string Key,
    string Kind,
    string ShortTitle,
    int Cost,
    bool IsPotion);

internal sealed record ShopCartEvaluation(
    int TotalCost,
    int RemainingGold,
    int SelectedPotions,
    bool CanAffordMoreGold,
    bool HasPotionCapacity,
    string CompactLabel,
    string FullDescription,
    string PackageKey = "");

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
        int spent = selected.Sum(s => s.Cost) + removalCostIfActive;
        int remaining = playerGold - spent;
        if (remaining < candidate.Cost)
            return false;

        if (candidate.IsPotion)
        {
            int selectedPotions = selected.Count(s => s.IsPotion);
            if (currentPotions + selectedPotions >= maxPotionSlots)
                return false;
        }

        return true;
    }

    public static ShopCartEvaluation EvaluateCart(
        int playerGold,
        int currentPotions,
        int maxPotionSlots,
        IReadOnlyList<ShopCartItemSpec> selected,
        string? removedCardTitle,
        int removalCost,
        bool hasShopRefillRelic = false)
    {
        // Canonical ordering so selecting the same shop items in any order yields the same package identity.
        List<ShopCartItemSpec> ordered = selected
            .OrderBy(s => KindSortOrder(s.Kind))
            .ThenBy(s => s.ShortTitle, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Cost)
            .ThenBy(s => s.Key, StringComparer.Ordinal)
            .ToList();

        int totalCost = ordered.Sum(s => s.Cost) + (!string.IsNullOrEmpty(removedCardTitle) ? removalCost : 0);
        int remainingGold = playerGold - totalCost;
        int selectedPotions = ordered.Count(s => s.IsPotion);
        bool hasPotionCap = currentPotions + selectedPotions < maxPotionSlots;

        var tokens = new List<string>(ordered.Count + 1);
        var keyParts = new List<string>(ordered.Count + 2);
        foreach (ShopCartItemSpec item in ordered)
        {
            string title = item.ShortTitle.Trim();
            tokens.Add("+" + title);
            keyParts.Add($"{item.Kind}:{title}:{item.Cost.ToString(CultureInfo.InvariantCulture)}");
        }
        if (!string.IsNullOrEmpty(removedCardTitle))
        {
            string rem = removedCardTitle.Trim();
            tokens.Add("-" + rem);
            keyParts.Add($"Remove:{rem}:{removalCost.ToString(CultureInfo.InvariantCulture)}");
        }

        string packageKey = keyParts.Count == 0
            ? "BUY_NOTHING"
            : string.Join("|", keyParts);

        // Include every item + total gold cost so distinct multi-item packages never collide
        // into the same CompactLabel (UI cells handle visual width with TrimEllipsis + P1/P2 badges).
        string compact = tokens.Count == 0
            ? "Buy Nothing"
            : $"{string.Join(", ", tokens)} ({totalCost.ToString(CultureInfo.InvariantCulture)}g)";

        string fullDesc;
        if (tokens.Count == 0)
        {
            fullDesc = $"Buy Nothing (0g / {playerGold.ToString(CultureInfo.InvariantCulture)}g)";
        }
        else
        {
            var sb = new StringBuilder();
            for (int i = 0; i < ordered.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append('+').Append(ordered[i].ShortTitle.Trim()).Append(" (").Append(ordered[i].Cost).Append("g)");
            }
            if (!string.IsNullOrEmpty(removedCardTitle))
            {
                if (ordered.Count > 0) sb.Append(", ");
                sb.Append('-').Append(removedCardTitle.Trim()).Append(" (").Append(removalCost).Append("g)");
            }
            fullDesc = $"{sb} — Total {totalCost.ToString(CultureInfo.InvariantCulture)}g (left {remainingGold.ToString(CultureInfo.InvariantCulture)}g)";
            if (hasShopRefillRelic && remainingGold > 0)
                fullDesc += " · visible stock only (restocks unpreviewed)";
        }

        return new ShopCartEvaluation(
            totalCost,
            remainingGold,
            selectedPotions,
            remainingGold > 0,
            hasPotionCap,
            compact,
            fullDesc,
            packageKey);
    }

    private static int KindSortOrder(string kind) => kind switch
    {
        "Card" => 0,
        "Relic" => 1,
        "Potion" => 2,
        _ => 3,
    };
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
    bool IsCurrent);

internal sealed record BehaviorGraphEdgeInput(
    string FromId,
    string ToId,
    string Label,
    bool IsLoopBack,
    bool IsBranchOption);

internal sealed record BehaviorGraphNodeLayout(
    BehaviorGraphNodeInput Input,
    int Column,
    int Row,
    float X,
    float Y,
    float Width,
    float Height);

internal sealed record BehaviorGraphEdgeLayout(
    string FromId,
    string ToId,
    string Label,
    bool IsLoopBack,
    bool IsBranchOption,
    int CurveLane);

internal sealed record BehaviorGraphLayout(
    IReadOnlyList<BehaviorGraphNodeLayout> Nodes,
    IReadOnlyList<BehaviorGraphEdgeLayout> Edges,
    float TotalWidth,
    float TotalHeight);

internal static class MonsterBehaviorGraphLogic
{
    public const float MoveNodeWidth = 224f;
    public const float MoveNodeHeight = 92f;
    public const float BranchNodeWidth = 178f;
    public const float BranchNodeHeight = 76f;
    public const float ColumnGap = 68f;
    public const float RowGap = 24f;
    public const float PadX = 20f;
    public const float PadTop = 20f;
    public const float PadBottom = 38f;
    public const float LoopLaneSpacing = 22f;

    public static BehaviorGraphLayout BuildLayout(
        IReadOnlyList<BehaviorGraphNodeInput> rawNodes,
        IReadOnlyList<BehaviorGraphEdgeInput> rawEdges)
    {
        if (rawNodes.Count == 0)
            return new BehaviorGraphLayout(Array.Empty<BehaviorGraphNodeLayout>(), Array.Empty<BehaviorGraphEdgeLayout>(), 280f, 120f);

        var byId = new Dictionary<string, BehaviorGraphNodeInput>(StringComparer.Ordinal);
        var order = new List<BehaviorGraphNodeInput>(rawNodes.Count);
        foreach (BehaviorGraphNodeInput n in rawNodes)
        {
            if (byId.TryAdd(n.Id, n))
                order.Add(n);
        }

        var adj = new Dictionary<string, List<BehaviorGraphEdgeInput>>(StringComparer.Ordinal);
        foreach (BehaviorGraphNodeInput n in order)
            adj[n.Id] = new List<BehaviorGraphEdgeInput>();

        foreach (BehaviorGraphEdgeInput e in rawEdges)
        {
            if (byId.ContainsKey(e.FromId) && byId.ContainsKey(e.ToId))
                adj[e.FromId].Add(e);
        }

        // BFS layer assignment starting from initial state (or first node).
        var colOf = new Dictionary<string, int>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        BehaviorGraphNodeInput? startNode = order.FirstOrDefault(n => n.IsInitial) ?? order[0];
        colOf[startNode.Id] = 0;
        queue.Enqueue(startNode.Id);

        while (queue.Count > 0)
        {
            string cur = queue.Dequeue();
            int curCol = colOf[cur];
            foreach (BehaviorGraphEdgeInput edge in adj[cur])
            {
                if (!colOf.ContainsKey(edge.ToId))
                {
                    colOf[edge.ToId] = curCol + 1;
                    queue.Enqueue(edge.ToId);
                }
            }
        }

        // Place any disconnected/unreachable components into columns after reachable nodes.
        int fallbackBaseCol = colOf.Count > 0 ? colOf.Values.Max() + 1 : 0;
        int fallbackIdx = 0;
        foreach (BehaviorGraphNodeInput n in order)
        {
            if (!colOf.ContainsKey(n.Id))
            {
                colOf[n.Id] = fallbackBaseCol + (fallbackIdx / 2);
                fallbackIdx++;
            }
        }

        // Group into columns and assign rows preserving deterministic discovery order.
        var columns = new SortedDictionary<int, List<BehaviorGraphNodeInput>>();
        foreach (BehaviorGraphNodeInput n in order)
        {
            int c = colOf[n.Id];
            if (!columns.TryGetValue(c, out List<BehaviorGraphNodeInput>? list))
            {
                list = new List<BehaviorGraphNodeInput>();
                columns[c] = list;
            }
            list.Add(n);
        }

        int maxRowsInAnyCol = columns.Values.Max(l => l.Count);
        float maxGridHeight = maxRowsInAnyCol * MoveNodeHeight + Math.Max(0, maxRowsInAnyCol - 1) * RowGap;

        var colWidths = new Dictionary<int, float>();
        var colLeftX = new Dictionary<int, float>();
        float curX = PadX;
        foreach (KeyValuePair<int, List<BehaviorGraphNodeInput>> kv in columns)
        {
            float colW = kv.Value.Max(n => n.Kind == BehaviorNodeKind.Move ? MoveNodeWidth : BranchNodeWidth);
            colWidths[kv.Key] = colW;
            colLeftX[kv.Key] = curX;
            curX += colW + ColumnGap;
        }
        float totalW = Math.Max(320f, curX - ColumnGap + PadX);

        var laidOutNodes = new List<BehaviorGraphNodeLayout>(order.Count);
        foreach (KeyValuePair<int, List<BehaviorGraphNodeInput>> kv in columns)
        {
            int col = kv.Key;
            List<BehaviorGraphNodeInput> items = kv.Value;
            float colW = colWidths[col];
            float colStartX = colLeftX[col];
            float colHeight = items.Sum(n => n.Kind == BehaviorNodeKind.Move ? MoveNodeHeight : BranchNodeHeight)
                            + Math.Max(0, items.Count - 1) * RowGap;
            float curY = PadTop + Math.Max(0f, (maxGridHeight - colHeight) * 0.5f);

            for (int r = 0; r < items.Count; r++)
            {
                BehaviorGraphNodeInput n = items[r];
                float nw = n.Kind == BehaviorNodeKind.Move ? MoveNodeWidth : BranchNodeWidth;
                float nh = n.Kind == BehaviorNodeKind.Move ? MoveNodeHeight : BranchNodeHeight;
                float nx = colStartX + (colW - nw) * 0.5f;
                laidOutNodes.Add(new BehaviorGraphNodeLayout(n, col, r, nx, curY, nw, nh));
                curY += nh + RowGap;
            }
        }

        // Deduplicate & classify edges; mark backward/self edges as loop-backs with staggered lanes.
        var finalEdges = new List<BehaviorGraphEdgeLayout>();
        var seenEdges = new HashSet<string>(StringComparer.Ordinal);
        int loopLane = 0;
        foreach (BehaviorGraphNodeInput n in order)
        {
            foreach (BehaviorGraphEdgeInput edge in adj[n.Id])
            {
                string key = $"{edge.FromId}->{edge.ToId}|{edge.Label}";
                if (!seenEdges.Add(key))
                    continue;
                int fromCol = colOf[edge.FromId];
                int toCol = colOf[edge.ToId];
                bool isLoop = edge.IsLoopBack || toCol <= fromCol;
                int lane = isLoop ? loopLane++ : 0;
                finalEdges.Add(new BehaviorGraphEdgeLayout(edge.FromId, edge.ToId, edge.Label, isLoop, edge.IsBranchOption, lane));
            }
        }

        float extraLoopBottom = loopLane > 0 ? loopLane * LoopLaneSpacing : 0f;
        float totalH = PadTop + maxGridHeight + PadBottom + extraLoopBottom;
        return new BehaviorGraphLayout(laidOutNodes, finalEdges, totalW, totalH);
    }
}

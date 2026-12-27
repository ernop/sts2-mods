using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TrainMode.Core;

internal enum SandboxOutcome
{
    Victory,
    Defeat,
    EndedEarly,
    Completed,
    Cancelled,
}

internal enum TrialSortColumn
{
    TrialNumber,
    Source,
    Result,
    HpLost,
    EndHp,
    EnemyHp,
    Turns,
    Potions,
    Candidate,
}

internal sealed record IndexedTrial(int TrialNumber, SandboxRunSummary Summary);

// Numbers come from the complete history, before exclusions or column sorting.
internal sealed record AttemptPair(IndexedTrial First, IndexedTrial Second)
{
    internal static AttemptPair? Select(IReadOnlyList<IndexedTrial> attempts, SandboxRunSummary? latest)
    {
        if (attempts.Count < 2) return null;
        var first = attempts.FirstOrDefault(t => TrialTableLogic.IsSameTrial(t.Summary, latest)) ?? attempts[^1];
        var id = first.Summary.ParentTrialId;
        var a = first.Summary;
        // Keep the actual replay parent, even if stopped. For independent attempts
        // prefer a completed comparison with the same decision or combat start.
        int Rank(IndexedTrial row)
        {
            var b = row.Summary;
            if (!string.IsNullOrEmpty(id) && b.TrialId == id) return 0;
            if (string.IsNullOrEmpty(a.EncounterId) || a.EncounterId != b.EncounterId) return 5;
            if (b.Outcome == SandboxOutcome.EndedEarly) return 4;
            if (!SameStart(a, b) && !SameDecision(a, b)) return 3;
            if (a.Reward != null && b.Reward?.Test == a.Reward.Test &&
                a.Reward.Option != b.Reward.Option && !b.IsReplay) return 1;
            return 2;
        }
        var second = attempts.Where(t => t != first).OrderBy(Rank).ThenByDescending(t => t.TrialNumber).First();
        return new(first, second);
    }

    private static bool Verified(SandboxRunSummary s) => !string.IsNullOrEmpty(s.EffectiveStateId) && s.StartGold.HasValue;

    private static bool SameStart(SandboxRunSummary a, SandboxRunSummary b) =>
        Verified(a) && Verified(b) && a.EffectiveStateId == b.EffectiveStateId && a.StartHp == b.StartHp &&
        a.StartMaxHp == b.StartMaxHp && a.StartGold == b.StartGold && a.TestPotionKey == b.TestPotionKey;

    private static bool SameDecision(SandboxRunSummary a, SandboxRunSummary b) =>
        Verified(a) && Verified(b) && !string.IsNullOrEmpty(a.OriginStateId) && a.OriginStateId == b.OriginStateId &&
        a.OriginGold.HasValue && a.OriginGold == b.OriginGold && a.BeforeChoiceHp.HasValue &&
        a.BeforeChoiceHp == b.BeforeChoiceHp && a.TestPotionKey == b.TestPotionKey;

    internal static string Describe(SandboxRunSummary a, SandboxRunSummary b)
    {
        if (a.IsCancelledEffective || b.IsCancelledEffective) return "Excluded attempt";
        if (string.IsNullOrEmpty(a.EncounterId) || a.EncounterId != b.EncounterId)
            return "Different or unknown fights";

        string left = AltSeedSession.CanonicalizeSeed(a.AltSeed);
        string right = AltSeedSession.CanonicalizeSeed(b.AltSeed);
        string seed = left.Length == 0 || right.Length == 0 ? "Seed unknown" :
            left == right ? "Same seed" : "Different seeds";
        bool verified = Verified(a) && Verified(b);
        bool sameStart = SameStart(a, b);
        string start = !verified ? "Start unverified" : sameStart ? "Same start" : "Different starts";
        string context = $"{seed} · {start}";
        if (!a.IsWin || !b.IsWin)
            return $"{context} · {TrialTableLogic.FormatOutcome(a)} vs {TrialTableLogic.FormatOutcome(b)}";

        // A choice can change the effective deck. Only compare wins from the same
        // recorded starting state or the same decision with the same pre-choice resources.
        if (!sameStart && !SameDecision(a, b))
            return $"{context} · {a.StartHp} to {a.EndHpFinal} HP vs {b.StartHp} to {b.EndHpFinal} HP";

        return $"{context} · {WinDifference(a, b)}";
    }

    internal static string WinDifference(SandboxRunSummary a, SandboxRunSummary b)
    {
        static string Difference(int change, string unit, string plural, string less = "fewer") =>
            change == 0 ? $"Same {plural}" :
            $"{Math.Abs(change)} {(change > 0 ? "more" : less)} {(Math.Abs(change) == 1 ? unit : plural)}";
        string hp = Difference(a.EndHpFinal - b.EndHpFinal, "HP left", "HP left", "less");
        string turns = a.TurnsTaken == b.TurnsTaken ? "Same turn count" :
            Difference(a.TurnsTaken - b.TurnsTaken, "turn", "turns");
        string belt = a.PotionsUsed.Count == b.PotionsUsed.Count ? "" :
            " · " + Difference(a.PotionsUsed.Count - b.PotionsUsed.Count, "potion used", "potions used");
        return $"{hp} · {turns}{belt}";
    }
}

internal sealed record CandidateDisplayInfo(
    string RawLabel,
    string ShortLabel,
    string? BadgeTag,
    int PaletteIndex,
    bool IsBaseline,
    bool IsReal);

internal sealed record SandboxRunSummary(
    string AltSeed,
    string CandidateLabel,
    string TargetName,
    SandboxOutcome Outcome,
    int TurnsTaken,
    int StartHp,
    int StartMaxHp,
    int EndHpBeforePostCombatHeals,
    int EndHpFinal,
    int EndMaxHp,
    int GoldDelta,
    IReadOnlyList<string> PotionsUsed,
    IReadOnlyList<string> PotionsGained,
    IReadOnlyList<string> DeckChanges,
    IReadOnlyList<string> RelicCounterChanges,
    string RemainingEnemiesSummary,
    bool IsReal = false,
    bool IsCrossRun = false,
    int SourceFloor = 0,
    int HpDiffFromCurrent = 0,
    string? RecordedAtUtc = null,
    string? EncounterId = null,
    string? TrialId = null,
    IReadOnlyList<string>? CardsStolen = null,
    bool IsCancelled = false,
    bool IsSameSeedReplay = false,
    TrialSourceKind SourceKind = TrialSourceKind.StagingPractice,
    string? EffectiveStateId = null,
    int? StartGold = null,
    bool ReusePracticeSeed = false,
    int? BeforeChoiceHp = null,
    string? OriginStateId = null,
    int? OriginGold = null,
    string? ParentTrialId = null,
    string TestPotionKey = "",
    string? EffectiveDeckRelicHash = null,
    RewardPick? Reward = null)
{
    public bool IsReplay => IsSameSeedReplay || SourceKind == TrialSourceKind.PostFightSameSeed || ReusePracticeSeed;
    public bool IsWin => Outcome is SandboxOutcome.Victory or SandboxOutcome.Completed;
    public int NetHpDelta => EndHpFinal - StartHp;
    public int CombatOnlyHpDelta => EndHpBeforePostCombatHeals - StartHp;
    public IReadOnlyList<string> StolenCards => CardsStolen ?? Array.Empty<string>();
    public bool HasStolenCards => CardsStolen is { Count: > 0 };
    public bool IsCancelledEffective => IsCancelled || Outcome == SandboxOutcome.Cancelled;
}

// The encounter and the measured result of applying the choice define the experiment.
// Labels are localizable and two choices with the same text can leave different states.
internal readonly record struct ComparisonKey(
    string EncounterId, string StateId, int StartHp, int MaxHp, int? Gold, bool Real, bool Replay, string TestPotionKey);

internal static class TrialComparison
{
    public static ComparisonKey Key(SandboxRunSummary s) =>
        new(s.EncounterId ?? "", s.EffectiveStateId ?? "", s.StartHp, s.StartMaxHp, s.StartGold,
            s.IsReal, s.IsReplay, s.TestPotionKey);

    public static List<SandboxRunSummary> ForState(
        IEnumerable<SandboxRunSummary> trials, string encounterId, StateSnapshot state) =>
        trials.Where(s => Matches(s, encounterId, state.StateId, state.CurrentHp, state.MaxHp, state.Gold)).ToList();

    public static List<SandboxRunSummary> ForStateAcrossMultipliers(
        IEnumerable<SandboxRunSummary> trials, string encounterId, StateSnapshot state)
    {
        var keys = SpecialFightLogic.HpMultipliers
            .Select(mult => SpecialFightLogic.BuildEncounterKey(new[] { encounterId }, mult))
            .ToHashSet(StringComparer.Ordinal);
        return trials.Where(s => s.EncounterId != null && keys.Contains(s.EncounterId) &&
            Matches(s, s.EncounterId, state.StateId, state.CurrentHp, state.MaxHp, state.Gold)).ToList();
    }

    public static bool Matches(SandboxRunSummary s, string? encounterId, string? stateId, int hp, int maxHp, int? gold) =>
        !string.IsNullOrEmpty(encounterId) && !string.IsNullOrEmpty(stateId) && gold.HasValue &&
        s.TestPotionKey.Length == 0 && s.EncounterId == encounterId && s.EffectiveStateId == stateId &&
        s.StartHp == hp && s.StartMaxHp == maxHp && s.StartGold == gold;

    // Procurement order and multiplicity are part of the intervention, even if an obtain
    // hook consumes a potion and the measured belt matches an unadjusted loadout.
    public static string PotionKey(IEnumerable<string> ids) =>
        string.Concat(ids.Select(id => $"{id.Length}:{id}"));

    public static List<SandboxRunSummary> ForDecision(
        IEnumerable<SandboxRunSummary> trials, StateSnapshot origin, int beforeChoiceHp, bool currentDeckOnly = false,
        string testPotionKey = "")
    {
        var candidates = trials.Where(s => origin.Gold.HasValue && s.OriginStateId == origin.StateId && s.OriginGold == origin.Gold &&
            s.BeforeChoiceHp == beforeChoiceHp && s.TestPotionKey == testPotionKey && !string.IsNullOrEmpty(s.EffectiveStateId) &&
            !string.IsNullOrEmpty(s.EncounterId));
        if (!currentDeckOnly) return candidates.ToList();
        // Last Card Choice and Other Fights share a staging session. Match the
        // measured deck even when a test potion changed the belt.
        if (testPotionKey.Length != 0)
            return candidates.Where(s => s.EffectiveDeckRelicHash == origin.DeckRelicHash).ToList();

        StateSnapshot baseline = beforeChoiceHp == origin.CurrentHp
            ? origin : StateSnapshotHasher.PreviewMutatedState(origin, overrideHp: beforeChoiceHp);
        return candidates.Where(s => Matches(s, s.EncounterId, baseline.StateId,
            baseline.CurrentHp, baseline.MaxHp, baseline.Gold)).ToList();
    }

    public static SandboxRunSummary? LastPractice(IEnumerable<SandboxRunSummary> trials) =>
        trials.LastOrDefault(s => !s.IsReal && !s.IsSameSeedReplay &&
            s.SourceKind != TrialSourceKind.PostFightSameSeed && !string.IsNullOrEmpty(s.AltSeed));

    public static List<SandboxRunSummary> Scored(IEnumerable<SandboxRunSummary> trials) =>
        TrialObservation.Classify(trials).Where(x => x.Status == TrialStatus.Scored).Select(x => x.Trial).ToList();
}

internal sealed record OutcomeRangeStats(
    int Trials,
    int Wins,
    int Defeats,
    int EndedEarly,
    int BestNetHpDelta,
    double MedianNetHpDelta,
    int WorstNetHpDelta,
    double AvgNetHpDelta,
    int MinHpLost,
    double MedianHpLost,
    int MaxHpLost,
    double AvgHpLost,
    int MinTurns,
    int MaxTurns,
    double AvgTurns,
    int TotalPotionsUsed,
    int TrialsUsingPotions,
    int Cancelled = 0,
    int TrialsWithStolenCards = 0,
    int TotalCardsStolen = 0,
    int Replays = 0,
    int UnknownSeeds = 0)
{
    internal string Deaths => Defeats == 1 ? "1 death" : $"{Defeats} deaths";

    internal string Exclusions
    {
        get
        {
            var notes = new List<string>();
            if (EndedEarly > 0) notes.Add($"{EndedEarly} stopped");
            if (Replays > 0) notes.Add($"{Replays} replayed");
            if (Cancelled > 0) notes.Add($"{Cancelled} excluded");
            if (UnknownSeeds > 0) notes.Add($"{UnknownSeeds} unknown seed");
            return string.Join(" · ", notes);
        }
    }
}

/// <summary>
/// Manages alternative seeds and session practice/what-if run history.
/// Never generates or returns the real run seed, and never repeats an alt seed within
/// a session unless the user explicitly asks to replay a previous alt seed.
/// </summary>
internal sealed class AltSeedSession
{
    public const string SeedAlphabet = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    public const int DefaultSeedLength = 12;

    private readonly string _canonicalRealSeed;
    private readonly HashSet<string> _usedSeeds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _recordedSeeds = new(StringComparer.Ordinal);
    private readonly List<SandboxRunSummary> _history = new();

    public int SelectedHpMultiplierIndex { get; set; }
    public string? LastAltSeed => TrialComparison.LastPractice(_history)?.AltSeed;
    public IReadOnlyList<SandboxRunSummary> History => _history;
    public SandboxRunSummary? LastSummary => _history.Count > 0 ? _history[^1] : null;

    public AltSeedSession(string realSeed)
    {
        _canonicalRealSeed = CanonicalizeSeed(realSeed);
        if (!string.IsNullOrEmpty(_canonicalRealSeed))
            _usedSeeds.Add(_canonicalRealSeed);
    }

    public static string CanonicalizeSeed(string seed)
    {
        if (string.IsNullOrWhiteSpace(seed))
            return string.Empty;
        return seed.Trim().ToUpperInvariant().Replace('O', '0').Replace('I', '1');
    }

    public string NextFreshSeed()
    {
        for (int attempt = 0; attempt < 128; attempt++)
        {
            var sb = new StringBuilder(DefaultSeedLength);
            for (int i = 0; i < DefaultSeedLength; i++)
                sb.Append(SeedAlphabet[RandomNumberGenerator.GetInt32(SeedAlphabet.Length)]);
            string candidate = sb.ToString();
            if (_usedSeeds.Add(candidate))
            {
                return candidate;
            }
        }
        throw new InvalidOperationException("Failed to generate a distinct alternative seed.");
    }

    public void RecordSummary(SandboxRunSummary summary)
    {
        string seed = CanonicalizeSeed(summary.AltSeed);
        if (!summary.IsReal && seed == _canonicalRealSeed)
            summary = summary with { IsSameSeedReplay = true };
        if (!string.IsNullOrEmpty(seed) && !summary.IsReal && !summary.IsSameSeedReplay &&
            summary.SourceKind != TrialSourceKind.PostFightSameSeed)
        {
            _usedSeeds.Add(seed);
            if (!_recordedSeeds.Add(seed))
                summary = summary with { ReusePracticeSeed = true };
        }
        _history.Add(summary);
    }

    public bool SetTrialCancelled(SandboxRunSummary target, bool isCancelled)
    {
        for (int i = 0; i < _history.Count; i++)
        {
            SandboxRunSummary cur = _history[i];
            bool match = !string.IsNullOrEmpty(target.TrialId)
                ? string.Equals(cur.TrialId, target.TrialId, StringComparison.Ordinal)
                : ReferenceEquals(cur, target);
            if (!match)
                continue;
            SandboxOutcome restoredOutcome = !isCancelled && cur.Outcome == SandboxOutcome.Cancelled
                ? SandboxOutcome.EndedEarly
                : cur.Outcome;
            _history[i] = cur with { IsCancelled = isCancelled, Outcome = restoredOutcome };
            return true;
        }
        return false;
    }

    public OutcomeRangeStats GetOutcomeRangeStats() => ComputeOutcomeRangeStats(_history);

    public static OutcomeRangeStats ComputeOutcomeRangeStats(IReadOnlyList<SandboxRunSummary> items) =>
        Summarize(TrialObservation.Classify(items).ToList());

    internal static OutcomeRangeStats Summarize(IReadOnlyList<TrialObservation> items)
    {
        int cancelled = items.Count(x => x.Status == TrialStatus.Excluded);
        int early = items.Count(x => x.Status == TrialStatus.Stopped);
        int replays = items.Count(x => x.Status == TrialStatus.Replay);
        int unknown = items.Count(x => x.Status == TrialStatus.UnknownSeed);
        var active = items.Where(x => x.Status == TrialStatus.Scored).Select(x => x.Trial).ToList();
        if (active.Count == 0)
        {
            return new OutcomeRangeStats(0, 0, 0, early, 0, 0.0, 0, 0.0, 0, 0.0, 0, 0.0, 0, 0, 0.0, 0, 0, cancelled, 0, 0, replays, unknown);
        }

        // Defeat is a separate outcome. At 3 HP, dying cannot be ranked as a cheap win.
        int[] net = active.Where(s => s.IsWin).Select(s => s.NetHpDelta).ToArray();
        int wins = net.Length;
        int defeats = active.Count - wins;
        int[] lost = net.Select(d => Math.Max(0, -d)).ToArray();
        int bestNetHp = net.DefaultIfEmpty().Max();
        int worstNetHp = net.DefaultIfEmpty().Min();
        double medianNetHp = ComputeMedian(net);
        double avgNetHp = net.DefaultIfEmpty().Average();
        int minHpLost = lost.DefaultIfEmpty().Min();
        int maxHpLost = lost.DefaultIfEmpty().Max();
        double medianHpLost = ComputeMedian(lost);
        double avgHpLost = lost.DefaultIfEmpty().Average();

        int minTurns = active.Min(s => s.TurnsTaken);
        int maxTurns = active.Max(s => s.TurnsTaken);
        double avgTurns = active.Average(s => s.TurnsTaken);

        int totalPotionsUsed = active.Sum(s => s.PotionsUsed.Count);
        int trialsUsingPotions = active.Count(s => s.PotionsUsed.Count > 0);
        int trialsWithStolenCards = active.Count(s => s.HasStolenCards);
        int totalCardsStolen = active.Sum(s => s.StolenCards.Count);

        return new OutcomeRangeStats(
            active.Count,
            wins,
            defeats,
            early,
            bestNetHp,
            medianNetHp,
            worstNetHp,
            avgNetHp,
            minHpLost,
            medianHpLost,
            maxHpLost,
            avgHpLost,
            minTurns,
            maxTurns,
            avgTurns,
            totalPotionsUsed,
            trialsUsingPotions,
            cancelled,
            trialsWithStolenCards,
            totalCardsStolen,
            replays,
            unknown);
    }

    private static double ComputeMedian(IEnumerable<int> values)
    {
        int[] sorted = values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0)
            return 0.0;
        int mid = sorted.Length / 2;
        return (sorted.Length & 1) == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) * 0.5;
    }
}

internal static class TrialTableLogic
{
    public static bool DefaultDescending(TrialSortColumn col) => col switch
    {
        TrialSortColumn.TrialNumber => true,
        TrialSortColumn.Source => false,
        TrialSortColumn.HpLost => true,
        TrialSortColumn.Turns => true,
        TrialSortColumn.Potions => true,
        TrialSortColumn.Result => false,
        TrialSortColumn.EndHp => false,
        TrialSortColumn.EnemyHp => true,
        TrialSortColumn.Candidate => false,
        _ => true,
    };

    public static List<IndexedTrial> AssignChronologicalNumbers(IReadOnlyList<SandboxRunSummary> history)
    {
        var ordered = history
            .Select((summary, index) => (Summary: summary, InputIndex: index))
            .OrderBy(x => string.IsNullOrEmpty(x.Summary.RecordedAtUtc) ? 1 : 0)
            .ThenBy(x => x.Summary.RecordedAtUtc ?? "", StringComparer.Ordinal)
            .ThenBy(x => x.InputIndex)
            .ToList();
        var list = new List<IndexedTrial>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
            list.Add(new IndexedTrial(i + 1, ordered[i].Summary));
        return list;
    }

    public static List<IndexedTrial> Sort(
        IReadOnlyList<SandboxRunSummary> history,
        TrialSortColumn column,
        bool descending)
    {
        List<IndexedTrial> list = AssignChronologicalNumbers(history);

        list.Sort((a, b) =>
        {
            int cmp = ComparePrimary(a, b, column);
            if (cmp != 0)
                return descending ? -cmp : cmp;
            return b.TrialNumber.CompareTo(a.TrialNumber);
        });
        return list;
    }

    private static int ComparePrimary(IndexedTrial a, IndexedTrial b, TrialSortColumn column) => column switch
    {
        TrialSortColumn.TrialNumber => a.TrialNumber.CompareTo(b.TrialNumber),
        TrialSortColumn.Source => string.CompareOrdinal(FormatSourceBadge(a.Summary), FormatSourceBadge(b.Summary)),
        TrialSortColumn.Result => OutcomeRank(a.Summary).CompareTo(OutcomeRank(b.Summary)),
        TrialSortColumn.HpLost => (-a.Summary.NetHpDelta).CompareTo(-b.Summary.NetHpDelta),
        TrialSortColumn.EndHp => a.Summary.EndHpFinal.CompareTo(b.Summary.EndHpFinal),
        TrialSortColumn.EnemyHp => ParseTotalEnemyHpLeft(a.Summary).CompareTo(ParseTotalEnemyHpLeft(b.Summary)),
        TrialSortColumn.Turns => a.Summary.TurnsTaken.CompareTo(b.Summary.TurnsTaken),
        TrialSortColumn.Potions => ComparePotions(a.Summary, b.Summary),
        TrialSortColumn.Candidate => string.Compare(a.Summary.CandidateLabel, b.Summary.CandidateLabel, StringComparison.OrdinalIgnoreCase),
        _ => a.TrialNumber.CompareTo(b.TrialNumber),
    };

    private static int OutcomeRank(SandboxRunSummary s)
    {
        if (s.IsCancelledEffective)
            return 5;
        return s.Outcome switch
        {
            SandboxOutcome.Victory => s.HasStolenCards ? 2 : 0,
            SandboxOutcome.Completed => s.HasStolenCards ? 2 : 1,
            SandboxOutcome.EndedEarly => 3,
            SandboxOutcome.Defeat => 4,
            SandboxOutcome.Cancelled => 5,
            _ => 6,
        };
    }

    private static int ComparePotions(SandboxRunSummary a, SandboxRunSummary b)
    {
        int cmp = a.PotionsUsed.Count.CompareTo(b.PotionsUsed.Count);
        if (cmp != 0) return cmp;
        return a.PotionsGained.Count.CompareTo(b.PotionsGained.Count);
    }

    public static string FormatSourceBadge(SandboxRunSummary s)
    {
        string source = s.IsReal ? "Real"
            : s.SourceKind == TrialSourceKind.StatsModeAttempt ? "Stats"
            : (s.IsSameSeedReplay || s.SourceKind == TrialSourceKind.PostFightSameSeed) ? "Same seed"
            : s.ReusePracticeSeed ? "Replay"
            : s.SourceKind == TrialSourceKind.PostFightRefight ? "Refight"
            : "Practice";
        return s.IsCrossRun ? $"Past {source.ToLowerInvariant()}" : source;
    }

    public static string FormatOutcome(SandboxOutcome outcome) => outcome switch
    {
        SandboxOutcome.Victory => "Victory",
        SandboxOutcome.Defeat => "Defeat",
        SandboxOutcome.EndedEarly => "Stopped",
        SandboxOutcome.Completed => "Done",
        SandboxOutcome.Cancelled => "Cancelled",
        _ => outcome.ToString(),
    };

    public static string FormatOutcome(SandboxRunSummary s)
    {
        if (s.IsCancelledEffective)
            return "Cancelled";
        if (s.HasStolenCards)
        {
            return s.Outcome switch
            {
                SandboxOutcome.Victory => "Win (Stolen)",
                SandboxOutcome.Completed => "Done (Stolen)",
                _ => FormatOutcome(s.Outcome),
            };
        }
        return FormatOutcome(s.Outcome);
    }

    public static string FormatWinRecord(IReadOnlyList<SandboxRunSummary> group, OutcomeRangeStats stats)
    {
        if (stats.Trials > 0) return $"{stats.Wins} / {stats.Trials}";
        // Replay rows describe their own outcomes but never contribute to fresh averages.
        var completed = group.Where(t => t.IsReplay && !t.IsCancelledEffective &&
            t.Outcome != SandboxOutcome.EndedEarly).ToArray();
        return completed.Length == 0 ? "—" : $"{completed.Count(t => t.IsWin)} / {completed.Length}";
    }

    public static string ChoiceName(string label) => label switch
    {
        "Current State" => "Unchanged deck",
        "Current State (No Action)" => "No action",
        _ => label,
    };

    internal static CandidateDisplayInfo LoadoutLabel(IReadOnlyList<SandboxRunSummary> items,
        IReadOnlyDictionary<string, CandidateDisplayInfo> display)
    {
        var first = items[0];
        var labels = items.GroupBy(t => t.CandidateLabel, StringComparer.Ordinal).ToList();
        if (labels.Count == 1) return display[first.CandidateLabel] with { IsReal = first.IsReal };
        // One effective state can be reached by different choices. Naming the entire
        // row after its first trial would attribute every win to that one choice.
        string name = string.Join(" · ", labels.Select(g => $"{ChoiceName(g.Key)} ({g.Count()})"));
        return new(name, name, null, -1, false, first.IsReal);
    }

    public static string FormatLatestResult(SandboxRunSummary s)
    {
        string status = s.IsCancelledEffective ? "Excluded" : FormatOutcome(s);
        string source = s.IsReplay ? "Last replay" : "Last fight";
        string turns = s.TurnsTaken == 1 ? "1 turn" : $"{s.TurnsTaken} turns";
        string hp = s.IsCancelledEffective ? "" : $" · {FormatEndHp(s)} HP left ({FormatHpDelta(s)}) · {turns}";
        return $"{source} · {status}{hp} · {ChoiceName(s.CandidateLabel)} vs {s.TargetName}";
    }

    public static string FormatHpDelta(SandboxRunSummary s)
    {
        int d = s.NetHpDelta;
        if (d == 0) return "0";
        return d > 0
            ? "+" + d.ToString(CultureInfo.InvariantCulture)
            : d.ToString(CultureInfo.InvariantCulture);
    }

    public static string FormatEndHp(SandboxRunSummary s) =>
        $"{s.EndHpFinal.ToString(CultureInfo.InvariantCulture)}/{s.EndMaxHp.ToString(CultureInfo.InvariantCulture)}";

    public static string FormatPotionDelta(SandboxRunSummary s)
    {
        int used = s.PotionsUsed.Count;
        int gained = s.PotionsGained.Count;
        if (used == 0 && gained == 0)
            return "—";
        if (used == 1 && gained == 0)
            return $"-1 {ShortenPotionName(s.PotionsUsed[0], 10)}";
        if (used > 1 && gained == 0)
            return $"-{used.ToString(CultureInfo.InvariantCulture)} pot";
        if (used == 0 && gained > 0)
            return $"+{gained.ToString(CultureInfo.InvariantCulture)} pot";
        return $"-{used.ToString(CultureInfo.InvariantCulture)}/+{gained.ToString(CultureInfo.InvariantCulture)}";
    }

    public static string FormatEnemyHpLeft(SandboxRunSummary s)
    {
        if (s.Outcome == SandboxOutcome.Victory || string.IsNullOrWhiteSpace(s.RemainingEnemiesSummary))
            return "—";
        var chunks = new List<string>();
        foreach (string raw in s.RemainingEnemiesSummary.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = raw.Trim();
            int open = trimmed.LastIndexOf('(');
            int close = trimmed.LastIndexOf(')');
            if (open >= 0 && close > open + 1)
                chunks.Add(trimmed[(open + 1)..close]);
            else
                chunks.Add(trimmed);
        }
        return chunks.Count > 0 ? string.Join(", ", chunks) : "—";
    }

    public static int ParseTotalEnemyHpLeft(SandboxRunSummary s)
    {
        if (s.Outcome == SandboxOutcome.Victory || string.IsNullOrWhiteSpace(s.RemainingEnemiesSummary))
            return 0;
        int total = 0;
        foreach (string raw in s.RemainingEnemiesSummary.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int open = raw.LastIndexOf('(');
            int slash = open >= 0 ? raw.IndexOf('/', open) : -1;
            if (open >= 0 && slash > open + 1 &&
                int.TryParse(raw[(open + 1)..slash].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int hp))
            {
                total += hp;
            }
        }
        return total;
    }

    public static (string IntPart, string TailPart) SplitDecimalParts(string text)
    {
        if (string.IsNullOrEmpty(text))
            return ("", "");
        int dot = text.IndexOf('.');
        if (dot >= 0)
            return (text[..dot], text[dot..]);
        if (text.EndsWith('%'))
            return (text[..^1], "%");
        return (text, "");
    }

    public static string FormatSignedOneDecimal(double value)
    {
        double rounded = Math.Round(value, 1, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded) < 0.05)
            return "0.0";
        return rounded > 0
            ? "+" + rounded.ToString("0.0", CultureInfo.InvariantCulture)
            : rounded.ToString("0.0", CultureInfo.InvariantCulture);
    }

    public static string FormatAllChanges(SandboxRunSummary s)
    {
        var parts = new List<string>();
        string potions = FormatPotionDelta(s);
        if (potions != "—")
            parts.Add(potions);
        string other = FormatOtherChanges(s);
        if (other != "—")
            parts.Add(other);
        return parts.Count > 0 ? string.Join(" · ", parts) : "—";
    }

    public static string FormatOtherChanges(SandboxRunSummary s)
    {
        var parts = new List<string>();
        if (s.HasStolenCards)
            parts.Add($"Stolen: {string.Join(", ", s.StolenCards)}");
        if (s.GoldDelta != 0)
            parts.Add(s.GoldDelta > 0 ? $"+{s.GoldDelta}g" : $"{s.GoldDelta}g");
        if (s.DeckChanges.Count > 0)
            parts.Add(string.Join(", ", s.DeckChanges));
        if (s.RelicCounterChanges.Count > 0)
            parts.Add(string.Join(", ", s.RelicCounterChanges));
        return parts.Count > 0 ? string.Join(" · ", parts) : "—";
    }

    public static string BuildRowTooltip(int trialNumber, SandboxRunSummary s, bool isLatest = false)
    {
        var sb = new StringBuilder();
        string originLabel = s.IsReal ? "Real fight" : s.IsSameSeedReplay ? "Same-seed replay" :
            s.ReusePracticeSeed ? "Repeated practice seed" : s.SourceKind switch
            {
                TrialSourceKind.StatsModeAttempt => "Stats Mode attempt",
                TrialSourceKind.PostFightRefight => "Post-fight refight",
                TrialSourceKind.WhatIfSim => "Choice test",
                _ => "Practice",
            };
        string latestPrefix = isLatest ? "[LATEST RUN] " : "";
        sb.AppendLine($"{latestPrefix}Trial #{trialNumber} — {FormatOutcome(s)} ({originLabel})");
        if (s.IsCancelledEffective)
            sb.AppendLine("Status: Cancelled (excluded from summary stats, plot, and debrief)");
        else if (s.Outcome == SandboxOutcome.EndedEarly)
            sb.AppendLine("Stopped early. Excluded from the comparison.");
        else if (s.IsReplay)
            sb.AppendLine("Replay. Excluded from fresh attempts.");
        sb.AppendLine($"Scenario: {s.CandidateLabel} vs {s.TargetName}");
        if (s.IsCrossRun || s.SourceFloor > 0 || !string.IsNullOrEmpty(s.RecordedAtUtc))
            sb.AppendLine($"Provenance: {(s.IsCrossRun ? "Saved history" : "Current session")} | Floor {s.SourceFloor}{(!string.IsNullOrEmpty(s.RecordedAtUtc) ? $" | {s.RecordedAtUtc}" : "")}");
        if (s.HpDiffFromCurrent != 0)
            sb.AppendLine($"Start HP diff vs current: {(s.HpDiffFromCurrent > 0 ? $"+{s.HpDiffFromCurrent}" : $"{s.HpDiffFromCurrent}")} HP");
        sb.AppendLine($"HP: {s.StartHp} -> {s.EndHpFinal}/{s.EndMaxHp} (net {FormatHpDelta(s)}, pre-heal {s.EndHpBeforePostCombatHeals}/{s.EndMaxHp}) | Turns: {s.TurnsTaken}");
        if (s.HasStolenCards)
            sb.AppendLine($"Cards Stolen: {string.Join(", ", s.StolenCards)}");
        if (s.PotionsUsed.Count > 0)
            sb.AppendLine($"Potions Used: {string.Join(", ", s.PotionsUsed)}");
        if (s.PotionsGained.Count > 0)
            sb.AppendLine($"Potions Gained: {string.Join(", ", s.PotionsGained)}");
        if (s.GoldDelta != 0)
            sb.AppendLine($"Gold: {(s.GoldDelta > 0 ? $"+{s.GoldDelta}" : $"{s.GoldDelta}")}g");
        if (s.DeckChanges.Count > 0)
            sb.AppendLine($"Deck: {string.Join(", ", s.DeckChanges)}");
        if (s.RelicCounterChanges.Count > 0)
            sb.AppendLine($"Relics: {string.Join(", ", s.RelicCounterChanges)}");
        if (!string.IsNullOrEmpty(s.RemainingEnemiesSummary))
            sb.AppendLine($"Alive Enemies: {s.RemainingEnemiesSummary}");
        return sb.ToString().TrimEnd();
    }

    public static List<SandboxRunSummary> MergeWithMatches(
        IReadOnlyList<SandboxRunSummary> sessionTrials,
        IReadOnlyList<SandboxRunSummary> matchedTrials)
    {
        var merged = new List<SandboxRunSummary>(sessionTrials.Count + matchedTrials.Count);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (SandboxRunSummary s in sessionTrials)
        {
            merged.Add(s);
            if (!string.IsNullOrEmpty(s.TrialId))
                seenIds.Add(s.TrialId);
        }
        foreach (SandboxRunSummary m in matchedTrials)
        {
            if (!string.IsNullOrEmpty(m.TrialId) && !seenIds.Add(m.TrialId))
                continue;
            merged.Add(m);
        }
        return merged;
    }

    public static string GetTargetKey(SandboxRunSummary s) =>
        !string.IsNullOrEmpty(s.EncounterId) ? s.EncounterId : throw new InvalidOperationException("This attempt has no encounter identifier.");

    public static bool IsSameTrial(SandboxRunSummary a, SandboxRunSummary? b)
    {
        if (b == null)
            return false;
        if (ReferenceEquals(a, b))
            return true;
        if (!string.IsNullOrEmpty(a.TrialId) && !string.IsNullOrEmpty(b.TrialId))
            return string.Equals(a.TrialId, b.TrialId, StringComparison.Ordinal);
        return false;
    }

    public static Dictionary<string, CandidateDisplayInfo> BuildCandidateDisplayMap(
        IReadOnlyList<SandboxRunSummary> trials)
    {
        var map = new Dictionary<string, CandidateDisplayInfo>(StringComparer.Ordinal);
        var uniqueLabels = new List<string>();
        var realLabels = trials.Where(s => s.IsReal).Select(s => s.CandidateLabel).ToHashSet(StringComparer.Ordinal);
        foreach (SandboxRunSummary s in trials)
        {
            if (map.ContainsKey(s.CandidateLabel))
                continue;
            map[s.CandidateLabel] = null!;
            uniqueLabels.Add(s.CandidateLabel);
        }

        // Identify shop-package labels (non-baseline, non-real labels formatted with "(Xg)" cost suffix
        // or multi-item comma-separated +/- tokens) so we can assign P1/P2/... badges and highlight diffs.
        var parsedShopPackages = new Dictionary<string, (List<string> Tokens, string? CostSuffix)>(StringComparer.Ordinal);
        foreach (string label in uniqueLabels)
        {
            if (IsBaselineCandidateLabel(label) || realLabels.Contains(label))
                continue;
            if (TryParseShopPackageLabel(label, out List<string> tokens, out string? costSuffix))
                parsedShopPackages[label] = (tokens, costSuffix);
        }

        bool usePackageBadges = parsedShopPackages.Count >= 2;
        HashSet<string>? sharedTokens = null;
        if (usePackageBadges && parsedShopPackages.Values.Any(p => p.Tokens.Count >= 2) &&
            parsedShopPackages.Keys.Any(k => k.Length > 26))
        {
            foreach ((List<string> tokens, _) in parsedShopPackages.Values)
            {
                if (sharedTokens == null)
                    sharedTokens = new HashSet<string>(tokens, StringComparer.Ordinal);
                else
                    sharedTokens.IntersectWith(tokens);
            }
            if (sharedTokens != null && sharedTokens.Count == 0)
                sharedTokens = null;
        }

        int paletteIdx = 0;
        int pkgIdx = 0;
        foreach (string label in uniqueLabels)
        {
            bool isReal = realLabels.Contains(label);
            bool isBaseline = IsBaselineCandidateLabel(label);
            int assignedPalette = (isReal || isBaseline) ? -1 : paletteIdx++;
            string? badge = null;
            string shortLabel = ChoiceName(label);

            if (usePackageBadges && parsedShopPackages.TryGetValue(label, out (List<string> Tokens, string? CostSuffix) parsed))
            {
                pkgIdx++;
                badge = $"P{pkgIdx.ToString(CultureInfo.InvariantCulture)}";
                if (sharedTokens != null && sharedTokens.Count > 0)
                {
                    List<string> uniqueToks = parsed.Tokens.Where(t => !sharedTokens.Contains(t)).ToList();
                    string costClean = parsed.CostSuffix != null ? parsed.CostSuffix.Trim('(', ')') : "";
                    if (uniqueToks.Count > 0)
                    {
                        string suffix = string.IsNullOrEmpty(costClean)
                            ? $"(+{sharedTokens.Count} shared)"
                            : $"({costClean}, +{sharedTokens.Count} shared)";
                        shortLabel = $"{string.Join(", ", uniqueToks)} {suffix}";
                    }
                    else
                    {
                        string suffix = string.IsNullOrEmpty(costClean) ? "(shared core)" : $"({costClean}, core)";
                        shortLabel = $"{string.Join(", ", parsed.Tokens)} {suffix}";
                    }
                }
            }

            map[label] = new CandidateDisplayInfo(label, shortLabel, badge, assignedPalette, isBaseline, isReal);
        }

        return map;
    }

    private static bool IsBaselineCandidateLabel(string label) =>
        string.Equals(label, "Buy Nothing", StringComparison.Ordinal) ||
        string.Equals(label, "Current State", StringComparison.Ordinal) ||
        string.Equals(label, "Current State (No Action)", StringComparison.Ordinal) ||
        string.Equals(label, "Current Deck", StringComparison.Ordinal) ||
        string.Equals(label, "Skip (Current Deck)", StringComparison.Ordinal);

    private static bool TryParseShopPackageLabel(string label, out List<string> tokens, out string? costSuffix)
    {
        tokens = new List<string>();
        costSuffix = null;
        if (string.IsNullOrWhiteSpace(label))
            return false;

        string body = label.Trim();
        int openParen = body.LastIndexOf(" (", StringComparison.Ordinal);
        if (openParen > 0 && body.EndsWith("g)", StringComparison.Ordinal))
        {
            string inner = body[(openParen + 2)..^2];
            if (int.TryParse(inner, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                costSuffix = body[(openParen + 1)..];
                body = body[..openParen].Trim();
            }
        }

        bool looksLikeShop = costSuffix != null || body.Contains(", +", StringComparison.Ordinal) || body.Contains(", -", StringComparison.Ordinal);
        if (!looksLikeShop)
            return false;

        foreach (string part in body.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string tok = part.Trim();
            if (tok.Length > 0)
                tokens.Add(tok);
        }
        return tokens.Count > 0;
    }

    public static List<(string TargetKey, string TargetName, List<SandboxRunSummary> Trials)> GroupByTarget(
        IReadOnlyList<SandboxRunSummary> trials)
    {
        var result = new List<(string TargetKey, string TargetName, List<SandboxRunSummary> Trials)>();
        var indexByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (SandboxRunSummary s in trials)
        {
            string key = GetTargetKey(s);
            string name = !string.IsNullOrEmpty(s.TargetName) ? s.TargetName : key;
            if (!indexByKey.TryGetValue(key, out int idx))
            {
                idx = result.Count;
                indexByKey[key] = idx;
                result.Add((key, name, new List<SandboxRunSummary>()));
            }
            result[idx].Trials.Add(s);
        }
        return result;
    }

    private static string ShortenPotionName(string rawId, int maxLen)
    {
        string cleaned = rawId.Trim();
        if (cleaned.EndsWith("_POTION", StringComparison.OrdinalIgnoreCase) && cleaned.Length > 7)
            cleaned = cleaned[..^7];
        else if (cleaned.EndsWith("Potion", StringComparison.Ordinal) && cleaned.Length > 6)
            cleaned = cleaned[..^6];

        if (cleaned.IndexOf('_') >= 0 || cleaned == cleaned.ToUpperInvariant())
        {
            string[] words = cleaned.Split('_', StringSplitOptions.RemoveEmptyEntries);
            cleaned = string.Join(" ", words.Select(w =>
                w.Length <= 1
                    ? w.ToUpperInvariant()
                    : char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
        }

        cleaned = cleaned.Trim();
        if (cleaned.Length == 0)
            return "pot";
        return cleaned.Length <= maxLen ? cleaned : cleaned[..maxLen].TrimEnd();
    }
}

internal static class SandboxBannerFormatter
{
    public static string Format(
        bool isWhatIf,
        string targetName,
        string? targetContextTag,
        string candidateLabel,
        bool hasMutations,
        int? overrideStartHp,
        int originFloor)
    {
        if (!isWhatIf && !hasMutations && !overrideStartHp.HasValue)
            return "Training: alt seed";

        string target = string.IsNullOrWhiteSpace(targetName) ? "Fight" : targetName.Trim();
        if (!string.IsNullOrWhiteSpace(targetContextTag)
            && !target.Contains(targetContextTag, StringComparison.OrdinalIgnoreCase))
        {
            target = $"{target} ({targetContextTag.Trim()})";
        }

        string choice;
        if (hasMutations)
        {
            string label = string.IsNullOrWhiteSpace(candidateLabel) ? "choice" : candidateLabel.Trim();
            choice = overrideStartHp.HasValue
                ? $"if {label}, {overrideStartHp.Value} HP"
                : $"if {label}";
        }
        else if (overrideStartHp.HasValue)
        {
            choice = $"at {overrideStartHp.Value} HP";
        }
        else
        {
            choice = "current deck";
        }

        string floorSuffix = originFloor > 0 ? $" (F{originFloor})" : string.Empty;
        return $"Sim vs {target} · {choice}{floorSuffix}";
    }
}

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
}

internal enum TrialSortColumn
{
    TrialNumber,
    Source,
    Result,
    HpLost,
    EndHp,
    Turns,
    Potions,
    Candidate,
}

internal sealed record IndexedTrial(int TrialNumber, SandboxRunSummary Summary);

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
    string? TrialId = null)
{
    public int NetHpDelta => EndHpFinal - StartHp;
    public int CombatOnlyHpDelta => EndHpBeforePostCombatHeals - StartHp;
}

internal sealed record AggregateStats(
    int Trials,
    int Wins,
    int Defeats,
    int EndedEarly,
    double AvgNetHpDelta,
    double AvgTurns);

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
    int TrialsUsingPotions);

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
    private readonly List<SandboxRunSummary> _history = new();

    public string? LastAltSeed { get; private set; }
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
                LastAltSeed = candidate;
                return candidate;
            }
        }
        throw new InvalidOperationException("Failed to generate a distinct alternative seed.");
    }

    public void RecordSummary(SandboxRunSummary summary)
    {
        _history.Add(summary);
        if (!string.IsNullOrEmpty(summary.AltSeed))
        {
            _usedSeeds.Add(CanonicalizeSeed(summary.AltSeed));
            LastAltSeed = summary.AltSeed;
        }
    }

    public AggregateStats GetAggregateStats(string? candidateLabel = null, string? targetName = null)
    {
        List<SandboxRunSummary> items = FilterHistory(candidateLabel, targetName);
        if (items.Count == 0)
            return new AggregateStats(0, 0, 0, 0, 0.0, 0.0);

        int wins = items.Count(IsWinOutcome);
        int defeats = items.Count(s => s.Outcome == SandboxOutcome.Defeat);
        int early = items.Count(s => s.Outcome == SandboxOutcome.EndedEarly);
        double avgHp = items.Average(s => s.NetHpDelta);
        double avgTurns = items.Average(s => s.TurnsTaken);
        return new AggregateStats(items.Count, wins, defeats, early, avgHp, avgTurns);
    }

    public OutcomeRangeStats GetOutcomeRangeStats(string? candidateLabel = null, string? targetName = null) =>
        ComputeOutcomeRangeStats(FilterHistory(candidateLabel, targetName));

    public static OutcomeRangeStats ComputeOutcomeRangeStats(IReadOnlyList<SandboxRunSummary> items)
    {
        if (items.Count == 0)
        {
            return new OutcomeRangeStats(0, 0, 0, 0, 0, 0.0, 0, 0.0, 0, 0.0, 0, 0.0, 0, 0, 0.0, 0, 0);
        }

        int wins = items.Count(IsWinOutcome);
        int defeats = items.Count(s => s.Outcome == SandboxOutcome.Defeat);
        int early = items.Count(s => s.Outcome == SandboxOutcome.EndedEarly);

        int bestNetHp = items.Max(s => s.NetHpDelta);
        int worstNetHp = items.Min(s => s.NetHpDelta);
        double medianNetHp = ComputeMedian(items.Select(s => s.NetHpDelta));
        double avgNetHp = items.Average(s => s.NetHpDelta);

        int minHpLost = items.Min(s => Math.Max(0, -s.NetHpDelta));
        int maxHpLost = items.Max(s => Math.Max(0, -s.NetHpDelta));
        double medianHpLost = ComputeMedian(items.Select(s => Math.Max(0, -s.NetHpDelta)));
        double avgHpLost = items.Average(s => Math.Max(0, -s.NetHpDelta));

        int minTurns = items.Min(s => s.TurnsTaken);
        int maxTurns = items.Max(s => s.TurnsTaken);
        double avgTurns = items.Average(s => s.TurnsTaken);

        int totalPotionsUsed = items.Sum(s => s.PotionsUsed.Count);
        int trialsUsingPotions = items.Count(s => s.PotionsUsed.Count > 0);

        return new OutcomeRangeStats(
            items.Count,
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
            trialsUsingPotions);
    }

    private List<SandboxRunSummary> FilterHistory(string? candidateLabel, string? targetName)
    {
        IEnumerable<SandboxRunSummary> filtered = _history;
        if (candidateLabel != null)
            filtered = filtered.Where(s => s.CandidateLabel == candidateLabel);
        if (targetName != null)
            filtered = filtered.Where(s => s.TargetName == targetName);
        return filtered.ToList();
    }

    private static bool IsWinOutcome(SandboxRunSummary s) =>
        s.Outcome == SandboxOutcome.Victory || s.Outcome == SandboxOutcome.Completed;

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
        TrialSortColumn.Candidate => false,
        _ => true,
    };

    public static List<IndexedTrial> Sort(
        IReadOnlyList<SandboxRunSummary> history,
        TrialSortColumn column,
        bool descending)
    {
        var list = new List<IndexedTrial>(history.Count);
        for (int i = 0; i < history.Count; i++)
            list.Add(new IndexedTrial(i + 1, history[i]));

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
        TrialSortColumn.Source => (a.Summary.IsReal ? 0 : 1).CompareTo(b.Summary.IsReal ? 0 : 1),
        TrialSortColumn.Result => OutcomeRank(a.Summary.Outcome).CompareTo(OutcomeRank(b.Summary.Outcome)),
        TrialSortColumn.HpLost => (-a.Summary.NetHpDelta).CompareTo(-b.Summary.NetHpDelta),
        TrialSortColumn.EndHp => a.Summary.EndHpFinal.CompareTo(b.Summary.EndHpFinal),
        TrialSortColumn.Turns => a.Summary.TurnsTaken.CompareTo(b.Summary.TurnsTaken),
        TrialSortColumn.Potions => ComparePotions(a.Summary, b.Summary),
        TrialSortColumn.Candidate => string.Compare(a.Summary.CandidateLabel, b.Summary.CandidateLabel, StringComparison.OrdinalIgnoreCase),
        _ => a.TrialNumber.CompareTo(b.TrialNumber),
    };

    private static int OutcomeRank(SandboxOutcome outcome) => outcome switch
    {
        SandboxOutcome.Victory => 0,
        SandboxOutcome.Completed => 1,
        SandboxOutcome.EndedEarly => 2,
        SandboxOutcome.Defeat => 3,
        _ => 4,
    };

    private static int ComparePotions(SandboxRunSummary a, SandboxRunSummary b)
    {
        int cmp = a.PotionsUsed.Count.CompareTo(b.PotionsUsed.Count);
        if (cmp != 0) return cmp;
        return a.PotionsGained.Count.CompareTo(b.PotionsGained.Count);
    }

    public static string FormatSourceBadge(SandboxRunSummary s) =>
        s.IsReal ? "Real" : "Sim";

    public static string FormatOutcome(SandboxOutcome outcome) => outcome switch
    {
        SandboxOutcome.Victory => "Victory",
        SandboxOutcome.Defeat => "Defeat",
        SandboxOutcome.EndedEarly => "Ended",
        SandboxOutcome.Completed => "Done",
        _ => outcome.ToString(),
    };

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

    public static string FormatOtherChanges(SandboxRunSummary s)
    {
        var parts = new List<string>();
        if (s.GoldDelta != 0)
            parts.Add(s.GoldDelta > 0 ? $"+{s.GoldDelta}g" : $"{s.GoldDelta}g");
        if (s.DeckChanges.Count > 0)
            parts.Add(string.Join(", ", s.DeckChanges));
        if (s.RelicCounterChanges.Count > 0)
            parts.Add(string.Join(", ", s.RelicCounterChanges));
        if (!string.IsNullOrEmpty(s.RemainingEnemiesSummary))
            parts.Add($"Alive: {s.RemainingEnemiesSummary}");
        return parts.Count > 0 ? string.Join(" · ", parts) : "—";
    }

    public static string BuildRowTooltip(int trialNumber, SandboxRunSummary s)
    {
        var sb = new StringBuilder();
        string originLabel = s.IsReal ? "Real Play" : "Alt-Seed Sim";
        sb.AppendLine($"Trial #{trialNumber} — {FormatOutcome(s.Outcome)} ({originLabel}) | Seed: {s.AltSeed}");
        sb.AppendLine($"Scenario: {s.CandidateLabel} vs {s.TargetName}");
        if (s.IsCrossRun || s.SourceFloor > 0 || !string.IsNullOrEmpty(s.RecordedAtUtc))
            sb.AppendLine($"Provenance: {(s.IsCrossRun ? "Cross-Run" : "Current Session")} | Floor {s.SourceFloor}{(!string.IsNullOrEmpty(s.RecordedAtUtc) ? $" | {s.RecordedAtUtc}" : "")}");
        if (s.HpDiffFromCurrent != 0)
            sb.AppendLine($"Start HP diff vs current: {(s.HpDiffFromCurrent > 0 ? $"+{s.HpDiffFromCurrent}" : $"{s.HpDiffFromCurrent}")} HP");
        sb.AppendLine($"HP: {s.StartHp} -> {s.EndHpFinal}/{s.EndMaxHp} (net {FormatHpDelta(s)}, pre-heal {s.EndHpBeforePostCombatHeals}/{s.EndMaxHp}) | Turns: {s.TurnsTaken}");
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

    public static List<(string TargetKey, string TargetName, List<SandboxRunSummary> Trials)> GroupByTarget(
        IReadOnlyList<SandboxRunSummary> trials)
    {
        var result = new List<(string TargetKey, string TargetName, List<SandboxRunSummary> Trials)>();
        var indexByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (SandboxRunSummary s in trials)
        {
            string key = !string.IsNullOrEmpty(s.EncounterId) ? s.EncounterId : s.TargetName;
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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrainMode.Core;

internal enum StatsFightRule
{
    Standard = 0,
    BestOf2 = 1,
    WorstOf2 = 2,
}

internal sealed record StatsModeRunConfig(
    StatsFightRule FightRule = StatsFightRule.Standard,
    decimal EnemyHpMultiplier = 1m)
{
    public static readonly StatsModeRunConfig Default = new(StatsFightRule.Standard, 1m);

    public bool UsesDoubleFight => FightRule is StatsFightRule.BestOf2 or StatsFightRule.WorstOf2;
    public bool IsModified => UsesDoubleFight || EnemyHpMultiplier > 1m;

    public string FormatBadgeText()
    {
        var parts = new List<string>();
        if (FightRule == StatsFightRule.BestOf2)
            parts.Add("Best of 2");
        else if (FightRule == StatsFightRule.WorstOf2)
            parts.Add("Worst of 2");
        if (EnemyHpMultiplier > 1m)
            parts.Add(SpecialFightLogic.FormatMultiplierOptionLabel(EnemyHpMultiplier));
        return parts.Count == 0 ? "Stats: Standard" : "Stats: " + string.Join(" · ", parts);
    }
}

internal sealed record StatsAttemptOutcome(
    int AttemptNumber,
    string Seed,
    bool IsOriginalSeed,
    SandboxOutcome Outcome,
    int StartHp,
    int EndHpFinal,
    int EndMaxHp,
    int TurnsTaken,
    int PotionsUsedCount,
    string? PostCombatSaveJson,
    SandboxRunSummary Summary)
{
    public bool IsVictory => Outcome is SandboxOutcome.Victory or SandboxOutcome.Completed;
}

internal sealed record StatsFightResolution(
    StatsFightRule Rule,
    StatsAttemptOutcome Attempt1,
    StatsAttemptOutcome? Attempt2,
    StatsAttemptOutcome Chosen,
    bool ShouldEndRunInDefeat,
    int HpDifferenceFromAttempt1,
    string ReasonSummary);

internal sealed record DoubleOrNothingSummary(
    int FreshWins,
    int FreshCompleted,
    int ConsecutiveFreshWins,
    bool Cleared)
{
    public string FormatBadge()
    {
        if (FreshCompleted == 0)
            return "Double or Nothing: 0 fresh-seed fights";
        int pct = (int)Math.Round(100.0 * FreshWins / FreshCompleted, MidpointRounding.AwayFromZero);
        string status = Cleared
            ? (ConsecutiveFreshWins >= 2 ? $"{ConsecutiveFreshWins} straight fresh wins" : "Double or Nothing cleared")
            : "Fresh seed lost";
        return $"Double or Nothing: {FreshWins}/{FreshCompleted} fresh wins ({pct}%) · {status}";
    }
}

internal sealed record StatsModeRunRecord(
    string SeedGroupId,
    long RunStartSeconds,
    StatsFightRule FightRule,
    decimal EnemyHpMultiplier,
    int FightsResolved = 0,
    int KeptAttempt1 = 0,
    int KeptAttempt2 = 0,
    int NetHpDeltaFromRule = 0,
    int DeathsSaved = 0,
    int DeathsCaused = 0)
{
    [JsonIgnore]
    public StatsModeRunConfig Config => new(FightRule, EnemyHpMultiplier);
}

/// <summary>
/// Pure deterministic rules for Stats Mode (Best of 2, Worst of 2 / Double or Nothing,
/// and always-on enemy HP weight) plus Double or Nothing streak math.
/// Outcomes are judged strictly by survival and ending HP, ignoring potions.
/// </summary>
internal static class StatsModeLogic
{
    public static string FormatRuleName(StatsFightRule rule) => rule switch
    {
        StatsFightRule.Standard => "Standard (1 fight)",
        StatsFightRule.BestOf2 => "Best of 2",
        StatsFightRule.WorstOf2 => "Worst of 2 (Double or Nothing)",
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "Unknown Stats Mode rule."),
    };

    public static string FormatRuleDescription(StatsFightRule rule) => rule switch
    {
        StatsFightRule.Standard =>
            "Single-seed combat with optional always-on enemy HP weight.",
        StatsFightRule.BestOf2 =>
            "Fight every combat twice from identical starting conditions (original seed + fresh seed) and keep the higher ending HP (ignoring potions). Surviving either fight continues the run.",
        StatsFightRule.WorstOf2 =>
            "Fight every combat twice from identical starting conditions (original seed + fresh seed). Both fights must be won, and the lower ending HP (ignoring potions) is kept.",
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "Unknown Stats Mode rule."),
    };

    public static bool NeedsSecondFight(StatsFightRule rule, SandboxOutcome attempt1Outcome) => rule switch
    {
        StatsFightRule.Standard => false,
        StatsFightRule.BestOf2 => true,
        StatsFightRule.WorstOf2 => attempt1Outcome is SandboxOutcome.Victory or SandboxOutcome.Completed,
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "Unknown Stats Mode rule."),
    };

    /// <summary>
    /// Compares two completed attempts strictly by survival then ending HP, ignoring potions.
    /// Returns &gt; 0 if <paramref name="a"/> is better than <paramref name="b"/>,
    /// &lt; 0 if worse, and 0 if tied.
    /// </summary>
    public static int CompareOutcomes(StatsAttemptOutcome a, StatsAttemptOutcome b)
    {
        if (a.IsVictory != b.IsVictory)
            return a.IsVictory ? 1 : -1;
        if (!a.IsVictory)
            return 0;
        return a.EndHpFinal.CompareTo(b.EndHpFinal);
    }

    public static StatsFightResolution ResolvePair(
        StatsFightRule rule,
        StatsAttemptOutcome attempt1,
        StatsAttemptOutcome? attempt2)
    {
        if (rule == StatsFightRule.Standard)
            throw new InvalidOperationException("Standard mode does not resolve paired fights.");

        if (rule == StatsFightRule.WorstOf2 && !attempt1.IsVictory)
        {
            return new StatsFightResolution(
                Rule: rule,
                Attempt1: attempt1,
                Attempt2: attempt2,
                Chosen: attempt1,
                ShouldEndRunInDefeat: true,
                HpDifferenceFromAttempt1: 0,
                ReasonSummary: "Defeat on Fight 1 (Worst of 2 ends the run)");
        }

        if (attempt2 == null)
            throw new ArgumentNullException(nameof(attempt2), "A second fight outcome is required.");

        int cmp = CompareOutcomes(attempt2, attempt1);
        StatsAttemptOutcome chosen;
        string reason;

        if (rule == StatsFightRule.BestOf2)
        {
            if (cmp > 0)
            {
                chosen = attempt2;
                reason = !attempt1.IsVictory
                    ? $"Kept Fight 2 (Victory at {attempt2.EndHpFinal} HP vs Defeat)"
                    : $"Kept Fight 2 ({attempt2.EndHpFinal} HP vs {attempt1.EndHpFinal} HP, ignoring potions)";
            }
            else if (cmp < 0)
            {
                chosen = attempt1;
                reason = !attempt2.IsVictory
                    ? $"Kept Fight 1 (Victory at {attempt1.EndHpFinal} HP vs Defeat)"
                    : $"Kept Fight 1 ({attempt1.EndHpFinal} HP vs {attempt2.EndHpFinal} HP, ignoring potions)";
            }
            else
            {
                chosen = attempt1;
                reason = attempt1.IsVictory
                    ? $"Tied at {attempt1.EndHpFinal} HP (kept Fight 1)"
                    : "Defeat in both fights";
            }
        }
        else // WorstOf2
        {
            if (cmp < 0)
            {
                chosen = attempt2;
                reason = !attempt2.IsVictory
                    ? "Defeat on Fight 2 (Double or Nothing failed)"
                    : $"Kept Fight 2 ({attempt2.EndHpFinal} HP vs {attempt1.EndHpFinal} HP, ignoring potions)";
            }
            else if (cmp > 0)
            {
                chosen = attempt1;
                reason = $"Kept Fight 1 ({attempt1.EndHpFinal} HP vs {attempt2.EndHpFinal} HP, ignoring potions)";
            }
            else
            {
                chosen = attempt1;
                reason = $"Tied at {attempt1.EndHpFinal} HP (kept Fight 1)";
            }
        }

        int hpDiff = chosen.IsVictory && attempt1.IsVictory
            ? chosen.EndHpFinal - attempt1.EndHpFinal
            : 0;

        return new StatsFightResolution(
            Rule: rule,
            Attempt1: attempt1,
            Attempt2: attempt2,
            Chosen: chosen,
            ShouldEndRunInDefeat: !chosen.IsVictory,
            HpDifferenceFromAttempt1: hpDiff,
            ReasonSummary: reason);
    }

    public static StatsModeRunRecord ApplyResolution(StatsModeRunRecord record, StatsFightResolution resolution)
    {
        bool keptFirst = ReferenceEquals(resolution.Chosen, resolution.Attempt1);
        int deathsSaved = record.DeathsSaved + (resolution.Rule == StatsFightRule.BestOf2 &&
            !resolution.Attempt1.IsVictory && resolution.Chosen.IsVictory ? 1 : 0);
        int deathsCaused = record.DeathsCaused + (resolution.Rule == StatsFightRule.WorstOf2 &&
            resolution.Attempt1.IsVictory && !resolution.Chosen.IsVictory ? 1 : 0);
        return record with
        {
            FightsResolved = record.FightsResolved + 1,
            KeptAttempt1 = record.KeptAttempt1 + (keptFirst ? 1 : 0),
            KeptAttempt2 = record.KeptAttempt2 + (keptFirst ? 0 : 1),
            NetHpDeltaFromRule = record.NetHpDeltaFromRule + resolution.HpDifferenceFromAttempt1,
            DeathsSaved = deathsSaved,
            DeathsCaused = deathsCaused,
        };
    }

    public static DoubleOrNothingSummary SummarizeDoubleOrNothing(IEnumerable<SandboxRunSummary> practiceHistory)
    {
        var fresh = TrialObservation.Classify(practiceHistory)
            .Where(x => x.Status == TrialStatus.Scored && !x.Trial.IsReal)
            .Select(x => x.Trial)
            .ToList();

        int wins = fresh.Count(t => t.IsWin);
        int streak = 0;
        for (int i = fresh.Count - 1; i >= 0; i--)
        {
            if (fresh[i].IsWin) streak++;
            else break;
        }
        return new DoubleOrNothingSummary(
            FreshWins: wins,
            FreshCompleted: fresh.Count,
            ConsecutiveFreshWins: streak,
            Cleared: streak >= 1);
    }

    public static string FormatSignedHp(int delta) =>
        delta > 0 ? "+" + delta.ToString(CultureInfo.InvariantCulture)
            : delta.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Persists per-run Stats Mode settings and tallies outside the game's save file
/// in user://trainmode_store/stats_mode_runs.json.
/// </summary>
internal sealed class StatsModeStore
{
    private const string FileName = "stats_mode_runs.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _filePath;
    private List<StatsModeRunRecord> _records = new();

    public string DirectoryPath => _directory;

    public StatsModeStore(string directoryPath)
    {
        _directory = directoryPath;
        _filePath = Path.Combine(directoryPath, FileName);
        Load();
    }

    public StatsModeRunRecord? Find(string seedGroupId, long runStartSeconds)
    {
        if (string.IsNullOrWhiteSpace(seedGroupId) || runStartSeconds <= 0)
            return null;
        lock (_gate)
        {
            return _records.LastOrDefault(r =>
                string.Equals(r.SeedGroupId, seedGroupId, StringComparison.Ordinal) &&
                r.RunStartSeconds == runStartSeconds);
        }
    }

    public bool IsModifiedRun(string seedGroupId, long runStartSeconds) =>
        Find(seedGroupId, runStartSeconds)?.Config.IsModified == true;

    public void Upsert(StatsModeRunRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.SeedGroupId) || record.RunStartSeconds <= 0)
            return;
        lock (_gate)
        {
            int idx = _records.FindIndex(r =>
                string.Equals(r.SeedGroupId, record.SeedGroupId, StringComparison.Ordinal) &&
                r.RunStartSeconds == record.RunStartSeconds);
            if (idx >= 0)
                _records[idx] = record;
            else
                _records.Add(record);
            SaveLocked();
        }
    }

    private void Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
            {
                _records = new List<StatsModeRunRecord>();
                return;
            }
            string json = File.ReadAllText(_filePath);
            _records = JsonSerializer.Deserialize<List<StatsModeRunRecord>>(json, JsonOptions)
                ?? new List<StatsModeRunRecord>();
        }
    }

    private void SaveLocked()
    {
        Directory.CreateDirectory(_directory);
        string tmp = _filePath + ".tmp";
        string json = JsonSerializer.Serialize(_records, JsonOptions);
        File.WriteAllText(tmp, json);
        File.Move(tmp, _filePath, overwrite: true);
    }
}

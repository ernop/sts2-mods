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

internal enum StatsEncounterScope
{
    AllFights = 0,
    ElitesAndBosses = 1,
    BossesOnly = 2,
}

internal enum DoubleOrNothingResult
{
    Unplayed = 0,
    Won = 1,
    Lost = 2,
}

internal sealed record StatsModeRunConfig(
    StatsFightRule FightRule = StatsFightRule.Standard,
    decimal EnemyHpMultiplier = 1m,
    StatsEncounterScope PairScope = StatsEncounterScope.AllFights,
    StatsEncounterScope WeightScope = StatsEncounterScope.AllFights)
{
    public static readonly StatsModeRunConfig Default = new(StatsFightRule.Standard, 1m);

    public bool UsesDoubleFight => FightRule is StatsFightRule.BestOf2 or StatsFightRule.WorstOf2;
    public bool IsModified => UsesDoubleFight || EnemyHpMultiplier > 1m;

    public bool AppliesDoubleFight(bool isElite, bool isBoss) =>
        UsesDoubleFight && ScopeMatches(PairScope, isElite, isBoss);

    public decimal EffectiveHpMultiplier(bool isElite, bool isBoss) =>
        EnemyHpMultiplier > 1m && ScopeMatches(WeightScope, isElite, isBoss)
            ? EnemyHpMultiplier
            : 1m;

    public static bool ScopeMatches(StatsEncounterScope scope, bool isElite, bool isBoss) => scope switch
    {
        StatsEncounterScope.AllFights => true,
        StatsEncounterScope.ElitesAndBosses => isElite || isBoss,
        StatsEncounterScope.BossesOnly => isBoss,
        _ => true,
    };

    public string FormatBadgeText()
    {
        var parts = new List<string>();
        if (FightRule == StatsFightRule.BestOf2)
            parts.Add("Easy · Best of 2" + FormatScopeSuffix(PairScope));
        else if (FightRule == StatsFightRule.WorstOf2)
            parts.Add("Hard · Worst of 2" + FormatScopeSuffix(PairScope));
        if (EnemyHpMultiplier > 1m)
            parts.Add(SpecialFightLogic.FormatMultiplierOptionLabel(EnemyHpMultiplier) + FormatScopeSuffix(WeightScope));
        return parts.Count == 0 ? "Stats Mode: Off" : "Stats · " + string.Join(" · ", parts);
    }

    private static string FormatScopeSuffix(StatsEncounterScope scope) => scope switch
    {
        StatsEncounterScope.ElitesAndBosses => " (Elites+)",
        StatsEncounterScope.BossesOnly => " (Bosses)",
        _ => "",
    };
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
    SandboxRunSummary? Summary = null)
{
    public bool IsVictory => Outcome == SandboxOutcome.Victory;
    public bool IsTerminalCombatOutcome => Outcome is SandboxOutcome.Victory or SandboxOutcome.Defeat;
}

internal sealed record StatsFightResolution(
    StatsFightRule Rule,
    StatsAttemptOutcome Attempt1,
    StatsAttemptOutcome Attempt2,
    StatsAttemptOutcome Chosen,
    bool ShouldEndRunInDefeat,
    int HpDifferenceFromAttempt1,
    bool IsDoubleVictory,
    string ReasonSummary);

internal sealed record StatsPendingCombatRecord(
    string CombatKey,
    string FreshSeed1,
    string FreshSeed2,
    StatsAttemptOutcome? Attempt1 = null,
    StatsAttemptOutcome? Attempt2 = null);

internal sealed record DoubleOrNothingSummary(
    DoubleOrNothingResult InitialResult,
    int FreshWins,
    int FreshCompleted,
    int CurrentStreak,
    int BestStreak)
{
    public string FormatHeader() => InitialResult switch
    {
        DoubleOrNothingResult.Unplayed => "Double or Nothing · Unplayed",
        DoubleOrNothingResult.Won => "Double or Nothing · Won (original win confirmed on a fresh seed)",
        DoubleOrNothingResult.Lost => "Double or Nothing · Lost (first fresh-seed attempt ended in defeat)",
        _ => "Double or Nothing",
    };

    public string FormatRecord()
    {
        if (FreshCompleted == 0)
            return "No post-victory fresh-seed attempts recorded for this multiplier.";
        int pct = (int)Math.Round(100.0 * FreshWins / FreshCompleted, MidpointRounding.AwayFromZero);
        return $"Fresh seeds: {FreshWins}/{FreshCompleted} wins ({pct}%) · Current streak: {CurrentStreak} · Best streak: {BestStreak}";
    }
}

internal sealed record StatsModeRunRecord(
    string SeedGroupId,
    long RunStartSeconds,
    StatsFightRule FightRule,
    decimal EnemyHpMultiplier,
    StatsEncounterScope PairScope = StatsEncounterScope.AllFights,
    StatsEncounterScope WeightScope = StatsEncounterScope.AllFights,
    int FightsResolved = 0,
    int KeptAttempt1 = 0,
    int KeptAttempt2 = 0,
    int DoubleVictories = 0,
    int NetHpDeltaAcrossDoubleVictories = 0,
    int DeathsSaved = 0,
    int DeathsCaused = 0,
    string? LastResolvedCombatKey = null,
    StatsPendingCombatRecord? PendingCombat = null)
{
    [JsonIgnore]
    public StatsModeRunConfig Config => new(FightRule, EnemyHpMultiplier, PairScope, WeightScope);
}

/// <summary>
/// Pure deterministic rules for Stats Mode (Easy: Best of 2, Hard: Worst of 2,
/// independent encounter scopes, always-on enemy HP weight) and post-victory
/// Double or Nothing qualification.
/// Outcomes are judged strictly by survival and ending HP, ignoring potions.
/// </summary>
internal static class StatsModeLogic
{
    public static string FormatRuleName(StatsFightRule rule) => rule switch
    {
        StatsFightRule.Standard => "Standard (1 fight)",
        StatsFightRule.BestOf2 => "Easy · Best of 2",
        StatsFightRule.WorstOf2 => "Hard · Worst of 2",
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "Unknown Stats Mode rule."),
    };

    public static string FormatScopeName(StatsEncounterScope scope) => scope switch
    {
        StatsEncounterScope.AllFights => "All fights",
        StatsEncounterScope.ElitesAndBosses => "Elites & bosses",
        StatsEncounterScope.BossesOnly => "Bosses only",
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown encounter scope."),
    };

    public static string FormatRuleDescription(StatsFightRule rule) => rule switch
    {
        StatsFightRule.Standard =>
            "Single-seed combat with optional always-on enemy HP weight.",
        StatsFightRule.BestOf2 =>
            "Each covered encounter has two fights from identical starting conditions on two distinct fresh seeds. The higher ending HP is kept; ties keep Fight 1. Surviving either fight continues the run.",
        StatsFightRule.WorstOf2 =>
            "Each covered encounter has two fights from identical starting conditions on two distinct fresh seeds. Both victories are required, and the lower ending HP is kept; ties keep Fight 1.",
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "Unknown Stats Mode rule."),
    };

    public static bool NeedsSecondFight(StatsFightRule rule, SandboxOutcome attempt1Outcome) => rule switch
    {
        StatsFightRule.Standard => false,
        StatsFightRule.BestOf2 => attempt1Outcome is SandboxOutcome.Victory or SandboxOutcome.Defeat,
        // Hard mode also plays both fights so a Fight 1 defeat still yields an independent fresh-seed observation.
        StatsFightRule.WorstOf2 => attempt1Outcome is SandboxOutcome.Victory or SandboxOutcome.Defeat,
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "Unknown Stats Mode rule."),
    };

    /// <summary>
    /// Compares two terminal combat outcomes strictly by survival then ending HP, ignoring potions.
    /// Returns &gt; 0 if <paramref name="a"/> is better than <paramref name="b"/>,
    /// &lt; 0 if worse, and 0 if tied.
    /// </summary>
    public static int CompareOutcomes(StatsAttemptOutcome a, StatsAttemptOutcome b)
    {
        if (!a.IsTerminalCombatOutcome)
            throw new ArgumentException($"Attempt {a.AttemptNumber} outcome {a.Outcome} is not a completed combat.", nameof(a));
        if (!b.IsTerminalCombatOutcome)
            throw new ArgumentException($"Attempt {b.AttemptNumber} outcome {b.Outcome} is not a completed combat.", nameof(b));

        if (a.IsVictory != b.IsVictory)
            return a.IsVictory ? 1 : -1;
        if (!a.IsVictory)
            return 0;
        return a.EndHpFinal.CompareTo(b.EndHpFinal);
    }

    public static StatsFightResolution ResolvePair(
        StatsFightRule rule,
        StatsAttemptOutcome attempt1,
        StatsAttemptOutcome attempt2)
    {
        if (rule == StatsFightRule.Standard)
            throw new InvalidOperationException("Standard mode does not resolve paired fights.");
        if (!attempt1.IsTerminalCombatOutcome)
            throw new InvalidOperationException($"Fight 1 outcome ({attempt1.Outcome}) cannot be resolved.");
        if (!attempt2.IsTerminalCombatOutcome)
            throw new InvalidOperationException($"Fight 2 outcome ({attempt2.Outcome}) cannot be resolved.");
        if (attempt1.IsVictory && string.IsNullOrWhiteSpace(attempt1.PostCombatSaveJson))
            throw new InvalidOperationException("Fight 1 victory is missing its post-combat save snapshot.");
        if (attempt2.IsVictory && string.IsNullOrWhiteSpace(attempt2.PostCombatSaveJson))
            throw new InvalidOperationException("Fight 2 victory is missing its post-combat save snapshot.");

        int cmp = CompareOutcomes(attempt2, attempt1);
        StatsAttemptOutcome chosen;
        string reason;

        if (rule == StatsFightRule.BestOf2)
        {
            if (cmp > 0)
            {
                chosen = attempt2;
                reason = !attempt1.IsVictory
                    ? $"Fight 2 kept (Victory at {attempt2.EndHpFinal} HP vs Defeat)"
                    : $"Fight 2 kept ({attempt2.EndHpFinal} HP vs {attempt1.EndHpFinal} HP)";
            }
            else if (cmp < 0)
            {
                chosen = attempt1;
                reason = !attempt2.IsVictory
                    ? $"Fight 1 kept (Victory at {attempt1.EndHpFinal} HP vs Defeat)"
                    : $"Fight 1 kept ({attempt1.EndHpFinal} HP vs {attempt2.EndHpFinal} HP)";
            }
            else
            {
                chosen = attempt1;
                reason = attempt1.IsVictory
                    ? $"Equal ending HP ({attempt1.EndHpFinal} HP) · Fight 1 kept"
                    : "Defeat in both fights";
            }
        }
        else // WorstOf2
        {
            if (cmp < 0)
            {
                chosen = attempt2;
                reason = !attempt2.IsVictory
                    ? $"Fight 2 ended in defeat (Fight 1 ended at {attempt1.EndHpFinal} HP)"
                    : $"Fight 2 kept ({attempt2.EndHpFinal} HP vs {attempt1.EndHpFinal} HP)";
            }
            else if (cmp > 0)
            {
                chosen = attempt1;
                reason = !attempt1.IsVictory
                    ? $"Fight 1 ended in defeat (Fight 2 won at {attempt2.EndHpFinal} HP)"
                    : $"Fight 1 kept ({attempt1.EndHpFinal} HP vs {attempt2.EndHpFinal} HP)";
            }
            else
            {
                chosen = attempt1;
                reason = attempt1.IsVictory
                    ? $"Equal ending HP ({attempt1.EndHpFinal} HP) · Fight 1 kept"
                    : "Defeat in both fights";
            }
        }

        bool doubleWin = attempt1.IsVictory && attempt2.IsVictory;
        int hpDiff = doubleWin ? chosen.EndHpFinal - attempt1.EndHpFinal : 0;

        return new StatsFightResolution(
            Rule: rule,
            Attempt1: attempt1,
            Attempt2: attempt2,
            Chosen: chosen,
            ShouldEndRunInDefeat: !chosen.IsVictory,
            HpDifferenceFromAttempt1: hpDiff,
            IsDoubleVictory: doubleWin,
            ReasonSummary: reason);
    }

    public static StatsModeRunRecord ApplyResolution(
        StatsModeRunRecord record,
        string combatKey,
        StatsFightResolution resolution)
    {
        // Idempotent guard: reloading or re-entering after commitment must never double-count.
        if (!string.IsNullOrEmpty(combatKey) &&
            string.Equals(record.LastResolvedCombatKey, combatKey, StringComparison.Ordinal))
        {
            return record with { PendingCombat = null };
        }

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
            DoubleVictories = record.DoubleVictories + (resolution.IsDoubleVictory ? 1 : 0),
            NetHpDeltaAcrossDoubleVictories = record.NetHpDeltaAcrossDoubleVictories + resolution.HpDifferenceFromAttempt1,
            DeathsSaved = deathsSaved,
            DeathsCaused = deathsCaused,
            LastResolvedCombatKey = combatKey,
            PendingCombat = null,
        };
    }

    /// <summary>
    /// Summarizes post-victory Double or Nothing attempts. Only completed post-fight
    /// fresh-seed refights matching the exact real encounter key (including HP multiplier)
    /// qualify; pre-fight staging trials and same-seed replays are excluded.
    /// </summary>
    public static DoubleOrNothingSummary SummarizeDoubleOrNothing(
        IEnumerable<SandboxRunSummary> practiceHistory,
        string expectedEncounterId)
    {
        var qualifying = TrialObservation.Classify(practiceHistory)
            .Where(x => x.Status == TrialStatus.Scored &&
                        !x.Trial.IsReal &&
                        x.Trial.SourceKind == TrialSourceKind.PostFightRefight &&
                        !x.Trial.IsReplay &&
                        string.Equals(x.Trial.EncounterId, expectedEncounterId, StringComparison.Ordinal))
            .Select(x => x.Trial)
            .ToList();

        if (qualifying.Count == 0)
            return new DoubleOrNothingSummary(DoubleOrNothingResult.Unplayed, 0, 0, 0, 0);

        DoubleOrNothingResult initial = qualifying[0].IsWin
            ? DoubleOrNothingResult.Won
            : DoubleOrNothingResult.Lost;

        int wins = 0;
        int currentStreak = 0;
        int bestStreak = 0;
        foreach (SandboxRunSummary trial in qualifying)
        {
            if (trial.IsWin)
            {
                wins++;
                currentStreak++;
                if (currentStreak > bestStreak)
                    bestStreak = currentStreak;
            }
            else
            {
                currentStreak = 0;
            }
        }

        return new DoubleOrNothingSummary(
            InitialResult: initial,
            FreshWins: wins,
            FreshCompleted: qualifying.Count,
            CurrentStreak: currentStreak,
            BestStreak: bestStreak);
    }

    public static string FormatSignedHp(int delta) =>
        delta > 0 ? "+" + delta.ToString(CultureInfo.InvariantCulture)
            : delta.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Persists per-run Stats Mode settings, tallies, and pending paired-combat state
/// outside the game's save file in user://trainmode_store/stats_mode_runs.json.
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

using System;
using System.Collections.Generic;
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
    string RemainingEnemiesSummary)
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
        IEnumerable<SandboxRunSummary> filtered = _history;
        if (candidateLabel != null)
            filtered = filtered.Where(s => s.CandidateLabel == candidateLabel);
        if (targetName != null)
            filtered = filtered.Where(s => s.TargetName == targetName);

        var items = filtered.ToList();
        if (items.Count == 0)
            return new AggregateStats(0, 0, 0, 0, 0.0, 0.0);

        int wins = items.Count(s => s.Outcome == SandboxOutcome.Victory || s.Outcome == SandboxOutcome.Completed);
        int defeats = items.Count(s => s.Outcome == SandboxOutcome.Defeat);
        int early = items.Count(s => s.Outcome == SandboxOutcome.EndedEarly);
        double avgHp = items.Average(s => s.NetHpDelta);
        double avgTurns = items.Average(s => s.TurnsTaken);
        return new AggregateStats(items.Count, wins, defeats, early, avgHp, avgTurns);
    }
}

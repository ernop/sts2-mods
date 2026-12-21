using System;
using System.Collections.Generic;
using System.Linq;

namespace TrainMode.Core;

// Selection is recorded before the simulator rolls a random opponent. A deliberate
// fight against one member of the pool is a different test, even on the same draw.
internal sealed record RewardTest(string OfferId, string TargetId, decimal EnemyHpMultiplier);
internal sealed record RewardPick(RewardTest Test, int Option);

internal enum TrialStatus { Scored, Stopped, Excluded, Replay, UnknownSeed }

internal readonly record struct TrialObservation(SandboxRunSummary Trial, TrialStatus Status)
{
    // Exposure precedes filtering. Even a discarded attempt reveals the draw.
    internal static IEnumerable<TrialObservation> Classify(IEnumerable<SandboxRunSummary> trials)
    {
        var seen = new HashSet<(bool Real, string Seed)>();
        foreach (var trial in trials.OrderBy(t => t.RecordedAtUtc, StringComparer.Ordinal))
        {
            string seed = AltSeedSession.CanonicalizeSeed(trial.AltSeed);
            bool repeated = seed.Length > 0 && !seen.Add((trial.IsReal, seed));
            var status = trial.IsCancelledEffective ? TrialStatus.Excluded :
                trial.Outcome == SandboxOutcome.EndedEarly ? TrialStatus.Stopped :
                seed.Length == 0 ? TrialStatus.UnknownSeed :
                trial.IsReplay || repeated ? TrialStatus.Replay : TrialStatus.Scored;
            yield return new(trial, status);
        }
    }
}

internal static class RewardEvidence
{
    // The caller supplies the current origin, gold, pre-choice HP and potion selection.
    // Untagged records remain inspectable in history. Labels cannot identify an offer.
    internal static Dictionary<int, OutcomeRangeStats> ByOption(
        IEnumerable<SandboxRunSummary> decision, RewardTest test) =>
        TrialObservation.Classify(decision)
            .Where(x => x.Trial.Reward?.Test == test && x.Trial.SourceKind == TrialSourceKind.WhatIfSim &&
                !x.Trial.IsCrossRun && !x.Trial.IsReal)
            .GroupBy(x => x.Trial.Reward!.Option)
            .ToDictionary(g => g.Key, g => AltSeedSession.Summarize(g.ToList()));

    internal static string Caption(OutcomeRangeStats? stats)
    {
        if (stats == null) return "Untested";
        if (stats.Trials == 0) return stats.Exclusions;
        string wins = $"{stats.Wins}/{stats.Trials} fresh wins";
        if (stats.Wins == 0) return wins;
        return $"{wins} · {TrialTableLogic.FormatSignedOneDecimal(stats.AvgNetHpDelta)} HP/win";
    }
}

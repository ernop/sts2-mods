using System;
using System.Collections.Generic;
using System.Linq;

namespace TrainMode.Core;

internal sealed record ActTargets(string Id, string Name, IReadOnlyList<EliteEntrySpec> Elites,
    IReadOnlyList<EliteEntrySpec> Bosses)
{
    internal IReadOnlyList<EliteEntrySpec> Hallways { get; init; } = Array.Empty<EliteEntrySpec>();
}

internal sealed record TargetSpec(string ActId, string Section, string Label, IReadOnlyList<string> Ids,
    IReadOnlyList<EncounterProbability>? Pool = null, double? Chance = null, bool Fantasy = false);

internal static class TargetCatalogBuilder
{
    internal static string DescribeRoll(IReadOnlyList<EncounterProbability> pool)
    {
        string low = PublicDistributionMath.FormatPercent(pool.Min(p => p.Probability));
        string high = PublicDistributionMath.FormatPercent(pool.Max(p => p.Probability));
        bool uniform = pool.All(p => p.Probability == pool[0].Probability);
        string odds = uniform ? $"{low} each" : low == high ? $"about {low} each" : $"{low}–{high} per fight";
        return $"{pool.Count} possible fights · {odds}";
    }

    internal static IEnumerable<TargetSpec> Build(ActTargets current, IEnumerable<ActTargets> others,
        IReadOnlyList<EncounterProbability> hallway, IReadOnlyList<EncounterProbability> elites,
        IReadOnlySet<string> fought, IReadOnlyList<EliteEntrySpec> bosses, bool finished)
    {
        IEnumerable<TargetSpec> Legal(string section, string kind, IEnumerable<EncounterProbability> pool)
        {
            var legal = pool.Where(p => p.Probability > 0).OrderByDescending(p => p.Probability)
                .ThenBy(p => p.Id, StringComparer.Ordinal).ToArray();
            if (legal.Length > 1)
                yield return new(current.Id, section, $"Random Legal {kind}", legal.Select(p => p.Id).ToArray(), legal);
            foreach (var p in legal)
                yield return new(current.Id, section, $"{(p.IsWeak ? "Weak" : kind)}: {p.DisplayName}",
                    new[] { p.Id }, Chance: p.Probability);
        }

        if (!finished)
        {
            foreach (var row in Legal("Likely Next Fights (Hallway)", "Hallway", hallway)) yield return row;
            foreach (var row in Legal("Act Elites", "Elite", elites)) yield return row;
        }
        foreach (var e in current.Elites)
        {
            if (!finished && elites.Any(p => p.Id == e.Id && p.Probability > 0)) continue;
            string status = fought.Contains(e.Id) ? " · already fought" : finished ? "" : " · practice only";
            yield return new(current.Id, "Act Elites", $"Elite: {e.DisplayName}{status}", new[] { e.Id });
        }
        if (!finished)
        {
            for (int i = 0; i < bosses.Count; i++)
                yield return new(current.Id, "Act Boss", $"{(i == 0 ? "Act Boss" : "2nd Boss")}: {bosses[i].DisplayName}",
                    new[] { bosses[i].Id });
        }
        else
        {
            foreach (var boss in current.Bosses)
                yield return new(current.Id, "Act Bosses", $"Boss: {boss.DisplayName}", new[] { boss.Id });
            foreach (var fight in current.Hallways)
                yield return new(current.Id, "Act Hallways", fight.DisplayName, new[] { fight.Id });
        }

        foreach (var act in others.Prepend(current))
        {
            bool here = current.Id == act.Id;
            if (!here)
                foreach (var e in act.Elites)
                    yield return new(act.Id, act.Name, $"Elite: {e.DisplayName}", new[] { e.Id }, Fantasy: true);
            foreach (var multi in SpecialFightLogic.BuildMultiEliteSpecs(act.Elites))
                yield return new(act.Id, act.Name, multi.Label, multi.EncounterIds, Fantasy: true);
            foreach (var boss in act.Bosses)
                if (!here || (!finished && !bosses.Any(b => b.Id == boss.Id)))
                    yield return new(act.Id, act.Name, $"Boss: {boss.DisplayName}", new[] { boss.Id }, Fantasy: true);
        }
    }
}

internal readonly record struct EndingStats(ulong PlayerId, int Hp, int MaxHp, int Gold)
{
    internal int StartingHp => Hp <= 0 ? MaxHp : Hp;

    internal static int LastActIndex(IEnumerable<int> floorCounts, int actCount)
    {
        int index = 0, last = 0;
        foreach (int floors in floorCounts)
        {
            if (floors > 0) last = index;
            index++;
        }
        if (last >= actCount)
            throw new InvalidOperationException("The run history has no act for the ending floor.");
        return last;
    }

    internal static EndingStats Select(IEnumerable<EndingStats> lastFloor, ulong playerId)
    {
        var stats = lastFloor.Single(p => p.PlayerId == playerId);
        if (stats.MaxHp <= 0 || stats.Hp > stats.MaxHp)
            throw new InvalidOperationException("The recorded ending HP is invalid.");
        return stats;
    }
}

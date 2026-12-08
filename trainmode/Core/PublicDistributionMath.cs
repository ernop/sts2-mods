using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TrainMode.Core;

internal sealed record EncounterSpec(
    string Id,
    string DisplayName,
    IReadOnlySet<string> Tags,
    bool IsWeak);

internal sealed record EncounterProbability(
    string Id,
    string DisplayName,
    double Probability,
    bool ExcludedByLastTag,
    bool IsWeak);

internal sealed record RoomTypeOdds(
    double Event,
    double Monster,
    double Shop,
    double Treasure,
    double Elite,
    IReadOnlySet<string> Blacklisted);

internal sealed record MultiHopEstimate(
    int Trials,
    int HopsMin,
    int HopsMax,
    RoomTypeOdds ExpectedRoomTypeOdds,
    IReadOnlyList<EncounterProbability> ExpectedMonsterDistribution,
    IReadOnlyList<EncounterProbability> ExpectedEliteDistribution,
    int MinHallwaysBefore,
    int MaxHallwaysBefore,
    int MinElitesBefore,
    int MaxElitesBefore);

internal sealed class MapPathStep
{
    public string NodeKey { get; init; } = "";
    public string MapPointType { get; init; } = ""; // Monster, Elite, Unknown, Shop, Treasure, RestSite, Boss, Ancient
}

/// <summary>
/// Pure ex-seed probability & grab-bag math matching STS2 ActModel.GenerateRooms,
/// UnknownMapPointOdds.Roll, and RunManager.BuildRoomTypeBlacklist without touching
/// any unobserved run RNG or pre-shuffled room queues.
/// </summary>
internal static class PublicDistributionMath
{
    public const float BaseMonsterOdds = 0.1f;
    public const float BaseEliteOdds = -1f;
    public const float BaseTreasureOdds = 0.02f;
    public const float BaseShopOdds = 0.03f;

    /// <summary>
    /// Formats a probability in [0, 1] as a clean percentage (e.g. "25%", "33.3%", "0%").
    /// Avoids C# custom format string traps such as ":0.1" (where "1" is a literal character).
    /// </summary>
    public static string FormatPercent(double probability)
    {
        double pct = Math.Clamp(probability, 0.0, 1.0) * 100.0;
        double rounded1 = Math.Round(pct, 1, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded1 - Math.Round(rounded1)) < 0.05)
            return Math.Round(rounded1).ToString("0", CultureInfo.InvariantCulture) + "%";
        return rounded1.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }

    public static IReadOnlyList<EncounterProbability> ComputeGrabBagNextDistribution(
        IReadOnlyList<EncounterSpec> pool,
        IReadOnlyList<string> historyIdsInPool,
        string? lastEncounterId,
        IReadOnlySet<string>? lastEncounterTags)
    {
        if (pool.Count == 0)
            return Array.Empty<EncounterProbability>();

        int k = historyIdsInPool.Count % pool.Count;
        var seenInCurrentBag = new HashSet<string>(StringComparer.Ordinal);
        for (int i = historyIdsInPool.Count - k; i < historyIdsInPool.Count; i++)
            seenInCurrentBag.Add(historyIdsInPool[i]);

        var remainingBag = new List<EncounterSpec>(pool.Count - k);
        foreach (EncounterSpec spec in pool)
        {
            if (!seenInCurrentBag.Contains(spec.Id))
                remainingBag.Add(spec);
        }
        if (remainingBag.Count == 0)
            remainingBag.AddRange(pool);

        var eligible = new List<EncounterSpec>(remainingBag.Count);
        var excludedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (EncounterSpec spec in remainingBag)
        {
            bool matchesLast = lastEncounterId != null && spec.Id == lastEncounterId;
            bool sharesTag = lastEncounterTags != null && spec.Tags.Overlaps(lastEncounterTags);
            if (matchesLast || sharesTag)
                excludedIds.Add(spec.Id);
            else
                eligible.Add(spec);
        }

        // ActModel.AddWithoutRepeatingTags falls back to any remaining bag entry if all remaining entries are tag-excluded.
        bool fallbackUsed = eligible.Count == 0;
        int denom = fallbackUsed ? remainingBag.Count : eligible.Count;
        double p = 1.0 / denom;

        var result = new List<EncounterProbability>(remainingBag.Count);
        foreach (EncounterSpec spec in remainingBag)
        {
            bool excluded = !fallbackUsed && excludedIds.Contains(spec.Id);
            result.Add(new EncounterProbability(
                spec.Id,
                spec.DisplayName,
                excluded ? 0.0 : p,
                excluded,
                spec.IsWeak));
        }

        result.Sort((a, b) =>
        {
            int cmp = b.Probability.CompareTo(a.Probability);
            return cmp != 0 ? cmp : string.Compare(a.DisplayName, b.DisplayName, StringComparison.Ordinal);
        });
        return result;
    }

    public static RoomTypeOdds ComputeUnknownRoomTypeOdds(
        float monsterOdds,
        float eliteOdds,
        float treasureOdds,
        float shopOdds,
        IReadOnlySet<string> blacklist,
        bool isFirstRunEver,
        int priorUnknownCountInRun,
        IReadOnlySet<string>? allowedHookRoomTypes = null)
    {
        if (isFirstRunEver)
        {
            if (priorUnknownCountInRun < 2)
                return new RoomTypeOdds(1.0, 0.0, 0.0, 0.0, 0.0, blacklist);
            if (priorUnknownCountInRun == 2)
                return new RoomTypeOdds(0.0, 1.0, 0.0, 0.0, 0.0, blacklist);
        }

        bool IsAllowed(string rt) =>
            !blacklist.Contains(rt) && (allowedHookRoomTypes == null || allowedHookRoomTypes.Contains(rt));

        double pMonster = 0, pElite = 0, pTreasure = 0, pShop = 0, pEvent = 0;
        double cum = 0.0;

        void Accumulate(string rt, float val, ref double target)
        {
            if (!IsAllowed(rt) || val < 0f || cum >= 1.0)
                return;
            double next = Math.Min(1.0, cum + val);
            target = Math.Max(0.0, next - cum);
            cum = next;
        }

        // Dictionary insertion order in UnknownMapPointOdds._nonEventOdds: Monster, Elite, Treasure, Shop
        Accumulate("Monster", monsterOdds, ref pMonster);
        Accumulate("Elite", eliteOdds, ref pElite);
        Accumulate("Treasure", treasureOdds, ref pTreasure);
        Accumulate("Shop", shopOdds, ref pShop);

        double rem = Math.Max(0.0, 1.0 - cum);
        if (rem > 0.0)
        {
            if (IsAllowed("Event"))
            {
                pEvent = rem;
            }
            else
            {
                // Matches roomTypes.Order().First() fallback (RoomType enum order: Monster, Elite, Event, Shop, Treasure)
                string[] fallbackOrder = { "Monster", "Elite", "Event", "Shop", "Treasure" };
                foreach (string fb in fallbackOrder)
                {
                    if (!IsAllowed(fb)) continue;
                    switch (fb)
                    {
                        case "Monster": pMonster += rem; break;
                        case "Elite": pElite += rem; break;
                        case "Shop": pShop += rem; break;
                        case "Treasure": pTreasure += rem; break;
                    }
                    break;
                }
            }
        }

        return new RoomTypeOdds(pEvent, pMonster, pShop, pTreasure, pElite, blacklist);
    }

    public static MultiHopEstimate SimulateMultiHopDistribution(
        IReadOnlyList<IReadOnlyList<MapPathStep>> pathsToTargetExcludingTarget,
        MapPathStep targetNode,
        bool allTargetChildrenAreShop,
        IReadOnlyList<EncounterSpec> weakPool,
        IReadOnlyList<EncounterSpec> regularPool,
        int weakCountTarget,
        IReadOnlyList<EncounterSpec> elitePool,
        IReadOnlyList<string> priorMonsterHistoryIds,
        IReadOnlyList<string> priorEliteHistoryIds,
        string? initialLastMonsterId,
        IReadOnlySet<string>? initialLastMonsterTags,
        string? initialLastEliteId,
        IReadOnlySet<string>? initialLastEliteTags,
        string? previousVisitedRoomType,
        float startMonsterOdds,
        float startEliteOdds,
        float startTreasureOdds,
        float startShopOdds,
        bool isFirstRunEver,
        int priorUnknownCountInRun,
        IReadOnlySet<string>? allowedHookRoomTypes = null,
        int trials = 1200,
        ulong seed = 0x9E3779B97F4A7C15UL)
    {
        if (pathsToTargetExcludingTarget.Count == 0)
            pathsToTargetExcludingTarget = new[] { Array.Empty<MapPathStep>() };

        var monsterById = weakPool.Concat(regularPool)
            .GroupBy(e => e.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var eliteById = elitePool
            .GroupBy(e => e.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        double sumEvent = 0, sumMonster = 0, sumShop = 0, sumTreasure = 0, sumElite = 0;
        var monsterAccum = new Dictionary<string, double>(StringComparer.Ordinal);
        var eliteAccum = new Dictionary<string, double>(StringComparer.Ordinal);
        int minHops = int.MaxValue, maxHops = 0;
        int minHallwaysBefore = int.MaxValue, maxHallwaysBefore = 0;
        int minElitesBefore = int.MaxValue, maxElitesBefore = 0;

        ulong rng = seed == 0 ? 1UL : seed;
        double NextUnit()
        {
            // SplitMix64
            rng += 0x9E3779B97F4A7C15UL;
            ulong z = rng;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (z >> 11) * (1.0 / (1UL << 53));
        }

        for (int t = 0; t < trials; t++)
        {
            IReadOnlyList<MapPathStep> path = pathsToTargetExcludingTarget[t % pathsToTargetExcludingTarget.Count];
            int hops = path.Count + 1;
            if (hops < minHops) minHops = hops;
            if (hops > maxHops) maxHops = hops;

            var monsterHist = new List<string>(priorMonsterHistoryIds);
            var eliteHist = new List<string>(priorEliteHistoryIds);
            string? lastMonsterId = initialLastMonsterId;
            IReadOnlySet<string>? lastMonsterTags = initialLastMonsterTags;
            string? lastEliteId = initialLastEliteId;
            IReadOnlySet<string>? lastEliteTags = initialLastEliteTags;
            string? prevRoomType = previousVisitedRoomType;

            float mOdds = startMonsterOdds;
            float eOdds = startEliteOdds;
            float tOdds = startTreasureOdds;
            float sOdds = startShopOdds;
            int unknownCount = priorUnknownCountInRun;

            for (int stepIdx = 0; stepIdx < path.Count; stepIdx++)
            {
                MapPathStep step = path[stepIdx];
                string resolvedRoom = step.MapPointType;

                if (step.MapPointType == "Unknown")
                {
                    bool nextAllShop = stepIdx + 1 < path.Count && path[stepIdx + 1].MapPointType == "Shop";
                    var bl = new HashSet<string>(StringComparer.Ordinal);
                    if (prevRoomType == "Shop" || nextAllShop)
                        bl.Add("Shop");

                    RoomTypeOdds rto = ComputeUnknownRoomTypeOdds(
                        mOdds, eOdds, tOdds, sOdds, bl, isFirstRunEver, unknownCount, allowedHookRoomTypes);

                    double u = NextUnit();
                    if (u < rto.Monster) resolvedRoom = "Monster";
                    else if ((u -= rto.Monster) < rto.Elite) resolvedRoom = "Elite";
                    else if ((u -= rto.Elite) < rto.Treasure) resolvedRoom = "Treasure";
                    else if ((u -= rto.Treasure) < rto.Shop) resolvedRoom = "Shop";
                    else resolvedRoom = "Event";

                    unknownCount++;

                    if (resolvedRoom == "Monster") mOdds = BaseMonsterOdds;
                    else if (!bl.Contains("Monster") && (allowedHookRoomTypes == null || allowedHookRoomTypes.Contains("Monster")))
                        mOdds += BaseMonsterOdds;

                    if (resolvedRoom == "Treasure") tOdds = BaseTreasureOdds;
                    else if (!bl.Contains("Treasure") && (allowedHookRoomTypes == null || allowedHookRoomTypes.Contains("Treasure")))
                        tOdds += BaseTreasureOdds;

                    if (resolvedRoom == "Shop") sOdds = BaseShopOdds;
                    else if (!bl.Contains("Shop") && (allowedHookRoomTypes == null || allowedHookRoomTypes.Contains("Shop")))
                        sOdds += BaseShopOdds;
                }

                if (resolvedRoom == "Monster")
                {
                    int priorWeak = Math.Min(monsterHist.Count, weakCountTarget);
                    bool inWeak = monsterHist.Count < weakCountTarget;
                    IReadOnlyList<EncounterSpec> activePool = inWeak ? weakPool : regularPool;
                    List<string> poolHist = inWeak
                        ? monsterHist
                        : monsterHist.Skip(weakCountTarget).ToList();
                    var dist = ComputeGrabBagNextDistribution(activePool, poolHist, lastMonsterId, lastMonsterTags);
                    EncounterSpec? picked = SampleFromDistribution(dist, monsterById, NextUnit());
                    if (picked != null)
                    {
                        monsterHist.Add(picked.Id);
                        lastMonsterId = picked.Id;
                        lastMonsterTags = picked.Tags;
                    }
                }
                else if (resolvedRoom == "Elite")
                {
                    var dist = ComputeGrabBagNextDistribution(elitePool, eliteHist, lastEliteId, lastEliteTags);
                    EncounterSpec? picked = SampleFromDistribution(dist, eliteById, NextUnit());
                    if (picked != null)
                    {
                        eliteHist.Add(picked.Id);
                        lastEliteId = picked.Id;
                        lastEliteTags = picked.Tags;
                    }
                }

                prevRoomType = resolvedRoom;
            }

            if (monsterHist.Count < minHallwaysBefore) minHallwaysBefore = monsterHist.Count;
            if (monsterHist.Count > maxHallwaysBefore) maxHallwaysBefore = monsterHist.Count;
            if (eliteHist.Count < minElitesBefore) minElitesBefore = eliteHist.Count;
            if (eliteHist.Count > maxElitesBefore) maxElitesBefore = eliteHist.Count;

            // Evaluate target node distribution under this simulated arrival state
            if (targetNode.MapPointType == "Unknown")
            {
                var bl = new HashSet<string>(StringComparer.Ordinal);
                if (prevRoomType == "Shop" || allTargetChildrenAreShop)
                    bl.Add("Shop");
                RoomTypeOdds rto = ComputeUnknownRoomTypeOdds(
                    mOdds, eOdds, tOdds, sOdds, bl, isFirstRunEver, unknownCount, allowedHookRoomTypes);

                sumEvent += rto.Event;
                sumMonster += rto.Monster;
                sumShop += rto.Shop;
                sumTreasure += rto.Treasure;
                sumElite += rto.Elite;

                if (rto.Monster > 0.0)
                {
                    bool inWeak = monsterHist.Count < weakCountTarget;
                    IReadOnlyList<EncounterSpec> activePool = inWeak ? weakPool : regularPool;
                    List<string> poolHist = inWeak ? monsterHist : monsterHist.Skip(weakCountTarget).ToList();
                    var mDist = ComputeGrabBagNextDistribution(activePool, poolHist, lastMonsterId, lastMonsterTags);
                    foreach (EncounterProbability ep in mDist)
                        monsterAccum[ep.Id] = monsterAccum.GetValueOrDefault(ep.Id) + rto.Monster * ep.Probability;
                }
                if (rto.Elite > 0.0)
                {
                    var eDist = ComputeGrabBagNextDistribution(elitePool, eliteHist, lastEliteId, lastEliteTags);
                    foreach (EncounterProbability ep in eDist)
                        eliteAccum[ep.Id] = eliteAccum.GetValueOrDefault(ep.Id) + rto.Elite * ep.Probability;
                }
            }
            else if (targetNode.MapPointType == "Monster")
            {
                sumMonster += 1.0;
                bool inWeak = monsterHist.Count < weakCountTarget;
                IReadOnlyList<EncounterSpec> activePool = inWeak ? weakPool : regularPool;
                List<string> poolHist = inWeak ? monsterHist : monsterHist.Skip(weakCountTarget).ToList();
                var mDist = ComputeGrabBagNextDistribution(activePool, poolHist, lastMonsterId, lastMonsterTags);
                foreach (EncounterProbability ep in mDist)
                    monsterAccum[ep.Id] = monsterAccum.GetValueOrDefault(ep.Id) + ep.Probability;
            }
            else if (targetNode.MapPointType == "Elite")
            {
                sumElite += 1.0;
                var eDist = ComputeGrabBagNextDistribution(elitePool, eliteHist, lastEliteId, lastEliteTags);
                foreach (EncounterProbability ep in eDist)
                    eliteAccum[ep.Id] = eliteAccum.GetValueOrDefault(ep.Id) + ep.Probability;
            }
            else if (targetNode.MapPointType == "Shop")
            {
                sumShop += 1.0;
            }
            else if (targetNode.MapPointType == "Treasure")
            {
                sumTreasure += 1.0;
            }
            else if (targetNode.MapPointType == "Ancient")
            {
                sumEvent += 1.0;
            }
        }

        double inv = 1.0 / trials;
        var emptyBlacklist = new HashSet<string>(StringComparer.Ordinal);
        var expectedRoomType = new RoomTypeOdds(
            sumEvent * inv, sumMonster * inv, sumShop * inv, sumTreasure * inv, sumElite * inv, emptyBlacklist);

        List<EncounterProbability> ToProbList(Dictionary<string, double> accum, Dictionary<string, EncounterSpec> lookup)
        {
            var list = new List<EncounterProbability>(accum.Count);
            foreach (var (id, total) in accum)
            {
                double p = total * inv;
                if (p <= 1e-6) continue;
                EncounterSpec spec = lookup[id];
                list.Add(new EncounterProbability(id, spec.DisplayName, p, ExcludedByLastTag: false, spec.IsWeak));
            }
            list.Sort((a, b) =>
            {
                int cmp = b.Probability.CompareTo(a.Probability);
                return cmp != 0 ? cmp : string.Compare(a.DisplayName, b.DisplayName, StringComparison.Ordinal);
            });
            return list;
        }

        return new MultiHopEstimate(
            trials,
            minHops == int.MaxValue ? 1 : minHops,
            maxHops,
            expectedRoomType,
            ToProbList(monsterAccum, monsterById),
            ToProbList(eliteAccum, eliteById),
            minHallwaysBefore == int.MaxValue ? 0 : minHallwaysBefore,
            maxHallwaysBefore,
            minElitesBefore == int.MaxValue ? 0 : minElitesBefore,
            maxElitesBefore);
    }

    private static EncounterSpec? SampleFromDistribution(
        IReadOnlyList<EncounterProbability> dist,
        Dictionary<string, EncounterSpec> byId,
        double u)
    {
        if (dist.Count == 0) return null;
        double cum = 0.0;
        foreach (EncounterProbability ep in dist)
        {
            if (ep.Probability <= 0.0) continue;
            cum += ep.Probability;
            if (u <= cum)
                return byId.GetValueOrDefault(ep.Id);
        }
        EncounterProbability? last = dist.LastOrDefault(e => e.Probability > 0.0);
        return last != null ? byId.GetValueOrDefault(last.Id) : null;
    }
}

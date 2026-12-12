using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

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

// A pool lives for one prediction. The next draw depends on the current bag
// and last encounter, not the order of every earlier draw in each trajectory.
internal sealed class PublicEncounterPool
{
    private readonly IReadOnlyList<EncounterSpec> _weak;
    private readonly IReadOnlyList<EncounterSpec> _regular;
    private readonly IReadOnlyList<string> _scriptedOrder;
    private readonly Dictionary<string, BigInteger> _bits;
    private readonly Dictionary<(int Count, BigInteger Seen, string? Last), IReadOnlyList<EncounterProbability>> _cache = new();
    public IReadOnlyDictionary<string, EncounterSpec> ById { get; }
    public IReadOnlyList<string> History { get; }
    public int WeakPoolTotal { get; }
    public int PoolIndex => History.Count;
    public bool IsWeakPool => PoolIndex < WeakPoolTotal;
    public IReadOnlyList<EncounterProbability> Distribution => Next(History);

    public PublicEncounterPool(IReadOnlyList<EncounterSpec> regular, IReadOnlyList<string> history,
        IReadOnlyList<string> scriptedOrder, IReadOnlyList<EncounterSpec>? weak = null, int weakPoolTotal = 0)
    {
        _regular = regular;
        _weak = weak ?? Array.Empty<EncounterSpec>();
        WeakPoolTotal = weakPoolTotal;
        _scriptedOrder = scriptedOrder;
        History = history;
        ById = _weak.Concat(_regular).ToDictionary(e => e.Id, StringComparer.Ordinal);
        _bits = ById.Keys.Select((id, index) => (id, bit: BigInteger.One << index))
            .ToDictionary(x => x.id, x => x.bit, StringComparer.Ordinal);
    }

    public IReadOnlyList<EncounterProbability> Next(IReadOnlyList<string> history)
    {
        bool weak = history.Count < WeakPoolTotal;
        var pool = weak ? _weak : _regular;
        if (pool.Count == 0) return Array.Empty<EncounterProbability>();
        int drawn = (history.Count - (weak ? 0 : WeakPoolTotal)) % pool.Count;
        string? last = history.Count > 0 ? history[^1] : null;
        BigInteger seen = 0;
        for (int i = history.Count - drawn; i < history.Count; i++)
            seen |= _bits.GetValueOrDefault(history[i]);
        var key = (history.Count, seen, last);
        if (_cache.TryGetValue(key, out var known)) return known;

        IReadOnlyList<EncounterProbability> result;
        if (history.Count < _scriptedOrder.Count)
        {
            var forced = ById[_scriptedOrder[history.Count]];
            result = new[] { new EncounterProbability(forced.Id, forced.DisplayName, 1, false, forced.IsWeak) };
        }
        else
        {
            var lastTags = last == null ? null : ById.GetValueOrDefault(last)?.Tags;
            var inBag = history.Skip(history.Count - drawn).ToArray();
            result = PublicDistributionMath.ComputeGrabBagNextDistribution(pool, inBag, last, lastTags);
        }
        _cache.Add(key, result);
        return result;
    }
}

internal readonly record struct PublicRoomState(
    float Monster, float Elite, float Treasure, float Shop,
    bool IsFirstRun, int PriorUnknownCount, bool AfterShop);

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
    public bool AllChildrenAreShop { get; init; }
    public string NodeKey { get; init; } = "";
    public string MapPointType { get; init; } = ""; // Monster, Elite, Unknown, Shop, Treasure, RestSite, Boss, Ancient
}

internal sealed record UnknownRollRules(
    float BaseElite,
    float MonsterIncrease,
    float EliteIncrease,
    float TreasureIncrease,
    float ShopIncrease,
    Func<int, bool, IReadOnlySet<string>> AllowedAt);

internal sealed record MapRouteSample(
    long TotalRoutes,
    IReadOnlyList<IReadOnlyList<MapPathStep>> Paths);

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

    // The game adds the offset to both thresholds before clipping either one.
    public static (double Rare, double Uncommon, double Common) CardRollOdds(
        float baseRare, float baseUncommon, float offset)
    {
        float threshold = baseRare + offset;
        double rare = Math.Clamp(threshold, 0f, 1f);
        double upToUncommon = Math.Clamp(threshold + baseUncommon, 0f, 1f);
        return (rare, upToUncommon - rare, 1.0 - upToUncommon);
    }

    // Count paths before sampling. A fixed stride can repeatedly choose the
    // same side of a fork, so use Floyd's uniform sample without replacement.
    public static MapRouteSample SampleRoutes<T>(
        IEnumerable<T> roots, Func<T, bool> isTarget, Func<T, IEnumerable<T>> children,
        Func<T, MapPathStep> describe, int budget) where T : notnull
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        var nodes = new Dictionary<T, (long Count, T[] Next, MapPathStep Step)>();
        long Count(T node)
        {
            if (nodes.TryGetValue(node, out var known)) return known.Count;
            bool reached = isTarget(node);
            T[] next = reached ? Array.Empty<T>() : children(node).Where(n => Count(n) > 0).ToArray();
            long count = reached ? 1 : next.Sum(n => nodes[n].Count);
            nodes.Add(node, (count, next, describe(node)));
            return count;
        }

        T[] starts = roots.Where(n => Count(n) > 0).ToArray();
        long total = starts.Sum(n => nodes[n].Count);
        int samples = (int)Math.Min(total, budget);
        var paths = new List<IReadOnlyList<MapPathStep>>(samples);
        var selected = new HashSet<long>();
        var localRandom = new Random(0x53545332);
        for (long i = total - samples; i < total; i++)
        {
            long rank = samples == total ? i : localRandom.NextInt64(i + 1);
            if (!selected.Add(rank))
            {
                rank = i;
                selected.Add(i);
            }
            T[] choices = starts;
            var path = new List<MapPathStep>();
            while (choices.Length > 0)
            {
                int idx = 0;
                while (rank >= nodes[choices[idx]].Count)
                {
                    rank -= nodes[choices[idx]].Count;
                    idx++;
                }
                var chosen = nodes[choices[idx]];
                choices = chosen.Next;
                if (choices.Length != 0) path.Add(chosen.Step);
            }
            paths.Add(path);
        }
        return new MapRouteSample(total, paths);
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
                // When Event is unavailable, the game assigns the remainder in RoomType enum order.
                string[] fallbackOrder = { "Monster", "Elite", "Treasure", "Shop" };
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
        PublicEncounterPool monsters,
        PublicEncounterPool elites,
        PublicRoomState start,
        UnknownRollRules rules,
        int trials,
        ulong seed)
    {
        int routeCount = pathsToTargetExcludingTarget.Count;
        if (routeCount == 0)
            throw new ArgumentException("No reachable route to the target.", nameof(pathsToTargetExcludingTarget));
        if (trials < routeCount)
            throw new ArgumentOutOfRangeException(nameof(trials), "Each sampled route needs at least one trial.");

        double sumEvent = 0, sumMonster = 0, sumShop = 0, sumTreasure = 0, sumElite = 0;
        var monsterAccum = new Dictionary<string, double>(StringComparer.Ordinal);
        var eliteAccum = new Dictionary<string, double>(StringComparer.Ordinal);
        int minHops = int.MaxValue, maxHops = 0;
        int minHallwaysBefore = int.MaxValue, maxHallwaysBefore = 0;
        int minElitesBefore = int.MaxValue, maxElitesBefore = 0;

        var noBlacklist = new HashSet<string>(StringComparer.Ordinal);
        var noShop = new HashSet<string>(StringComparer.Ordinal) { "Shop" };
        var monsterHist = new List<string>();
        var eliteHist = new List<string>();
        ulong rng = seed;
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
            int route = t % routeCount;
            IReadOnlyList<MapPathStep> path = pathsToTargetExcludingTarget[route];
            // Equal weight per route even when the trial count is not divisible by the route count.
            int routeTrials = trials / routeCount + (route < trials % routeCount ? 1 : 0);
            double weight = 1.0 / routeCount / routeTrials;
            int hops = path.Count + 1;
            minHops = Math.Min(minHops, hops);
            maxHops = Math.Max(maxHops, hops);

            monsterHist.Clear();
            monsterHist.AddRange(monsters.History);
            eliteHist.Clear();
            eliteHist.AddRange(elites.History);
            bool afterShop = start.AfterShop;

            float mOdds = start.Monster;
            float eOdds = start.Elite;
            float tOdds = start.Treasure;
            float sOdds = start.Shop;
            int priorUnknownsOnPath = 0;

            for (int stepIdx = 0; stepIdx < path.Count; stepIdx++)
            {
                MapPathStep step = path[stepIdx];
                string resolvedRoom = step.MapPointType;

                if (step.MapPointType == "Unknown")
                {
                    bool blockShop = afterShop || step.AllChildrenAreShop;
                    var bl = blockShop ? noShop : noBlacklist;
                    var allowed = rules.AllowedAt(priorUnknownsOnPath, blockShop);
                    RoomTypeOdds rto = ComputeUnknownRoomTypeOdds(
                        mOdds, eOdds, tOdds, sOdds, bl, start.IsFirstRun, start.PriorUnknownCount + priorUnknownsOnPath, allowed);

                    double u = NextUnit();
                    if (u < rto.Monster) resolvedRoom = "Monster";
                    else if ((u -= rto.Monster) < rto.Elite) resolvedRoom = "Elite";
                    else if ((u -= rto.Elite) < rto.Treasure) resolvedRoom = "Treasure";
                    else if ((u -= rto.Treasure) < rto.Shop) resolvedRoom = "Shop";
                    else resolvedRoom = "Event";

                    // UnknownMapPointOdds.Roll returns before updating pity for scripted rolls.
                    if (!start.IsFirstRun || start.PriorUnknownCount + priorUnknownsOnPath >= 3)
                    {
                        AdvanceOdds(ref mOdds, "Monster", resolvedRoom, BaseMonsterOdds,
                            rules.MonsterIncrease, allowed);
                        AdvanceOdds(ref eOdds, "Elite", resolvedRoom, rules.BaseElite,
                            rules.EliteIncrease, allowed);
                        AdvanceOdds(ref tOdds, "Treasure", resolvedRoom, BaseTreasureOdds,
                            rules.TreasureIncrease, allowed);
                        if (!blockShop)
                            AdvanceOdds(ref sOdds, "Shop", resolvedRoom, BaseShopOdds,
                                rules.ShopIncrease, allowed);
                    }
                    priorUnknownsOnPath++;
                }

                if (resolvedRoom is "Monster" or "Elite")
                {
                    bool elite = resolvedRoom == "Elite";
                    var history = elite ? eliteHist : monsterHist;
                    var dist = (elite ? elites : monsters).Next(history);
                    history.Add(SampleEncounterId(dist, NextUnit()));
                }

                afterShop = resolvedRoom == "Shop";
            }

            if (monsterHist.Count < minHallwaysBefore) minHallwaysBefore = monsterHist.Count;
            if (monsterHist.Count > maxHallwaysBefore) maxHallwaysBefore = monsterHist.Count;
            if (eliteHist.Count < minElitesBefore) minElitesBefore = eliteHist.Count;
            if (eliteHist.Count > maxElitesBefore) maxElitesBefore = eliteHist.Count;

            double pMonster = targetNode.MapPointType == "Monster" ? 1 : 0;
            double pElite = targetNode.MapPointType == "Elite" ? 1 : 0;
            if (targetNode.MapPointType == "Unknown")
            {
                bool blockShop = afterShop || targetNode.AllChildrenAreShop;
                var allowed = rules.AllowedAt(priorUnknownsOnPath, blockShop);
                RoomTypeOdds rto = ComputeUnknownRoomTypeOdds(
                    mOdds, eOdds, tOdds, sOdds, blockShop ? noShop : noBlacklist,
                    start.IsFirstRun, start.PriorUnknownCount + priorUnknownsOnPath, allowed);
                sumEvent += weight * rto.Event;
                sumShop += weight * rto.Shop;
                sumTreasure += weight * rto.Treasure;
                pMonster = rto.Monster;
                pElite = rto.Elite;
            }

            // Weight encounters by the chance of entering that kind of room on
            // this route, then condition on the room type across all routes.
            sumMonster += weight * pMonster;
            sumElite += weight * pElite;
            if (pMonster > 0)
                foreach (var ep in monsters.Next(monsterHist))
                    monsterAccum[ep.Id] = monsterAccum.GetValueOrDefault(ep.Id) + weight * pMonster * ep.Probability;
            if (pElite > 0)
                foreach (var ep in elites.Next(eliteHist))
                    eliteAccum[ep.Id] = eliteAccum.GetValueOrDefault(ep.Id) + weight * pElite * ep.Probability;
        }

        var expectedRoomType = new RoomTypeOdds(sumEvent, sumMonster, sumShop, sumTreasure, sumElite, noBlacklist);

        List<EncounterProbability> ToProbList(Dictionary<string, double> accum, IReadOnlyDictionary<string, EncounterSpec> lookup, double roomMass)
        {
            var list = new List<EncounterProbability>(accum.Count);
            foreach (var (id, total) in accum)
            {
                if (total <= 0) continue;
                double p = total / roomMass;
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
            minHops,
            maxHops,
            expectedRoomType,
            ToProbList(monsterAccum, monsters.ById, sumMonster),
            ToProbList(eliteAccum, elites.ById, sumElite),
            minHallwaysBefore,
            maxHallwaysBefore,
            minElitesBefore,
            maxElitesBefore);
    }

    private static void AdvanceOdds(ref float odds, string type, string rolled, float reset,
        float increment, IReadOnlySet<string> allowed)
    {
        if (rolled == type) odds = reset;
        else if (allowed.Contains(type)) odds += increment;
    }

    private static string SampleEncounterId(IReadOnlyList<EncounterProbability> dist, double u)
    {
        double cumulative = 0;
        string? lastPositiveId = null;
        foreach (var ep in dist)
        {
            if (ep.Probability > 0)
                lastPositiveId = ep.Id;
            cumulative += ep.Probability;
            if (u < cumulative) return ep.Id;
        }
        if (lastPositiveId != null && cumulative >= 1.0 - 1e-9)
            return lastPositiveId;
        throw new InvalidOperationException($"Encounter probability mass exhausted at {cumulative}.");
    }
}

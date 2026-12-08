using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using TrainMode.Core;
using TrainMode.Guides;

namespace TrainMode.MapPredictor;

internal sealed record EncounterPreviewRow(
    string EncounterId,
    string PercentLabel,
    string DisplayName,
    string? SecondaryLabel,
    bool ExcludedByLastTag,
    IReadOnlyList<MonsterModel> PreviewMonsters);

internal sealed record EncounterPreviewSection(
    string Header,
    IReadOnlyList<EncounterPreviewRow> Rows,
    int OverflowCount);

internal sealed record MapPredictionResult(
    MapCoord Coord,
    int PredictedRunFloor,
    MapPointType PointType,
    bool IsVisited,
    bool ReachableFromCurrent,
    int MinHops,
    int MaxHops,
    string Headline,
    RoomTypeOdds? UnknownRoomOdds,
    IReadOnlyList<EncounterProbability> MonsterDistribution,
    IReadOnlyList<EncounterProbability> EliteDistribution,
    IReadOnlyList<string> EligibleEventNames,
    string FormattedText,
    string SummaryText,
    IReadOnlyList<EncounterPreviewSection> EncounterSections);

/// <summary>
/// Computes ex-seed probability distributions for any map node using ONLY canonical Act pools,
/// MapPointHistory, VisitedEventIds, UnknownMapPointOdds, Hooks, and map DAG topology.
/// NEVER reads ActModel._rooms pre-shuffled queues or RunRngSet.
/// </summary>
internal static class MapNodePredictor
{
    private const int MaxEnumeratedPaths = 128;

    internal static MapPredictionResult Predict(RunState state, MapPoint targetPoint)
    {
        int floorOffset = 0;
        for (int i = 0; i < state.CurrentActIndex && i < state.MapPointHistory.Count; i++)
            floorOffset += state.MapPointHistory[i].Count;
        int predictedFloor = floorOffset + targetPoint.coord.row + 1;

        MapPointHistoryEntry? visitedEntry =
            state.GetHistoryEntryFor(new MapLocation(targetPoint.coord, state.CurrentActIndex));
        if (visitedEntry != null)
            return BuildVisitedPrediction(state, targetPoint, predictedFloor, visitedEntry);

        // Build reachable paths from CurrentMapPoint (excluding origin, excluding targetPoint).
        bool reachableFromCurrent;
        List<IReadOnlyList<MapPathStep>> paths = EnumeratePaths(state, targetPoint, out reachableFromCurrent);
        int minHops = paths.Count > 0 ? paths.Min(p => p.Count + 1) : 1;
        int maxHops = paths.Count > 0 ? paths.Max(p => p.Count + 1) : 1;
        bool isImmediateNext = reachableFromCurrent && minHops == 1 && maxHops == 1;

        var monsterState = PublicPoolReader.GetCurrentMonsterPoolState(state);
        var eliteState = PublicPoolReader.GetCurrentElitePoolState(state);
        var eligibleEvents = PublicPoolReader.GetEligibleEvents(state);
        var eventNames = eligibleEvents
            .Select(ev => GuideResolver.SafeLocText(ev.Title, ev.Id.Entry))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        IReadOnlySet<string> hookAllowedUnknown = PublicPoolReader.GetHookAllowedUnknownRoomTypes(state);
        bool allTargetChildrenShop = targetPoint.Children.Count > 0
            && targetPoint.Children.All(c => c.PointType == MapPointType.Shop);

        bool isFirstRunEver = state.UnlockState.NumberOfRuns == 0;
        int priorUnknownCount = state.MapPointHistory
            .SelectMany(act => act)
            .Count(entry => entry.MapPointType == MapPointType.Unknown);

        RoomTypeOdds? unknownOdds = null;
        IReadOnlyList<EncounterProbability> monsterDist = Array.Empty<EncounterProbability>();
        IReadOnlyList<EncounterProbability> eliteDist = Array.Empty<EncounterProbability>();
        int minHallwaysBefore = monsterState.PoolIndex;
        int maxHallwaysBefore = monsterState.PoolIndex;
        int minElitesBefore = eliteState.FoughtCount;
        int maxElitesBefore = eliteState.FoughtCount;

        if (isImmediateNext)
        {
            if (targetPoint.PointType == MapPointType.Unknown)
            {
                HashSet<string> bl = RunManager
                    .BuildRoomTypeBlacklist(state.CurrentMapPointHistoryEntry, targetPoint.Children)
                    .Select(rt => rt.ToString())
                    .ToHashSet(StringComparer.Ordinal);
                UnknownMapPointOdds uo = state.Odds.UnknownMapPoint;
                unknownOdds = PublicDistributionMath.ComputeUnknownRoomTypeOdds(
                    uo.MonsterOdds, uo.EliteOdds, uo.TreasureOdds, uo.ShopOdds,
                    bl, isFirstRunEver, priorUnknownCount, hookAllowedUnknown);

                if (unknownOdds.Monster > 0.0)
                    monsterDist = monsterState.Distribution;
                if (unknownOdds.Elite > 0.0)
                    eliteDist = eliteState.Distribution;
            }
            else if (targetPoint.PointType == MapPointType.Monster)
            {
                monsterDist = monsterState.Distribution;
            }
            else if (targetPoint.PointType == MapPointType.Elite)
            {
                eliteDist = eliteState.Distribution;
            }
        }
        else if (targetPoint.PointType is MapPointType.Unknown or MapPointType.Monster or MapPointType.Elite)
        {
            UnknownMapPointOdds uo = state.Odds.UnknownMapPoint;
            string? prevRoomType = state.CurrentMapPointHistoryEntry?.Rooms.FirstOrDefault()?.RoomType.ToString();
            ulong detSeed = unchecked((ulong)(
                ((uint)(targetPoint.coord.row + 7) * 73856093U)
                ^ ((uint)(targetPoint.coord.col + 13) * 19349663U)
                ^ ((uint)(state.TotalFloor + 1) * 83492791U)
                ^ ((uint)(state.CurrentActIndex + 3) * 2654435761U)));

            MultiHopEstimate est = PublicDistributionMath.SimulateMultiHopDistribution(
                paths,
                ToPathStep(targetPoint),
                allTargetChildrenShop,
                monsterState.WeakPool,
                monsterState.RegularPool,
                monsterState.WeakPoolTotal,
                eliteState.ElitePool,
                monsterState.PriorMonsterHistoryIds,
                eliteState.PriorEliteHistoryIds,
                monsterState.LastMonsterId,
                monsterState.LastMonsterTags,
                eliteState.LastEliteId,
                eliteState.LastEliteTags,
                prevRoomType,
                uo.MonsterOdds,
                uo.EliteOdds,
                uo.TreasureOdds,
                uo.ShopOdds,
                isFirstRunEver,
                priorUnknownCount,
                hookAllowedUnknown,
                trials: 1000,
                seed: detSeed);

            minHallwaysBefore = est.MinHallwaysBefore;
            maxHallwaysBefore = est.MaxHallwaysBefore;
            minElitesBefore = est.MinElitesBefore;
            maxElitesBefore = est.MaxElitesBefore;

            if (targetPoint.PointType == MapPointType.Unknown)
            {
                unknownOdds = NormalizeRoomTypeOdds(est.ExpectedRoomTypeOdds);
                if (unknownOdds.Monster > 0.0)
                    monsterDist = NormalizeDistribution(est.ExpectedMonsterDistribution);
                if (unknownOdds.Elite > 0.0)
                    eliteDist = NormalizeDistribution(est.ExpectedEliteDistribution);
            }
            else if (targetPoint.PointType == MapPointType.Monster)
            {
                monsterDist = NormalizeDistribution(est.ExpectedMonsterDistribution);
            }
            else if (targetPoint.PointType == MapPointType.Elite)
            {
                eliteDist = NormalizeDistribution(est.ExpectedEliteDistribution);
            }
        }

        string headline = FormatHeadline(targetPoint.PointType, predictedFloor, reachableFromCurrent, minHops, maxHops, isImmediateNext);
        string text = FormatPredictionText(
            state,
            targetPoint,
            paths,
            isImmediateNext,
            unknownOdds,
            monsterState,
            eliteState,
            monsterDist,
            eliteDist,
            eventNames,
            minHallwaysBefore,
            maxHallwaysBefore,
            minElitesBefore,
            maxElitesBefore,
            out string summaryText,
            out IReadOnlyList<EncounterPreviewSection> encounterSections);

        return new MapPredictionResult(
            targetPoint.coord,
            predictedFloor,
            targetPoint.PointType,
            IsVisited: false,
            reachableFromCurrent,
            minHops,
            maxHops,
            headline,
            unknownOdds,
            monsterDist,
            eliteDist,
            eventNames,
            text,
            summaryText,
            encounterSections);
    }

    private static MapPredictionResult BuildVisitedPrediction(
        RunState state,
        MapPoint targetPoint,
        int floor,
        MapPointHistoryEntry entry)
    {
        var sb = new StringBuilder();
        string hopTag = state.CurrentMapCoord == targetPoint.coord ? "Current Floor" : "Visited";
        string headline = $"Floor {floor} — {targetPoint.PointType} ({hopTag})";
        if (entry.Rooms.Count == 0)
        {
            sb.AppendLine("Visited node (no recorded room entry).");
        }
        else
        {
            foreach (MapPointRoomHistoryEntry r in entry.Rooms)
            {
                string modelName = r.ModelId != null ? r.ModelId.Entry : r.RoomType.ToString();
                sb.AppendLine($"Resolved ({r.RoomType}): {modelName}");
            }
        }

        string visitedText = sb.ToString().TrimEnd();
        return new MapPredictionResult(
            targetPoint.coord,
            floor,
            targetPoint.PointType,
            IsVisited: true,
            ReachableFromCurrent: state.CurrentMapCoord == targetPoint.coord,
            MinHops: 0,
            MaxHops: 0,
            headline,
            UnknownRoomOdds: null,
            Array.Empty<EncounterProbability>(),
            Array.Empty<EncounterProbability>(),
            Array.Empty<string>(),
            visitedText,
            visitedText,
            Array.Empty<EncounterPreviewSection>());
    }

    private static List<IReadOnlyList<MapPathStep>> EnumeratePaths(
        RunState state,
        MapPoint targetPoint,
        out bool reachableFromCurrent)
    {
        ActMap map = state.Map;
        var roots = new List<MapPoint>();

        MapPoint? current = state.CurrentMapPoint;
        bool atActStart = current == null
            || current == map.StartingMapPoint
            || (state.CurrentActIndex < state.MapPointHistory.Count && state.MapPointHistory[state.CurrentActIndex].Count == 0);

        if (atActStart)
        {
            if (map.StartingMapPoint != null && map.StartingMapPoint.Children.Count > 0)
                roots.AddRange(map.StartingMapPoint.Children);
            else
                roots.AddRange(map.startMapPoints);
            reachableFromCurrent = roots.Contains(targetPoint) || CanReachAny(roots, targetPoint);
            return EnumerateFromRoots(roots, targetPoint, excludeRoots: false);
        }

        roots.AddRange(current!.Children);
        reachableFromCurrent = CanReachAny(roots, targetPoint);
        if (reachableFromCurrent)
            return EnumerateFromRoots(roots, targetPoint, excludeRoots: false);

        // Target is on another branch unreachable from CurrentMapPoint: compute baseline paths from startMapPoints.
        var fallbackRoots = map.StartingMapPoint != null && map.StartingMapPoint.Children.Count > 0
            ? map.StartingMapPoint.Children.ToList()
            : map.startMapPoints.ToList();
        return EnumerateFromRoots(fallbackRoots, targetPoint, excludeRoots: false);
    }

    private static bool CanReachAny(IEnumerable<MapPoint> roots, MapPoint target)
    {
        var seen = new HashSet<MapCoord>();
        var queue = new Queue<MapPoint>();
        foreach (MapPoint r in roots)
        {
            if (seen.Add(r.coord))
                queue.Enqueue(r);
        }
        while (queue.Count > 0)
        {
            MapPoint p = queue.Dequeue();
            if (p == target || p.coord == target.coord)
                return true;
            foreach (MapPoint ch in p.Children)
            {
                if (seen.Add(ch.coord))
                    queue.Enqueue(ch);
            }
        }
        return false;
    }

    private static List<IReadOnlyList<MapPathStep>> EnumerateFromRoots(
        IReadOnlyList<MapPoint> roots,
        MapPoint target,
        bool excludeRoots)
    {
        // Precompute backward reachability set from target so DFS never visits dead subgraphs.
        var canReach = new Dictionary<MapCoord, bool>();
        bool CheckReach(MapPoint p)
        {
            if (canReach.TryGetValue(p.coord, out bool ok))
                return ok;
            if (p == target || p.coord == target.coord)
                return canReach[p.coord] = true;
            bool childOk = false;
            foreach (MapPoint ch in p.Children)
            {
                if (CheckReach(ch))
                    childOk = true;
            }
            return canReach[p.coord] = childOk;
        }
        foreach (MapPoint r in roots)
            CheckReach(r);

        var results = new List<IReadOnlyList<MapPathStep>>();
        var stack = new List<MapPathStep>(16);

        void Dfs(MapPoint node)
        {
            if (results.Count >= MaxEnumeratedPaths)
                return;
            if (node == target || node.coord == target.coord)
            {
                results.Add(stack.ToArray());
                return;
            }

            stack.Add(ToPathStep(node));
            foreach (MapPoint ch in node.Children)
            {
                if (results.Count >= MaxEnumeratedPaths)
                    break;
                if (canReach.GetValueOrDefault(ch.coord))
                    Dfs(ch);
            }
            stack.RemoveAt(stack.Count - 1);
        }

        foreach (MapPoint r in roots)
        {
            if (results.Count >= MaxEnumeratedPaths)
                break;
            if (!canReach.GetValueOrDefault(r.coord))
                continue;
            if (r == target || r.coord == target.coord)
            {
                results.Add(Array.Empty<MapPathStep>());
                continue;
            }
            if (excludeRoots)
            {
                foreach (MapPoint ch in r.Children)
                {
                    if (canReach.GetValueOrDefault(ch.coord))
                        Dfs(ch);
                }
            }
            else
            {
                Dfs(r);
            }
        }

        return results;
    }

    private static MapPathStep ToPathStep(MapPoint pt) => new()
    {
        NodeKey = $"{pt.coord.col},{pt.coord.row}",
        MapPointType = pt.PointType.ToString(),
    };

    private static RoomTypeOdds NormalizeRoomTypeOdds(RoomTypeOdds odds)
    {
        double total = odds.Event + odds.Monster + odds.Shop + odds.Treasure + odds.Elite;
        if (total <= 0.0)
            return odds with { Event = 1.0 };
        if (Math.Abs(total - 1.0) < 1e-9)
            return odds;
        double inv = 1.0 / total;
        return new RoomTypeOdds(
            odds.Event * inv,
            odds.Monster * inv,
            odds.Shop * inv,
            odds.Treasure * inv,
            odds.Elite * inv,
            odds.Blacklisted);
    }

    private static IReadOnlyList<EncounterProbability> NormalizeDistribution(IReadOnlyList<EncounterProbability> dist)
    {
        if (dist.Count == 0)
            return dist;
        double total = dist.Sum(e => e.Probability);
        if (total <= 0.0 || Math.Abs(total - 1.0) < 1e-6)
            return dist;
        double inv = 1.0 / total;
        return dist
            .Select(e => e with { Probability = e.Probability * inv })
            .ToList();
    }

    private static string FormatHeadline(
        MapPointType type,
        int floor,
        bool reachable,
        int minHops,
        int maxHops,
        bool immediate)
    {
        string hopLabel = !reachable
            ? "Alternate branch (unreachable)"
            : immediate
                ? "Next step (Exact)"
                : (minHops == maxHops ? $"{minHops} hops ahead" : $"{minHops}-{maxHops} hops ahead");
        return $"Floor {floor} — {type}  [{hopLabel}]";
    }

    private static string FormatPredictionText(
        RunState state,
        MapPoint targetPoint,
        IReadOnlyList<IReadOnlyList<MapPathStep>> paths,
        bool immediate,
        RoomTypeOdds? unknownOdds,
        PublicMonsterPoolState monsterState,
        PublicElitePoolState eliteState,
        IReadOnlyList<EncounterProbability> monsterDist,
        IReadOnlyList<EncounterProbability> eliteDist,
        IReadOnlyList<string> eventNames,
        int minHallwaysBefore,
        int maxHallwaysBefore,
        int minElitesBefore,
        int maxElitesBefore,
        out string summaryText,
        out IReadOnlyList<EncounterPreviewSection> encounterSections)
    {
        var sb = new StringBuilder();
        var summarySb = new StringBuilder();
        var sections = new List<EncounterPreviewSection>();

        if (targetPoint.PointType == MapPointType.Unknown && unknownOdds != null)
        {
            sb.AppendLine("Room Type Distribution (ex-seed):");
            summarySb.AppendLine("Room Type Distribution (ex-seed):");
            AppendOddsLine(sb, "Event", unknownOdds.Event);
            AppendOddsLine(summarySb, "Event", unknownOdds.Event);
            AppendOddsLine(sb, "Monster (Hallway)", unknownOdds.Monster);
            AppendOddsLine(summarySb, "Monster (Hallway)", unknownOdds.Monster);
            AppendOddsLine(sb, "Shop", unknownOdds.Shop);
            AppendOddsLine(summarySb, "Shop", unknownOdds.Shop);
            AppendOddsLine(sb, "Treasure", unknownOdds.Treasure);
            AppendOddsLine(summarySb, "Treasure", unknownOdds.Treasure);
            AppendOddsLine(sb, "Elite", unknownOdds.Elite);
            AppendOddsLine(summarySb, "Elite", unknownOdds.Elite);

            if (unknownOdds.Blacklisted.Count > 0)
            {
                string blLine = $"  Excluded here: {string.Join(", ", unknownOdds.Blacklisted)}";
                sb.AppendLine(blLine);
                summarySb.AppendLine(blLine);
            }

            if (monsterDist.Count > 0 && unknownOdds.Monster > 0.001)
            {
                sb.AppendLine();
                string poolLabel = BuildHallwayPoolHeader(monsterState, minHallwaysBefore, maxHallwaysBefore, immediate);
                string header = $"If Monster ({poolLabel}):";
                sb.AppendLine(header);
                AppendTopEncounters(sb, monsterDist, marginalScale: unknownOdds.Monster, maxLines: 6);
                sections.Add(BuildEncounterSection(state.Act, header, monsterDist, marginalScale: unknownOdds.Monster, maxLines: 5));
            }

            if (eventNames.Count > 0 && unknownOdds.Event > 0.001)
            {
                sb.AppendLine();
                summarySb.AppendLine();
                string evHeader = $"Eligible Events ({eventNames.Count} remaining, ~{PublicDistributionMath.FormatPercent(1.0 / eventNames.Count)} each):";
                sb.AppendLine(evHeader);
                summarySb.AppendLine(evHeader);
                int showCount = Math.Min(6, eventNames.Count);
                string preview = string.Join(", ", eventNames.Take(showCount));
                if (eventNames.Count > showCount)
                    preview += $", +{eventNames.Count - showCount} more";
                sb.AppendLine($"  {preview}");
                summarySb.AppendLine($"  {preview}");
            }

            if (eliteDist.Count > 0 && unknownOdds.Elite > 0.001)
            {
                sb.AppendLine();
                sb.AppendLine("If Elite:");
                AppendTopEncounters(sb, eliteDist, marginalScale: unknownOdds.Elite, maxLines: 4);
                sections.Add(BuildEncounterSection(state.Act, "If Elite:", eliteDist, marginalScale: unknownOdds.Elite, maxLines: 4));
            }
        }
        else if (targetPoint.PointType == MapPointType.Monster)
        {
            string poolLabel = BuildHallwayPoolHeader(monsterState, minHallwaysBefore, maxHallwaysBefore, immediate);
            string header = $"Hallway Pool ({poolLabel}):";
            sb.AppendLine(header);
            AppendTopEncounters(sb, monsterDist, marginalScale: null, maxLines: 10);
            sections.Add(BuildEncounterSection(state.Act, header, monsterDist, marginalScale: null, maxLines: 10));
        }
        else if (targetPoint.PointType == MapPointType.Elite)
        {
            string eliteProgress = minElitesBefore == maxElitesBefore
                ? $"Prior Elites: {minElitesBefore}"
                : $"Prior Elites along paths: {minElitesBefore}-{maxElitesBefore}";
            string header = $"Elite Pool ({eliteProgress}):";
            sb.AppendLine(header);
            AppendTopEncounters(sb, eliteDist, marginalScale: null, maxLines: 6);
            sections.Add(BuildEncounterSection(state.Act, header, eliteDist, marginalScale: null, maxLines: 6));
        }
        else if (targetPoint.PointType == MapPointType.Boss)
        {
            bool isSecondBoss = state.Map.SecondBossMapPoint == targetPoint && state.Act.HasSecondBoss && state.Act.SecondBossEncounter != null;
            EncounterModel bossEnc = (isSecondBoss ? state.Act.SecondBossEncounter! : state.Act.BossEncounter).CanonicalInstance;
            string bossTitle = GuideResolver.SafeLocText(bossEnc.Title, bossEnc.Id.Entry);
            sb.AppendLine($"Act Boss (public map icon): {bossTitle}");
            CombatGuide guide = GuideResolver.BuildCombatGuide(bossEnc, state);
            var hpParts = new List<string>(guide.Monsters.Count);
            foreach (MonsterGuide mg in guide.Monsters)
            {
                string hpText = mg.MinHp == mg.MaxHp ? $"{mg.MinHp}" : $"{mg.MinHp}-{mg.MaxHp}";
                sb.AppendLine($"  {mg.Name} ({hpText} HP)");
                hpParts.Add($"{mg.Name} ({hpText} HP)");
            }
            sections.Add(new EncounterPreviewSection(
                "Act Boss (public map icon):",
                new[]
                {
                    new EncounterPreviewRow(
                        bossEnc.Id.Entry,
                        "100%",
                        bossTitle,
                        hpParts.Count > 0 ? string.Join(" · ", hpParts) : null,
                        ExcludedByLastTag: false,
                        GetPreviewMonsters(bossEnc))
                },
                OverflowCount: 0));
            if (!immediate && paths.Count > 0)
            {
                static string Range(int min, int max) => min == max ? $"{min}" : $"{min}-{max}";
                int minM = paths.Min(p => p.Count(s => s.MapPointType == "Monster"));
                int maxM = paths.Max(p => p.Count(s => s.MapPointType == "Monster"));
                int minE = paths.Min(p => p.Count(s => s.MapPointType == "Elite"));
                int maxE = paths.Max(p => p.Count(s => s.MapPointType == "Elite"));
                int minR = paths.Min(p => p.Count(s => s.MapPointType == "RestSite"));
                int maxR = paths.Max(p => p.Count(s => s.MapPointType == "RestSite"));
                int minU = paths.Min(p => p.Count(s => s.MapPointType == "Unknown"));
                int maxU = paths.Max(p => p.Count(s => s.MapPointType == "Unknown"));
                string pathLine = $"Path ahead: {Range(minM, maxM)} Fights | {Range(minE, maxE)} Elites | {Range(minR, maxR)} Rests | {Range(minU, maxU)} ?";
                sb.AppendLine(pathLine);
                summarySb.AppendLine(pathLine);
            }
        }
        else if (targetPoint.PointType == MapPointType.Ancient)
        {
            AncientEventModel ancient = state.Act.Ancient;
            string name = GuideResolver.SafeLocText(ancient.Title, ancient.Id.Entry);
            string line = $"Ancient (public map icon): {name}";
            sb.AppendLine(line);
            summarySb.AppendLine(line);
        }
        else if (targetPoint.PointType == MapPointType.Shop)
        {
            Player? me = LocalContext.GetMe(state);
            if (me != null)
            {
                var removal = new MerchantCardRemovalEntry(me);
                string goldLine = $"Gold: {me.Gold}g | Removal Cost: {removal.Cost}g";
                sb.AppendLine(goldLine);
                summarySb.AppendLine(goldLine);
            }
            string oddsLine = $"Card Odds: Common {PublicDistributionMath.FormatPercent(CardRarityOdds.ShopCommonOdds)} | Uncommon 37% | Rare {PublicDistributionMath.FormatPercent(CardRarityOdds.ShopRareOdds)}";
            sb.AppendLine(oddsLine);
            summarySb.AppendLine(oddsLine);
        }
        else if (targetPoint.PointType == MapPointType.RestSite)
        {
            Player? me = LocalContext.GetMe(state);
            if (me != null)
            {
                int heal = (int)HealRestSiteOption.GetHealAmount(me);
                int upgradable = PileType.Deck.GetPile(me).Cards.Count(c => c.IsUpgradable);
                string hpLine = $"HP: {me.Creature.CurrentHp}/{me.Creature.MaxHp} (Rest +{heal} HP)";
                string smithLine = $"Smith: {upgradable} upgradable card(s)";
                sb.AppendLine(hpLine);
                sb.AppendLine(smithLine);
                summarySb.AppendLine(hpLine);
                summarySb.AppendLine(smithLine);
            }
        }
        else if (targetPoint.PointType == MapPointType.Treasure)
        {
            const string chestLine = "Chest Relic Rarity: Common 50% | Uncommon 33% | Rare 17%";
            sb.AppendLine(chestLine);
            summarySb.AppendLine(chestLine);
        }

        summaryText = summarySb.ToString().TrimEnd();
        encounterSections = sections;
        return sb.ToString().TrimEnd();
    }

    private static IReadOnlyList<MonsterModel> GetPreviewMonsters(EncounterModel? encounter)
    {
        if (encounter == null)
            return Array.Empty<MonsterModel>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<MonsterModel>(3);
        foreach (MonsterModel m in encounter.CanonicalInstance.AllPossibleMonsters)
        {
            MonsterModel canonical = m.CanonicalInstance;
            if (seen.Add(canonical.Id.Entry))
            {
                list.Add(canonical);
                if (list.Count >= 3)
                    break;
            }
        }
        return list;
    }

    private static EncounterPreviewSection BuildEncounterSection(
        ActModel act,
        string header,
        IReadOnlyList<EncounterProbability> dist,
        double? marginalScale,
        int maxLines)
    {
        var rows = new List<EncounterPreviewRow>();
        int overflow = 0;
        foreach (EncounterProbability ep in dist)
        {
            if (ep.Probability <= 0.0001 && !ep.ExcludedByLastTag)
                continue;
            if (rows.Count >= maxLines)
            {
                overflow = dist.Count(e => e.Probability > 0.0001) - rows.Count;
                break;
            }

            EncounterModel? enc = PublicPoolReader.FindEncounterById(act, ep.Id);
            IReadOnlyList<MonsterModel> monsters = GetPreviewMonsters(enc);

            string pctLabel;
            string? secondary = null;
            if (ep.ExcludedByLastTag)
            {
                pctLabel = "0%";
                secondary = "no repeat/shared tag";
            }
            else if (marginalScale.HasValue)
            {
                pctLabel = PublicDistributionMath.FormatPercent(ep.Probability);
                secondary = $"{PublicDistributionMath.FormatPercent(ep.Probability * marginalScale.Value)} overall";
            }
            else
            {
                pctLabel = PublicDistributionMath.FormatPercent(ep.Probability);
            }

            rows.Add(new EncounterPreviewRow(ep.Id, pctLabel, ep.DisplayName, secondary, ep.ExcludedByLastTag, monsters));
        }
        return new EncounterPreviewSection(header, rows, Math.Max(0, overflow));
    }

    private static string BuildHallwayPoolHeader(
        PublicMonsterPoolState monsterState,
        int minHallwaysBefore,
        int maxHallwaysBefore,
        bool immediate)
    {
        if (immediate)
        {
            return monsterState.IsWeakPool
                ? $"Weak Pool #{monsterState.PoolIndex + 1}/{monsterState.WeakPoolTotal}"
                : $"Hard/Regular Pool (Hallway #{monsterState.PoolIndex + 1})";
        }
        if (maxHallwaysBefore < monsterState.WeakPoolTotal)
            return $"Weak Pool (#{minHallwaysBefore + 1}-{maxHallwaysBefore + 1}/{monsterState.WeakPoolTotal})";
        if (minHallwaysBefore >= monsterState.WeakPoolTotal)
            return $"Hard/Regular Pool (#{minHallwaysBefore + 1}-{maxHallwaysBefore + 1})";
        return $"Weak/Regular transition ({minHallwaysBefore}-{maxHallwaysBefore} hallways before)";
    }

    private static void AppendOddsLine(StringBuilder sb, string label, double prob)
    {
        if (prob <= 0.0001) return;
        sb.AppendLine($"  {label,-18} {PublicDistributionMath.FormatPercent(prob),6}");
    }

    private static void AppendTopEncounters(
        StringBuilder sb,
        IReadOnlyList<EncounterProbability> dist,
        double? marginalScale,
        int maxLines)
    {
        int shown = 0;
        foreach (EncounterProbability ep in dist)
        {
            if (ep.Probability <= 0.0001 && !ep.ExcludedByLastTag)
                continue;
            if (shown >= maxLines)
            {
                int remaining = dist.Count(e => e.Probability > 0.0001) - shown;
                if (remaining > 0)
                    sb.AppendLine($"  (+{remaining} more in pool)");
                break;
            }
            if (ep.ExcludedByLastTag)
            {
                sb.AppendLine($"     0%  {ep.DisplayName} [no repeat/shared tag]");
            }
            else if (marginalScale.HasValue)
            {
                string pct = PublicDistributionMath.FormatPercent(ep.Probability);
                string overall = PublicDistributionMath.FormatPercent(ep.Probability * marginalScale.Value);
                sb.AppendLine($"  {pct,5}  {ep.DisplayName} ({overall} overall)");
            }
            else
            {
                string pct = PublicDistributionMath.FormatPercent(ep.Probability);
                sb.AppendLine($"  {pct,5}  {ep.DisplayName}");
            }
            shown++;
        }
    }
}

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
using MegaCrit.Sts2.Core.Models.Modifiers;
using MegaCrit.Sts2.Core.Models.Relics;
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
    IReadOnlyList<MonsterModel> PreviewMonsters,
    double Probability);

internal sealed record EncounterPreviewSection(
    string Header,
    IReadOnlyList<EncounterPreviewRow> Rows,
    int OverflowCount,
    double OverflowMass = 0)
{
    internal string MoreLabel =>
        $"+{OverflowCount} other{(OverflowCount == 1 ? "" : "s")} · {PublicDistributionMath.FormatPercent(OverflowMass)} combined";
}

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
    private const int TrialBudget = 1000;

    internal static MapPredictionResult Predict(RunState state, MapPoint targetPoint)
    {
        int floorOffset = 0;
        for (int i = 0; i < state.CurrentActIndex && i < state.MapPointHistory.Count; i++)
            floorOffset += state.MapPointHistory[i].Count;
        int predictedFloor = floorOffset + targetPoint.coord.row + 1;

        // GetHistoryEntryFor indexes only by act and row. Require a matching column too.
        if (state.VisitedMapCoords.Contains(targetPoint.coord))
        {
            var entry = state.GetHistoryEntryFor(new MapLocation(targetPoint.coord, state.CurrentActIndex))
                ?? throw new InvalidOperationException($"Missing history for visited floor {predictedFloor}.");
            return BuildVisitedPrediction(state, targetPoint, predictedFloor, entry);
        }

        MapRouteSample routes = EnumeratePaths(state, targetPoint);
        if (routes.TotalRoutes == 0)
        {
            const string explanation = "No route from your current position.";
            return new MapPredictionResult(
                targetPoint.coord, predictedFloor, targetPoint.PointType, false, false, 0, 0,
                $"Floor {predictedFloor} — {targetPoint.PointType}  [Unreachable]",
                null, Array.Empty<EncounterProbability>(), Array.Empty<EncounterProbability>(),
                Array.Empty<string>(), explanation, explanation, Array.Empty<EncounterPreviewSection>());
        }
        var paths = routes.Paths;
        int minHops = paths.Min(p => p.Count + 1);
        int maxHops = paths.Max(p => p.Count + 1);
        bool isImmediateNext = maxHops == 1;

        var monsterState = PublicPoolReader.GetCurrentMonsterPoolState(state);
        var eliteState = PublicPoolReader.GetCurrentElitePoolState(state);

        bool isFirstRunEver = state.UnlockState.NumberOfRuns == 0;
        int priorUnknownCount = state.MapPointHistory
            .SelectMany(act => act)
            .Count(entry => entry.MapPointType == MapPointType.Unknown);

        RoomTypeOdds? unknownOdds = null;
        IReadOnlyList<EncounterProbability> monsterDist = Array.Empty<EncounterProbability>();
        IReadOnlyList<EncounterProbability> eliteDist = Array.Empty<EncounterProbability>();
        int minHallwaysBefore = monsterState.PoolIndex;
        int maxHallwaysBefore = monsterState.PoolIndex;
        int minElitesBefore = eliteState.PoolIndex;
        int maxElitesBefore = eliteState.PoolIndex;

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
                    bl, isFirstRunEver, priorUnknownCount,
                    PublicPoolReader.GetHookAllowedUnknownRoomTypes(state, bl.Contains("Shop")));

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
        else if (UsesSimulation(targetPoint.PointType))
        {
            UnknownMapPointOdds uo = state.Odds.UnknownMapPoint;
            bool afterShop = state.CurrentMapPointHistoryEntry?.HasRoomOfType(RoomType.Shop) == true;
            ulong detSeed = unchecked((ulong)(
                ((uint)(targetPoint.coord.row + 7) * 73856093U)
                ^ ((uint)(targetPoint.coord.col + 13) * 19349663U)
                ^ ((uint)(state.TotalFloor + 1) * 83492791U)
                ^ ((uint)(state.CurrentActIndex + 3) * 2654435761U)));

            MultiHopEstimate est = PublicDistributionMath.SimulateMultiHopDistribution(
                paths, ToPathStep(targetPoint), monsterState, eliteState,
                new PublicRoomState(uo.MonsterOdds, uo.EliteOdds, uo.TreasureOdds, uo.ShopOdds,
                    isFirstRunEver, priorUnknownCount, afterShop),
                PublicPoolReader.GetForecastRules(state), trials: TrialBudget, seed: detSeed);

            minHallwaysBefore = est.MinHallwaysBefore;
            maxHallwaysBefore = est.MaxHallwaysBefore;
            minElitesBefore = est.MinElitesBefore;
            maxElitesBefore = est.MaxElitesBefore;
            if (targetPoint.PointType == MapPointType.Unknown)
                unknownOdds = est.ExpectedRoomTypeOdds;
            monsterDist = est.ExpectedMonsterDistribution;
            eliteDist = est.ExpectedEliteDistribution;
        }

        // Eligibility can change with HP, gold and new cards before reaching a distant event.
        string[] eventNames = isImmediateNext && unknownOdds?.Event > 0
            ? PublicPoolReader.GetEligibleEvents(state)
                .Select(ev => GuideResolver.SafeLocText(ev.Title, ev.Id.Entry))
                .OrderBy(n => n, StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();

        string headline = FormatHeadline(targetPoint.PointType, predictedFloor, minHops, maxHops, isImmediateNext);
        string text = FormatPredictionText(
            state,
            targetPoint,
            routes,
            isImmediateNext,
            unknownOdds,
            monsterState,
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
            ReachableFromCurrent: true,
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

    private readonly record struct RouteNode(MapPoint Point, int Jumps);

    private static MapRouteSample EnumeratePaths(RunState state, MapPoint target)
    {
        ActMap map = state.Map;
        int jumps = 0;
        if (Hook.ShouldAllowFreeTravel(state))
        {
            var listeners = state.IterateHookListeners(null).ToList();
            jumps = listeners.OfType<Flight>().Any()
                ? map.GetRowCount()
                : listeners.OfType<WingedBoots>().Select(b => b.DisplayAmount).DefaultIfEmpty().Max();
        }

        IEnumerable<RouteNode> Successors(RouteNode node)
        {
            MapPoint point = node.Point;
            if (point.coord.row >= target.coord.row) yield break;
            if (point == map.BossMapPoint)
            {
                if (map.SecondBossMapPoint != null) yield return new RouteNode(map.SecondBossMapPoint, 0);
                yield break;
            }
            if (point.coord.row == map.GetRowCount() - 1)
            {
                yield return new RouteNode(map.BossMapPoint, 0);
                yield break;
            }
            var next = node.Jumps > 0 ? map.GetPointsInRow(point.coord.row + 1) : point.Children;
            foreach (var child in next.OrderBy(n => n.coord.col))
                yield return new RouteNode(child, node.Jumps - (point.Children.Contains(child) ? 0 : 1));
        }

        IEnumerable<RouteNode> roots = state.CurrentMapPoint is MapPoint current
            ? Successors(new RouteNode(current, jumps))
            : new[] { new RouteNode(map.StartingMapPoint, jumps) };
        return PublicDistributionMath.SampleRoutes(roots, n => n.Point.coord == target.coord,
            Successors, n => ToPathStep(n.Point), TrialBudget);
    }

    private static bool AllChildrenAreShops(MapPoint pt) =>
        pt.Children.Count > 0 && pt.Children.All(c => c.PointType == MapPointType.Shop);

    private static MapPathStep ToPathStep(MapPoint pt) => new()
    {
        NodeKey = $"{pt.coord.col},{pt.coord.row}",
        MapPointType = pt.PointType.ToString(),
        AllChildrenAreShop = AllChildrenAreShops(pt),
    };

    private static bool UsesSimulation(MapPointType type) =>
        type is MapPointType.Unknown or MapPointType.Monster or MapPointType.Elite;

    private static string FormatHeadline(MapPointType type, int floor, int minHops, int maxHops, bool immediate)
    {
        string hops = minHops == maxHops ? $"{minHops}" : $"{minHops}–{maxHops}";
        string source = immediate ? "Next step" :
            UsesSimulation(type) ? $"{hops} steps · estimate" : $"{hops} steps";
        return $"Floor {floor} — {type}  [{source}]";
    }

    private static string FormatPredictionText(
        RunState state,
        MapPoint targetPoint,
        MapRouteSample routes,
        bool immediate,
        RoomTypeOdds? unknownOdds,
        PublicEncounterPool monsterState,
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
        var paths = routes.Paths;
        var summarySb = new StringBuilder();
        var sections = new List<EncounterPreviewSection>();
        if (!immediate && UsesSimulation(targetPoint.PointType))
        {
            string sample = routes.TotalRoutes == paths.Count
                ? (paths.Count == 1 ? "1 route" : $"{paths.Count} routes, equally weighted")
                : $"{paths.Count} of {routes.TotalRoutes} routes sampled";
            summarySb.AppendLine($"{TrialBudget:N0} trials · {sample}");
            summarySb.AppendLine("Assumes no new cards or relics.");
        }

        if (targetPoint.PointType == MapPointType.Unknown && unknownOdds != null)
        {
            var odds = new List<string>();
            void AddRoom(string label, double probability)
            {
                if (probability > 0) odds.Add($"{label} {DisplayOdds(probability)}");
            }
            AddRoom("Event", unknownOdds.Event);
            AddRoom("Hallway", unknownOdds.Monster);
            AddRoom("Elite", unknownOdds.Elite);
            AddRoom("Shop", unknownOdds.Shop);
            AddRoom("Treasure", unknownOdds.Treasure);
            summarySb.AppendLine(string.Join(" · ", odds));

            if (unknownOdds.Blacklisted.Count > 0)
            {
                string blLine = $"  Excluded here: {string.Join(", ", unknownOdds.Blacklisted)}";
                summarySb.AppendLine(blLine);
            }

            if (monsterDist.Count > 0 && unknownOdds.Monster > 0.001)
            {
                string poolLabel = BuildHallwayPoolHeader(monsterState, minHallwaysBefore, maxHallwaysBefore);
                string header = $"If hallway · {poolLabel}";
                sections.Add(BuildEncounterSection(state.Act, header, monsterDist, marginalScale: unknownOdds.Monster, maxLines: 5));
            }

            if (eventNames.Count > 0 && unknownOdds.Event > 0.001)
            {
                string evHeader = $"Currently eligible events ({eventNames.Count})";
                summarySb.AppendLine(evHeader);
                int showCount = Math.Min(3, eventNames.Count);
                string preview = string.Join(", ", eventNames.Take(showCount));
                if (eventNames.Count > showCount)
                    preview += $", +{eventNames.Count - showCount} more";
                summarySb.AppendLine($"  {preview}");
            }

            if (eliteDist.Count > 0 && unknownOdds.Elite > 0.001)
            {
                sections.Add(BuildEncounterSection(state.Act, "Among elite fights", eliteDist, marginalScale: unknownOdds.Elite, maxLines: 4));
            }
        }
        else if (targetPoint.PointType == MapPointType.Monster)
        {
            string poolLabel = BuildHallwayPoolHeader(monsterState, minHallwaysBefore, maxHallwaysBefore);
            string header = $"Hallway · {poolLabel}";
            sections.Add(BuildEncounterSection(state.Act, header, monsterDist, marginalScale: null, maxLines: 10));
        }
        else if (targetPoint.PointType == MapPointType.Elite)
        {
            string eliteProgress = minElitesBefore == maxElitesBefore
                ? $"Prior Elites: {minElitesBefore}"
                : $"Prior Elites along paths: {minElitesBefore}-{maxElitesBefore}";
            string header = $"Elite · {eliteProgress}";
            sections.Add(BuildEncounterSection(state.Act, header, eliteDist, marginalScale: null, maxLines: 6));
        }
        else if (targetPoint.PointType == MapPointType.Boss)
        {
            bool isSecondBoss = state.Map.SecondBossMapPoint == targetPoint && state.Act.HasSecondBoss && state.Act.SecondBossEncounter != null;
            EncounterModel bossEnc = (isSecondBoss ? state.Act.SecondBossEncounter! : state.Act.BossEncounter).CanonicalInstance;
            string bossTitle = GuideResolver.SafeLocText(bossEnc.Title, bossEnc.Id.Entry);
            CombatGuide guide = GuideResolver.BuildCombatGuide(bossEnc, state);
            var hpParts = new List<string>(guide.Monsters.Count);
            foreach (MonsterGuide mg in guide.Monsters)
            {
                string hpText = mg.MinHp == mg.MaxHp ? $"{mg.MinHp}" : $"{mg.MinHp}-{mg.MaxHp}";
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
                        GetPreviewMonsters(bossEnc), Probability: 1)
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
                string label = routes.TotalRoutes > paths.Count ? "Sampled routes" : "Routes";
                string pathLine = $"{label} · {Range(minM, maxM)} fights · {Range(minE, maxE)} elites · {Range(minR, maxR)} rests · {Range(minU, maxU)} ?";
                summarySb.AppendLine(pathLine);
            }
        }
        else if (targetPoint.PointType == MapPointType.Ancient)
        {
            AncientEventModel ancient = state.Act.Ancient;
            string name = GuideResolver.SafeLocText(ancient.Title, ancient.Id.Entry);
            string line = $"Ancient (public map icon): {name}";
            summarySb.AppendLine(line);
        }
        else if (targetPoint.PointType == MapPointType.Shop)
        {
            Player? me = LocalContext.GetMe(state);
            if (me != null)
            {
                var removal = new MerchantCardRemovalEntry(me);
                int removalCost = (int)Hook.ModifyMerchantPrice(state, me, removal, Sandbox.SandboxSanitizer.MerchantBaseCost(removal));
                summarySb.AppendLine($"Now · {me.Gold}g available · {removalCost}g removal");
                var odds = PublicDistributionMath.CardRollOdds(
                    CardRarityOdds.ShopRareOdds, CardRarityOdds.shopUncommonOdds, me.PlayerOdds.CardRarity.CurrentValue);
                summarySb.AppendLine("Class card roll at current odds");
                summarySb.Append($"Common {PublicDistributionMath.FormatPercent(odds.Common)} · " +
                    $"Uncommon {PublicDistributionMath.FormatPercent(odds.Uncommon)} · " +
                    $"Rare {PublicDistributionMath.FormatPercent(odds.Rare)}");
            }
        }
        else if (targetPoint.PointType == MapPointType.RestSite)
        {
            Player? me = LocalContext.GetMe(state);
            if (me != null)
            {
                int heal = Math.Min(me.Creature.MaxHp - me.Creature.CurrentHp, (int)HealRestSiteOption.GetHealAmount(me));
                int upgradable = PileType.Deck.GetPile(me).Cards.Count(c => c.IsUpgradable);
                string hpLine = $"Current HP: {me.Creature.CurrentHp}/{me.Creature.MaxHp} (Rest +{heal} HP)";
                string smithLine = $"Smith: {upgradable} upgradable card(s)";
                summarySb.AppendLine(hpLine);
                summarySb.AppendLine(smithLine);
            }
        }
        else if (targetPoint.PointType == MapPointType.Treasure)
        {
            const string chestLine = "Base chest relic roll · Common 50% | Uncommon 33% | Rare 17%";
            summarySb.AppendLine(chestLine);
        }

        summaryText = summarySb.ToString().TrimEnd();
        encounterSections = sections;
        var text = new StringBuilder(summaryText);
        foreach (var section in sections)
        {
            text.AppendLine().AppendLine(section.Header);
            foreach (var row in section.Rows)
                text.AppendLine($"{row.PercentLabel} {row.DisplayName} {row.SecondaryLabel}");
            if (section.OverflowCount > 0) text.AppendLine(section.MoreLabel);
        }
        return text.ToString().Trim();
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
        double overflowMass = 0;
        foreach (EncounterProbability ep in dist)
        {
            if (rows.Count >= maxLines || (ep.Probability < 0.0005 && !ep.ExcludedByLastTag))
            {
                if (ep.Probability > 0)
                {
                    overflow++;
                    overflowMass += ep.Probability;
                }
                continue;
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
                secondary = $"{DisplayOdds(ep.Probability * marginalScale.Value)} overall";
            }
            else
            {
                pctLabel = PublicDistributionMath.FormatPercent(ep.Probability);
            }

            rows.Add(new EncounterPreviewRow(ep.Id, pctLabel, ep.DisplayName, secondary, ep.ExcludedByLastTag, monsters, ep.Probability));
        }
        return new EncounterPreviewSection(header, rows, overflow, overflowMass);
    }

    private static string BuildHallwayPoolHeader(
        PublicEncounterPool monsterState,
        int minHallwaysBefore,
        int maxHallwaysBefore)
    {
        int first = minHallwaysBefore + 1;
        int last = maxHallwaysBefore + 1;
        string number = first == last ? $"{first}" : $"{first}–{last}";
        if (last <= monsterState.WeakPoolTotal) return $"Weak #{number}/{monsterState.WeakPoolTotal}";
        if (first > monsterState.WeakPoolTotal) return $"Regular #{number}";
        return $"Weak or regular · #{number}";
    }

    private static string DisplayOdds(double probability) =>
        probability is > 0 and < 0.0005 ? "<0.1%" : PublicDistributionMath.FormatPercent(probability);
}

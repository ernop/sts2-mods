using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MegaCrit.Sts2.Core.Entities.Encounters;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Modifiers;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Timeline.Epochs;
using TrainMode.Guides;

namespace TrainMode.Core;

/// <summary>
/// Reads ONLY canonical ActModel pools, public RunState.MapPointHistory, VisitedEventIds,
/// and public Odds — NEVER touching ActModel._rooms or RunRngSet.
/// </summary>
internal static class PublicPoolReader
{
    private static readonly MethodInfo NumberOfWeakEncountersGetter =
        Reflect.PropertyGetter(typeof(ActModel), "NumberOfWeakEncounters");

    internal static int GetWeakEncounterCount(RunState state)
    {
        if (state.GameMode == GameMode.Blitz)
            return 1;
        return (int)NumberOfWeakEncountersGetter.Invoke(state.Act, null)!;
    }

    internal static IReadOnlyList<MapPointRoomHistoryEntry> GetCurrentActPrimaryRooms(RunState state)
    {
        if (state.CurrentActIndex < 0 || state.CurrentActIndex >= state.MapPointHistory.Count)
            return Array.Empty<MapPointRoomHistoryEntry>();

        IReadOnlyList<MapPointHistoryEntry> actEntries = state.MapPointHistory[state.CurrentActIndex];
        var primary = new List<MapPointRoomHistoryEntry>(actEntries.Count);
        foreach (MapPointHistoryEntry entry in actEntries)
        {
            if (entry.Rooms.Count > 0)
                primary.Add(entry.Rooms[0]);
        }
        return primary;
    }

    // Overgrowth.ApplyActDiscoveryOrderModifications places these in fixed slots
    // after normal room generation. The player can know them without consulting the queue.
    internal static bool IsScriptedOvergrowth(RunState state) =>
        state.Act is Overgrowth && state.UnlockState.NumberOfRuns == 0 &&
        RunManager.Instance.ShouldApplyTutorialModifications();

    internal static PublicEncounterPool GetCurrentMonsterPoolState(RunState state)
    {
        ActModel act = state.Act.CanonicalInstance;
        int weakCount = GetWeakEncounterCount(state);

        List<EncounterSpec> weakPool = act.AllWeakEncounters.Select(ToSpec).ToList();
        List<EncounterSpec> regularPool = act.AllRegularEncounters.Select(ToSpec).ToList();
        IReadOnlyList<MapPointRoomHistoryEntry> primary = GetCurrentActPrimaryRooms(state);
        List<string> monsterIds = primary
            .Where(r => r.RoomType == RoomType.Monster && r.ModelId != null)
            .Select(r => r.ModelId!.Entry)
            .ToList();

        string[] scripted = IsScriptedOvergrowth(state)
            ? new[]
            {
                ModelDb.Encounter<NibbitsWeak>().Id.Entry,
                ModelDb.Encounter<SlimesWeak>().Id.Entry,
                ModelDb.Encounter<ShrinkerBeetleWeak>().Id.Entry,
                ModelDb.Encounter<InkletsNormal>().Id.Entry,
                ModelDb.Encounter<MawlerNormal>().Id.Entry,
                ModelDb.Encounter<RubyRaidersNormal>().Id.Entry,
                ModelDb.Encounter<NibbitsNormal>().Id.Entry,
            }
            : Array.Empty<string>();
        return new PublicEncounterPool(regularPool, monsterIds, scripted, weakPool, weakCount);
    }

    internal static PublicEncounterPool GetCurrentElitePoolState(RunState state)
    {
        ActModel act = state.Act.CanonicalInstance;
        List<EncounterSpec> elitePool = act.AllEliteEncounters.Select(ToSpec).ToList();
        IReadOnlyList<MapPointRoomHistoryEntry> primary = GetCurrentActPrimaryRooms(state);
        List<string> eliteIds = primary
            .Where(r => r.RoomType == RoomType.Elite && r.ModelId != null)
            .Select(r => r.ModelId!.Entry)
            .ToList();

        string[] scripted = IsScriptedOvergrowth(state)
            ? new[] { ModelDb.Encounter<ByrdonisElite>().Id.Entry, ModelDb.Encounter<PhrogParasiteElite>().Id.Entry }
            : Array.Empty<string>();
        return new PublicEncounterPool(elitePool, eliteIds, scripted);
    }

    internal static IReadOnlyList<EventModel> GetEligibleEvents(RunState state)
    {
        ActModel act = state.Act.CanonicalInstance;
        if (state.CurrentActIndex == 2 && state.IterateHookListeners(null).OfType<LanternKey>().Any())
            return new EventModel[] { ModelDb.Event<WarHistorianRepy>() };
        if (IsScriptedOvergrowth(state))
        {
            int events = GetCurrentActPrimaryRooms(state).Count(r =>
                r.RoomType == RoomType.Event &&
                (r.ModelId == ModelDb.Event<ByrdonisNest>().Id || r.ModelId == ModelDb.Event<SapphireSeed>().Id));
            if (events < 2)
            {
                EventModel forced = events == 0 ? ModelDb.Event<ByrdonisNest>() : ModelDb.Event<SapphireSeed>();
                if (!state.VisitedEventIds.Contains(forced.Id) && forced.IsAllowed(state))
                    return new[] { forced };
            }
        }
        var candidates = act.AllEvents.Concat(ModelDb.AllSharedEvents).ToList();

        if (!state.UnlockState.IsEpochRevealed<Event1Epoch>())
            candidates.RemoveAll(e => Event1Epoch.Events.Any(ev => ev.Id == e.Id));
        if (!state.UnlockState.IsEpochRevealed<Event2Epoch>())
            candidates.RemoveAll(e => Event2Epoch.Events.Any(ev => ev.Id == e.Id));
        if (!state.UnlockState.IsEpochRevealed<Event3Epoch>())
            candidates.RemoveAll(e => Event3Epoch.Events.Any(ev => ev.Id == e.Id));

        return candidates.Where(e => !state.VisitedEventIds.Contains(e.Id) && e.IsAllowed(state)).ToList();
    }

    private static HashSet<RoomType> UnknownCandidates(bool blockShop)
    {
        var types = new HashSet<RoomType>
        {
            RoomType.Monster, RoomType.Elite, RoomType.Treasure, RoomType.Shop, RoomType.Event,
        };
        if (blockShop) types.Remove(RoomType.Shop);
        return types;
    }

    internal static IReadOnlySet<string> GetHookAllowedUnknownRoomTypes(RunState state, bool blockShop) =>
        Hook.ModifyUnknownMapPointRoomTypes(state, UnknownCandidates(blockShop))
            .Select(rt => rt.ToString()).ToHashSet(StringComparer.Ordinal);

    internal static UnknownRollRules GetForecastRules(RunState state)
    {
        var listeners = state.IterateHookListeners(null).ToList();
        var allowed = new Dictionary<(int Prior, bool BlockShop), IReadOnlySet<string>>();
        IReadOnlySet<string> AllowedAt(int prior, bool blockShop)
        {
            if (allowed.TryGetValue((prior, blockShop), out var cached)) return cached;

            // Advance temporary card restrictions without mutating the live deck.
            IReadOnlySet<RoomType> types = UnknownCandidates(blockShop);
            foreach (AbstractModel listener in listeners)
            {
                if (listener is Dowsing dowsing)
                {
                    if (dowsing.RoomsEntered + prior == Dowsing.maxRooms - 1)
                        types = types.Where(t => t is not (RoomType.Monster or RoomType.Elite)).ToHashSet();
                    continue;
                }
                if (listener is LanternKey && prior > 0) continue;
                types = listener.ModifyUnknownMapPointRoomTypes(types);
            }
            var names = types.Select(t => t.ToString()).ToHashSet(StringComparer.Ordinal);
            allowed.Add((prior, blockShop), names);
            return names;
        }

        float eliteBase = state.Modifiers.Any(mod => mod is DeadlyEvents) ? 0.1f : PublicDistributionMath.BaseEliteOdds;
        float Increase(RoomType type, float amount) => Hook.ModifyOddsIncreaseForUnrolledRoomType(state, type, amount);
        return new UnknownRollRules(
            eliteBase,
            Increase(RoomType.Monster, PublicDistributionMath.BaseMonsterOdds),
            Increase(RoomType.Elite, eliteBase),
            Increase(RoomType.Treasure, PublicDistributionMath.BaseTreasureOdds),
            Increase(RoomType.Shop, PublicDistributionMath.BaseShopOdds),
            AllowedAt);
    }

    internal static EncounterModel? FindEncounterById(ActModel act, string encounterIdEntry)
    {
        return act.CanonicalInstance.AllEncounters
            .Concat(ModelDb.AllEncounters)
            .FirstOrDefault(e => string.Equals(e.Id.Entry, encounterIdEntry, StringComparison.Ordinal))
            ?.CanonicalInstance;
    }

    internal static EncounterSpec ToSpec(EncounterModel enc)
    {
        EncounterModel canonical = enc.CanonicalInstance;
        string name = GuideResolver.SafeLocText(canonical.Title, canonical.Id.Entry);
        var tags = new HashSet<string>(canonical.Tags.Select(t => t.ToString()), StringComparer.Ordinal);
        return new EncounterSpec(canonical.Id.Entry, name, tags, canonical.IsWeak);
    }
}

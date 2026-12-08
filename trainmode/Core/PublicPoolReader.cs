using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MegaCrit.Sts2.Core.Entities.Encounters;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Timeline.Epochs;
using TrainMode.Guides;

namespace TrainMode.Core;

internal sealed record PublicMonsterPoolState(
    bool IsWeakPool,
    int PoolIndex,
    int WeakPoolTotal,
    IReadOnlyList<EncounterProbability> Distribution,
    IReadOnlyList<EncounterSpec> WeakPool,
    IReadOnlyList<EncounterSpec> RegularPool,
    IReadOnlyList<string> PriorMonsterHistoryIds,
    string? LastMonsterId,
    IReadOnlySet<string>? LastMonsterTags);

internal sealed record PublicElitePoolState(
    int FoughtCount,
    IReadOnlyList<EncounterProbability> Distribution,
    IReadOnlyList<EncounterSpec> ElitePool,
    IReadOnlyList<string> PriorEliteHistoryIds,
    string? LastEliteId,
    IReadOnlySet<string>? LastEliteTags);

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
        return (int)(NumberOfWeakEncountersGetter.Invoke(state.Act, null) ?? 3);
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

    internal static PublicMonsterPoolState GetCurrentMonsterPoolState(RunState state)
    {
        ActModel act = state.Act.CanonicalInstance;
        int weakCount = GetWeakEncounterCount(state);

        List<EncounterSpec> weakPool = act.AllWeakEncounters.Select(ToSpec).ToList();
        List<EncounterSpec> regularPool = act.AllRegularEncounters.Select(ToSpec).ToList();
        Dictionary<string, EncounterSpec> byId = act.AllEncounters
            .Select(ToSpec)
            .GroupBy(s => s.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        IReadOnlyList<MapPointRoomHistoryEntry> primary = GetCurrentActPrimaryRooms(state);
        List<string> monsterIds = primary
            .Where(r => r.RoomType == RoomType.Monster && r.ModelId != null)
            .Select(r => r.ModelId!.Entry)
            .ToList();

        string? lastId = monsterIds.Count > 0 ? monsterIds[^1] : null;
        IReadOnlySet<string>? lastTags = lastId != null && byId.TryGetValue(lastId, out EncounterSpec? lastSpec)
            ? lastSpec.Tags
            : null;

        bool isWeak = monsterIds.Count < weakCount && weakPool.Count > 0;
        IReadOnlyList<EncounterSpec> activePool = isWeak ? weakPool : regularPool;
        List<string> poolHistory = isWeak ? monsterIds : monsterIds.Skip(weakCount).ToList();

        IReadOnlyList<EncounterProbability> dist = PublicDistributionMath.ComputeGrabBagNextDistribution(
            activePool, poolHistory, lastId, lastTags);

        return new PublicMonsterPoolState(
            isWeak,
            monsterIds.Count,
            weakCount,
            dist,
            weakPool,
            regularPool,
            monsterIds,
            lastId,
            lastTags);
    }

    internal static PublicElitePoolState GetCurrentElitePoolState(RunState state)
    {
        ActModel act = state.Act.CanonicalInstance;
        List<EncounterSpec> elitePool = act.AllEliteEncounters.Select(ToSpec).ToList();
        Dictionary<string, EncounterSpec> byId = elitePool
            .GroupBy(s => s.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        IReadOnlyList<MapPointRoomHistoryEntry> primary = GetCurrentActPrimaryRooms(state);
        List<string> eliteIds = primary
            .Where(r => r.RoomType == RoomType.Elite && r.ModelId != null)
            .Select(r => r.ModelId!.Entry)
            .ToList();

        string? lastId = eliteIds.Count > 0 ? eliteIds[^1] : null;
        IReadOnlySet<string>? lastTags = lastId != null && byId.TryGetValue(lastId, out EncounterSpec? lastSpec)
            ? lastSpec.Tags
            : null;

        IReadOnlyList<EncounterProbability> dist = PublicDistributionMath.ComputeGrabBagNextDistribution(
            elitePool, eliteIds, lastId, lastTags);

        return new PublicElitePoolState(eliteIds.Count, dist, elitePool, eliteIds, lastId, lastTags);
    }

    internal static IReadOnlyList<EventModel> GetEligibleEvents(RunState state)
    {
        ActModel act = state.Act.CanonicalInstance;
        var candidates = act.AllEvents.Concat(ModelDb.AllSharedEvents).ToList();

        if (!state.UnlockState.IsEpochRevealed<Event1Epoch>())
            candidates.RemoveAll(e => Event1Epoch.Events.Any(ev => ev.Id == e.Id));
        if (!state.UnlockState.IsEpochRevealed<Event2Epoch>())
            candidates.RemoveAll(e => Event2Epoch.Events.Any(ev => ev.Id == e.Id));
        if (!state.UnlockState.IsEpochRevealed<Event3Epoch>())
            candidates.RemoveAll(e => Event3Epoch.Events.Any(ev => ev.Id == e.Id));

        var eligible = new List<EventModel>();
        foreach (EventModel ev in candidates)
        {
            if (state.VisitedEventIds.Contains(ev.Id))
                continue;
            try
            {
                if (ev.IsAllowed(state))
                    eligible.Add(ev);
            }
            catch
            {
                // Ignore any custom event predicate error cleanly.
            }
        }
        return eligible;
    }

    internal static IReadOnlySet<string> GetHookAllowedUnknownRoomTypes(RunState state)
    {
        var all = new HashSet<RoomType>
        {
            RoomType.Event,
            RoomType.Monster,
            RoomType.Elite,
            RoomType.Treasure,
            RoomType.Shop,
        };
        IReadOnlySet<RoomType> modified = Hook.ModifyUnknownMapPointRoomTypes(state, all);
        return modified.Select(rt => rt.ToString()).ToHashSet(StringComparer.Ordinal);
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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Debug;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;
using TrainMode.Guides;
using TrainMode.Sandbox;

namespace TrainMode.Core;

/// <summary>
/// Shared combat diff/summary calculator used by both DetachedSandboxRunner (practice/What-If)
/// and RunStateRecorder (real singleplayer combat).
/// </summary>
internal static class CombatDiffHelper
{
    internal static SandboxRunSummary BuildOutcomeSummary(
        string altSeed,
        string candidateLabel,
        string targetName,
        string? encounterId,
        SandboxOutcome outcome,
        int turns,
        int preStartHp,
        int preStartMaxHp,
        int preHealHp,
        int preStartGold,
        IReadOnlyList<string> preStartPotions,
        IReadOnlyDictionary<string, int> preStartDeckCounts,
        IReadOnlyDictionary<string, int> preStartRelicAmounts,
        IReadOnlyList<string> appliedMutationNotes,
        Player player,
        CombatState? combatState,
        bool isReal,
        int sourceFloor,
        CombatRoom? combatRoom = null,
        RunState? runState = null,
        int preStartRemovedCardsCount = 0,
        int preStartStolenLoot = 0,
        bool isSameSeedReplay = false)
    {
        int endHpFinal = player.Creature.CurrentHp;
        int effectivePreHealHp = preHealHp >= 0 ? preHealHp : endHpFinal;

        var endPotions = player.PotionSlots.Where(p => p != null).Select(p => p!.Id.Entry).ToList();
        var (potionsUsed, potionsGained) = DiffLists(preStartPotions, endPotions);

        var endDeckCounts = SandboxSanitizer.CountDeckEntries(player);

        // Account for stolen cards recovered as CombatRoom ExtraRewards (e.g. killing Thieving Hopper
        // puts the stolen card in a SpecialCardReward instead of returning it to player.Deck immediately).
        var recoveredKeyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (combatRoom != null && combatRoom.ExtraRewards.TryGetValue(player, out List<Reward>? extraRewards))
        {
            foreach (Reward reward in extraRewards)
            {
                if (reward is not SpecialCardReward scr)
                    continue;
                SerializableReward sr = scr.ToSerializable();
                if (sr.SpecialCard == null)
                    continue;
                string title = FormatSerializableCardTitle(sr.SpecialCard);
                string key = $"{title} (u{sr.SpecialCard.CurrentUpgradeLevel})";
                if (preStartDeckCounts.GetValueOrDefault(key) > endDeckCounts.GetValueOrDefault(key) + recoveredKeyCounts.GetValueOrDefault(key))
                    recoveredKeyCounts[key] = recoveredKeyCounts.GetValueOrDefault(key) + 1;
            }
        }

        var effectiveEndDeckCounts = new Dictionary<string, int>(endDeckCounts, StringComparer.Ordinal);
        foreach (var kv in recoveredKeyCounts)
            effectiveEndDeckCounts[kv.Key] = effectiveEndDeckCounts.GetValueOrDefault(kv.Key) + kv.Value;

        // Detect unrecovered enemy-stolen cards:
        // 1. Live enemies still holding SwipePower.StolenCard (e.g. on Defeat, EndedEarly, or Cancelled).
        // 2. Escaped thieves (CreatureCmd.Escape clears powers, so read PlayerMapPointHistoryEntry
        //    CardsRemoved delta while StolenLoot remains unreturned, excluding recovered rewards).
        var cardsStolen = new List<string>();
        var stolenKeyCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        if (combatState != null)
        {
            foreach (Creature enemy in combatState.Enemies)
            {
                foreach (SwipePower swipe in enemy.GetPowerInstances<SwipePower>())
                {
                    if (swipe.StolenCard == null)
                        continue;
                    string title = swipe.StolenCard.Title;
                    string key = $"{title} (u{swipe.StolenCard.CurrentUpgradeLevel})";
                    cardsStolen.Add(title);
                    stolenKeyCounts[key] = stolenKeyCounts.GetValueOrDefault(key) + 1;
                }
            }
        }

        PlayerMapPointHistoryEntry? hist = SandboxSanitizer.TryGetPlayerHistoryEntry(runState, player);
        int unreturnedLoot = Math.Max(0, (hist?.StolenLoot ?? 0) - preStartStolenLoot);
        if (hist != null && unreturnedLoot > 0 && hist.CardsRemoved.Count > preStartRemovedCardsCount)
        {
            var recoveredRem = new Dictionary<string, int>(recoveredKeyCounts, StringComparer.Ordinal);
            var alreadyStolenRem = new Dictionary<string, int>(stolenKeyCounts, StringComparer.Ordinal);
            foreach (SerializableCard removed in hist.CardsRemoved.Skip(preStartRemovedCardsCount))
            {
                string title = FormatSerializableCardTitle(removed);
                string key = $"{title} (u{removed.CurrentUpgradeLevel})";
                if (recoveredRem.TryGetValue(key, out int recLeft) && recLeft > 0)
                {
                    recoveredRem[key] = recLeft - 1;
                    continue;
                }
                if (alreadyStolenRem.TryGetValue(key, out int stLeft) && stLeft > 0)
                {
                    alreadyStolenRem[key] = stLeft - 1;
                    continue;
                }
                if (preStartDeckCounts.GetValueOrDefault(key) > effectiveEndDeckCounts.GetValueOrDefault(key) + stolenKeyCounts.GetValueOrDefault(key))
                {
                    cardsStolen.Add(title);
                    stolenKeyCounts[key] = stolenKeyCounts.GetValueOrDefault(key) + 1;
                }
            }
        }
        else if (cardsStolen.Count == 0 && combatState != null && combatState.EscapedCreatures.Any(c => c.Monster is ThievingHopper))
        {
            foreach (string key in preStartDeckCounts.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                int missing = preStartDeckCounts.GetValueOrDefault(key) - effectiveEndDeckCounts.GetValueOrDefault(key);
                for (int i = 0; i < missing; i++)
                {
                    cardsStolen.Add(StripUpgradeTag(key));
                    stolenKeyCounts[key] = stolenKeyCounts.GetValueOrDefault(key) + 1;
                }
            }
        }

        var deckChanges = new List<string>(appliedMutationNotes);
        foreach (string key in preStartDeckCounts.Keys.Union(effectiveEndDeckCounts.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            int before = preStartDeckCounts.GetValueOrDefault(key);
            int after = effectiveEndDeckCounts.GetValueOrDefault(key) + stolenKeyCounts.GetValueOrDefault(key);
            if (after > before)
                deckChanges.Add($"+{after - before} {key}");
            else if (after < before)
                deckChanges.Add($"-{before - after} {key}");
        }

        var endRelics = SandboxSanitizer.CaptureRelicAmounts(player);
        var relicChanges = new List<string>();
        foreach (string key in preStartRelicAmounts.Keys.Union(endRelics.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            int before = preStartRelicAmounts.GetValueOrDefault(key);
            int after = endRelics.GetValueOrDefault(key);
            if (before != after)
                relicChanges.Add($"{key}: {before} -> {after}");
        }

        string remainingEnemies = "";
        if (outcome != SandboxOutcome.Victory && combatState != null)
        {
            var alive = combatState.Enemies
                .Where(e => e.IsAlive)
                .Select(e => $"{(e.Monster?.Title.Exists() == true ? e.Monster.Title.GetFormattedText() : e.Name)} ({e.CurrentHp}/{e.MaxHp})")
                .ToList();
            if (alive.Count > 0)
                remainingEnemies = string.Join(", ", alive);
        }

        return new SandboxRunSummary(
            altSeed,
            candidateLabel,
            targetName,
            outcome,
            turns,
            preStartHp,
            preStartMaxHp,
            effectivePreHealHp,
            endHpFinal,
            player.Creature.MaxHp,
            player.Gold - preStartGold,
            potionsUsed,
            potionsGained,
            deckChanges,
            relicChanges,
            remainingEnemies,
            IsReal: isReal,
            IsCrossRun: false,
            SourceFloor: sourceFloor,
            HpDiffFromCurrent: 0,
            RecordedAtUtc: null,
            EncounterId: encounterId,
            TrialId: null,
            CardsStolen: cardsStolen,
            IsCancelled: outcome == SandboxOutcome.Cancelled,
            IsSameSeedReplay: isSameSeedReplay);
    }

    internal static string FormatSerializableCardTitle(SerializableCard sc)
    {
        CardModel? canonical = sc.Id != null ? ModelDb.GetByIdOrNull<CardModel>(sc.Id) : null;
        string baseTitle = canonical != null
            ? GuideResolver.SafeLocText(canonical.TitleLocString, sc.Id!.Entry)
            : (sc.Id?.Entry ?? "Card");
        if (sc.CurrentUpgradeLevel <= 0)
            return baseTitle;
        if (canonical != null && canonical.MaxUpgradeLevel > 1)
            return $"{baseTitle}+{sc.CurrentUpgradeLevel.ToString(CultureInfo.InvariantCulture)}";
        return baseTitle + "+";
    }

    private static string StripUpgradeTag(string deckKey)
    {
        int idx = deckKey.LastIndexOf(" (u", StringComparison.Ordinal);
        return idx > 0 ? deckKey[..idx] : deckKey;
    }

    internal static (List<string> Used, List<string> Gained) DiffLists(
        IReadOnlyList<string> before,
        IReadOnlyList<string> after)
    {
        var bCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string x in before) bCounts[x] = bCounts.GetValueOrDefault(x) + 1;
        var aCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string x in after) aCounts[x] = aCounts.GetValueOrDefault(x) + 1;

        var used = new List<string>();
        var gained = new List<string>();
        foreach (string k in bCounts.Keys.Union(aCounts.Keys).OrderBy(x => x, StringComparer.Ordinal))
        {
            int b = bCounts.GetValueOrDefault(k);
            int a = aCounts.GetValueOrDefault(k);
            for (int i = 0; i < b - a; i++) used.Add(k);
            for (int i = 0; i < a - b; i++) gained.Add(k);
        }
        return (used, gained);
    }
}

/// <summary>
/// Captures canonical STS2 run/combat StateSnapshots and persists both real combat/room entries
/// and alt-seed sandbox/What-If trials to the centralized cross-run StateTrialStore.
/// </summary>
internal static class RunStateRecorder
{
    private sealed class PendingRealCombat
    {
        public StateSnapshot StartState { get; }
        public string RunId { get; }
        public string RealSeed { get; }
        public string ActId { get; }
        public int ActIndex { get; }
        public int Floor { get; }
        public int ActFloor { get; }
        public int Gold { get; }
        public string RoomType { get; }
        public string EncounterId { get; }
        public string EncounterName { get; }
        public IReadOnlyList<string> PreStartPotions { get; }
        public IReadOnlyDictionary<string, int> PreStartDeckCounts { get; }
        public IReadOnlyDictionary<string, int> PreStartRelicAmounts { get; }
        public int PreStartRemovedCardsCount { get; }
        public int PreStartStolenLoot { get; }
        public int PreHealHp { get; set; } = -1;

        public PendingRealCombat(
            StateSnapshot startState,
            string runId,
            string realSeed,
            string actId,
            int actIndex,
            int floor,
            int actFloor,
            int gold,
            string roomType,
            string encounterId,
            string encounterName,
            IReadOnlyList<string> preStartPotions,
            IReadOnlyDictionary<string, int> preStartDeckCounts,
            IReadOnlyDictionary<string, int> preStartRelicAmounts,
            int preStartRemovedCardsCount,
            int preStartStolenLoot)
        {
            StartState = startState;
            RunId = runId;
            RealSeed = realSeed;
            ActId = actId;
            ActIndex = actIndex;
            Floor = floor;
            ActFloor = actFloor;
            Gold = gold;
            RoomType = roomType;
            EncounterId = encounterId;
            EncounterName = encounterName;
            PreStartPotions = preStartPotions;
            PreStartDeckCounts = preStartDeckCounts;
            PreStartRelicAmounts = preStartRelicAmounts;
            PreStartRemovedCardsCount = preStartRemovedCardsCount;
            PreStartStolenLoot = preStartStolenLoot;
        }
    }

    private static readonly object StoreLock = new();
    private static StateTrialStore? _store;
    private static string? _overrideDirForTest;
    private static bool _subscribed;
    private static bool _disabledHooked;
    private static PendingRealCombat? _pendingCombat;

    internal static StateTrialStore Store
    {
        get
        {
            lock (StoreLock)
            {
                if (_store == null)
                {
                    string dir = !string.IsNullOrEmpty(_overrideDirForTest)
                        ? _overrideDirForTest!
                        : ProjectSettings.GlobalizePath("user://trainmode_store");
                    _store = new StateTrialStore(dir);
                }
                return _store;
            }
        }
    }

    internal static void SetOverrideDirectoryForTest(string? directoryPath)
    {
        lock (StoreLock)
        {
            _overrideDirForTest = directoryPath;
            _store = null;
        }
    }

    internal static bool ShouldPersist(RunManager? rm, bool? explicitRealShouldSave = null) =>
        !string.IsNullOrEmpty(_overrideDirForTest) || (explicitRealShouldSave ?? rm?.ShouldSave ?? false);

    internal static void Initialize()
    {
        if (!_disabledHooked)
        {
            _disabledHooked = true;
            ModRuntime.Disabled += Shutdown;
        }
        EnsureSubscribed();
    }

    internal static void EnsureSubscribed()
    {
        if (!ModRuntime.Enabled || _subscribed)
            return;

        RunManager? rm = RunManager.Instance;
        CombatManager? cm = CombatManager.Instance;
        if (rm == null || cm == null)
            return;

        _subscribed = true;
        rm.RoomEntered += OnRealRoomEntered;
        rm.RoomExited += OnRealRoomExited;
        cm.CombatSetUp += OnRealCombatSetUp;
        cm.CombatWon += OnRealCombatWon;
        cm.CombatEnded += OnRealCombatEnded;
    }

    internal static void Shutdown()
    {
        _pendingCombat = null;
        if (!_subscribed)
            return;

        _subscribed = false;
        RunManager? rm = RunManager.Instance;
        if (rm != null)
        {
            rm.RoomEntered -= OnRealRoomEntered;
            rm.RoomExited -= OnRealRoomExited;
        }

        CombatManager? cm = CombatManager.Instance;
        if (cm != null)
        {
            cm.CombatSetUp -= OnRealCombatSetUp;
            cm.CombatWon -= OnRealCombatWon;
            cm.CombatEnded -= OnRealCombatEnded;
        }
    }

    internal static void OnRealCombatPreHeal(CombatState? combatState)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || _pendingCombat == null || combatState == null)
            return;
        Player? me = LocalContext.GetMe(combatState);
        if (me != null)
            _pendingCombat.PreHealHp = me.Creature.CurrentHp;
    }

    internal static GameVersionStamp BuildGameVersionStamp()
    {
        ReleaseInfo? ri = ReleaseInfoManager.Instance?.ReleaseInfo;
        var gameplayMods = new List<ModStamp>();
        foreach (Mod m in ModManager.GetLoadedMods())
        {
            string id = m.manifest?.id ?? "";
            if (string.IsNullOrEmpty(id))
                continue;
            string ver = m.manifest?.version ?? m.version?.ToString() ?? "";
            bool affects = m.manifest?.affectsGameplay ?? true;
            if (affects)
                gameplayMods.Add(new ModStamp(id, ver, affects));
        }
        gameplayMods.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.Ordinal));
        string modsHash = StateSnapshotHasher.ComputeGameplayModsHash(gameplayMods);

        return new GameVersionStamp(
            ri?.Version ?? TrainModeMod.TestedGameVersion,
            ri?.Commit ?? "",
            ri?.Date.ToUniversalTime().ToString("O") ?? "",
            ri?.Branch ?? "",
            ri?.MainAssemblyHash ?? 0,
            gameplayMods,
            modsHash);
    }

    internal static CardStamp StampCard(SerializableCard c)
    {
        var props = ExtractSortedProps(c.Props);
        if (c.Enchantment?.Props != null)
        {
            foreach (string ep in ExtractSortedProps(c.Enchantment.Props))
                props.Add($"ench.{ep}");
            props.Sort(StringComparer.Ordinal);
        }
        return new CardStamp(c.Id?.Entry ?? "", c.CurrentUpgradeLevel, c.Enchantment?.Id?.Entry,
            c.Enchantment?.Amount ?? 0, props, c.FloorAddedToDeck);
    }

    internal static StateSnapshot BuildStateSnapshot(RunState state, Player player)
    {
        SerializablePlayer sp = player.ToSerializable();
        GameVersionStamp ver = BuildGameVersionStamp();
        var deck = sp.Deck.Select(StampCard).ToList();

        var relics = sp.Relics.Select(r => new RelicStamp(
            r.Id?.Entry ?? "",
            ExtractSortedProps(r.Props),
            r.FloorAddedToDeck)).ToList();

        var potions = sp.Potions.Select(p => new PotionStamp(p.Id?.Entry ?? "", p.SlotIndex)).ToList();

        var modifiers = state.Modifiers.Select(m => m.Id.Entry).ToList();

        return StateSnapshotHasher.CreateWithHashes(
            ver,
            sp.CharacterId?.Entry ?? "",
            state.AscensionLevel,
            state.GameMode.ToString(),
            modifiers,
            sp.CurrentHp,
            sp.MaxHp,
            sp.MaxEnergy,
            sp.BaseOrbSlotCount,
            sp.MaxPotionSlotCount,
            deck,
            relics,
            potions) with { Gold = sp.Gold };
    }

    internal static SandboxRunSummary RecordSandboxTrial(
        RunState? realState,
        Player? realPlayer,
        bool realShouldSave,
        SandboxScenario scenario,
        SandboxPreparedState prep,
        StateSnapshot effectiveState,
        SandboxRunSummary summary)
    {
        string timestamp = DateTimeOffset.UtcNow.ToString("O");
        string encounterId = scenario.EffectiveEncounterId;
        int floor = scenario.OriginFloor > 0 ? scenario.OriginFloor : prep.SandboxState.TotalFloor;
        string trialId = CreateTrialId();
        StateSnapshot? originState = scenario.IsPostFightRefight ? effectiveState :
            (realState != null && realPlayer != null ? BuildStateSnapshot(realState, realPlayer) : null);
        int? beforeChoiceHp = scenario.OverrideStartHp ?? originState?.CurrentHp;
        TrialSourceKind sourceKind = scenario.IsStatsModeAttempt
            ? TrialSourceKind.StatsModeAttempt
            : scenario.IsPostFightRefight
                ? (scenario.PreserveRealSeed ? TrialSourceKind.PostFightSameSeed : TrialSourceKind.PostFightRefight)
                : (scenario.IsWhatIf ? TrialSourceKind.WhatIfSim : TrialSourceKind.StagingPractice);

        try
        {
            if (scenario.Historical == null && ShouldPersist(null, realShouldSave))
            {
                RunState idState = realState ?? prep.SandboxState;
                Player idPlayer = realPlayer ?? prep.SandboxPlayer;
                string actId = prep.SandboxState.Act.Id.Entry;

                var record = new TrialRecord(
                    StateSnapshotHasher.CurrentSchemaVersion,
                    trialId,
                    timestamp,
                    IsReal: false,
                    SourceKind: sourceKind,
                    StateId: effectiveState.StateId,
                    OriginStateId: originState?.StateId,
                    AppliedMutations: prep.AppliedMutationNotes.ToList(),
                    RunId: ComputeRunId(idState, idPlayer),
                    RealSeed: idState.Rng.StringSeed,
                    ActId: actId,
                    ActIndex: prep.SandboxState.CurrentActIndex,
                    Floor: floor,
                    ActFloor: idState.ActFloor,
                    Gold: prep.PreStartGold,
                    RoomType: scenario.RoomKind.ToString(),
                    EncounterId: encounterId,
                    EncounterName: summary.TargetName,
                    CandidateLabel: summary.CandidateLabel,
                    AltSeed: summary.AltSeed,
                    HasOutcome: true,
                    Outcome: summary.Outcome,
                    TurnsTaken: summary.TurnsTaken,
                    StartHp: summary.StartHp,
                    StartMaxHp: summary.StartMaxHp,
                    EndHpBeforePostCombatHeals: summary.EndHpBeforePostCombatHeals,
                    EndHpFinal: summary.EndHpFinal,
                    EndMaxHp: summary.EndMaxHp,
                    GoldDelta: summary.GoldDelta,
                    PotionsUsed: summary.PotionsUsed.ToList(),
                    PotionsGained: summary.PotionsGained.ToList(),
                    DeckChanges: summary.DeckChanges.ToList(),
                    RelicCounterChanges: summary.RelicCounterChanges.ToList(),
                    RemainingEnemiesSummary: summary.RemainingEnemiesSummary,
                    CardsStolen: summary.StolenCards.ToList(),
                    IsCancelled: summary.IsCancelledEffective,
                    ReusePracticeSeed: scenario.ReusePracticeSeed,
                    BeforeChoiceHp: beforeChoiceHp,
                    OriginGold: originState?.Gold,
                    ParentTrialId: scenario.ParentTrialId,
                    TestPotionKey: scenario.TestPotionKey,
                    Reward: scenario.Reward);

                Store.RecordTrial(effectiveState, record, originState);
            }
        }
        catch (Exception ex)
        {
            ModRuntime.Disable("RunStateRecorder.RecordSandboxTrial", ex);
        }

        return summary with
        {
            IsReal = false,
            SourceFloor = floor,
            RecordedAtUtc = timestamp,
            EncounterId = encounterId,
            TrialId = trialId,
            SourceKind = sourceKind,
            EffectiveStateId = effectiveState.StateId,
            StartGold = prep.PreStartGold,
            IsSameSeedReplay = scenario.PreserveRealSeed,
            ReusePracticeSeed = scenario.ReusePracticeSeed,
            BeforeChoiceHp = beforeChoiceHp,
            OriginStateId = originState?.StateId,
            OriginGold = originState?.Gold,
            ParentTrialId = scenario.ParentTrialId,
            TestPotionKey = scenario.TestPotionKey,
            Reward = scenario.Reward,
            EffectiveDeckRelicHash = effectiveState.DeckRelicHash,
        };
    }

    internal static void SetTrialCancelled(string? trialId, bool isCancelled)
    {
        if (!ModRuntime.Enabled || string.IsNullOrEmpty(trialId))
            return;
        try
        {
            Store.SetTrialCancelled(trialId, isCancelled);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable("RunStateRecorder.SetTrialCancelled", ex);
        }
    }

    private static void OnRealRoomEntered()
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox)
            return;

        try
        {
            RunManager? rm = RunManager.Instance;
            RunState? state = rm?.DebugOnlyGetState();
            if (rm == null || state == null ||
                !TrialRecordingPolicy.AllowsRun(rm.IsSingleplayerOrFakeMultiplayer, state.Players.Count, rm.DailyTime.HasValue))
                return;

            AbstractRoom? room = state.CurrentRoom;
            if (room == null || room is MapRoom || room is CombatRoom)
                return;

            Staging.PostCombatDebriefHost.ClearActive();
            if (!ShouldPersist(rm))
                return;

            Player? me = LocalContext.GetMe(state);
            if (me == null)
                return;

            StateSnapshot snap = BuildStateSnapshot(state, me);
            string encounterId = room is EventRoom er ? er.CanonicalEvent.Id.Entry : room.RoomType.ToString();
            string encounterName = room is EventRoom er2
                ? GuideResolver.SafeLocText(er2.CanonicalEvent.Title, er2.CanonicalEvent.Id.Entry)
                : room.RoomType.ToString();

            var record = new TrialRecord(
                StateSnapshotHasher.CurrentSchemaVersion,
                CreateTrialId(),
                DateTimeOffset.UtcNow.ToString("O"),
                IsReal: true,
                SourceKind: TrialSourceKind.RealRoomEntry,
                StateId: snap.StateId,
                OriginStateId: null,
                AppliedMutations: new List<string>(),
                RunId: ComputeRunId(state, me),
                RealSeed: state.Rng.StringSeed,
                ActId: state.Act.CanonicalInstance.Id.Entry,
                ActIndex: state.CurrentActIndex,
                Floor: state.TotalFloor,
                ActFloor: state.ActFloor,
                Gold: me.Gold,
                RoomType: room.RoomType.ToString(),
                EncounterId: encounterId,
                EncounterName: encounterName,
                CandidateLabel: "Real Play",
                AltSeed: state.Rng.StringSeed,
                HasOutcome: false,
                Outcome: SandboxOutcome.Completed,
                TurnsTaken: 0,
                StartHp: me.Creature.CurrentHp,
                StartMaxHp: me.Creature.MaxHp,
                EndHpBeforePostCombatHeals: me.Creature.CurrentHp,
                EndHpFinal: me.Creature.CurrentHp,
                EndMaxHp: me.Creature.MaxHp,
                GoldDelta: 0,
                PotionsUsed: new List<string>(),
                PotionsGained: new List<string>(),
                DeckChanges: new List<string>(),
                RelicCounterChanges: new List<string>(),
                RemainingEnemiesSummary: "");

            Store.RecordTrial(snap, record);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable("RunStateRecorder.OnRealRoomEntered", ex);
        }
    }

    private static void OnRealRoomExited()
    {
        if (!SandboxSession.IsInSandbox)
            _pendingCombat = null;
    }

    private static void OnRealCombatSetUp(CombatState combatState)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox)
            return;

        try
        {
            _pendingCombat = null;
            RunManager? rm = RunManager.Instance;
            RunState? state = rm?.DebugOnlyGetState();
            if (rm == null || state == null ||
                !TrialRecordingPolicy.AllowsRun(rm.IsSingleplayerOrFakeMultiplayer, state.Players.Count, rm.DailyTime.HasValue))
                return;

            Staging.PostCombatDebriefHost.OnRealCombatStarting();
            Player? me = LocalContext.GetMe(state);
            EncounterModel? enc = combatState.Encounter ?? (state.CurrentRoom as CombatRoom)?.Encounter;
            if (me == null || enc == null)
                return;

            StateSnapshot startSnap = BuildStateSnapshot(state, me);
            if (ShouldPersist(rm))
                Store.RecordState(startSnap);

            decimal realMult = Sandbox.SpecialFightSession.IsRealCombatWeight && Sandbox.SpecialFightSession.Owns(enc)
                ? Sandbox.SpecialFightSession.ActiveEnemyHpMultiplier
                : 1m;
            string encId = SpecialFightLogic.BuildEncounterKey(new[] { enc.Id.Entry }, realMult);
            string baseName = GuideResolver.SafeLocText(enc.Title, enc.Id.Entry);
            string encName = SpecialFightLogic.FormatTargetName(new[] { baseName }, realMult);
            var prePotions = me.PotionSlots.Where(p => p != null).Select(p => p!.Id.Entry).ToList();
            var preDeck = SandboxSanitizer.CountDeckEntries(me);
            var preRelics = SandboxSanitizer.CaptureRelicAmounts(me);
            PlayerMapPointHistoryEntry? hist = SandboxSanitizer.TryGetPlayerHistoryEntry(state, me);

            _pendingCombat = new PendingRealCombat(
                startSnap,
                ComputeRunId(state, me),
                state.Rng.StringSeed,
                state.Act.CanonicalInstance.Id.Entry,
                state.CurrentActIndex,
                state.TotalFloor,
                state.ActFloor,
                me.Gold,
                (state.CurrentRoom?.RoomType ?? enc.RoomType).ToString(),
                encId,
                encName,
                prePotions,
                preDeck,
                preRelics,
                hist?.CardsRemoved.Count ?? 0,
                hist?.StolenLoot ?? 0);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable("RunStateRecorder.OnRealCombatSetUp", ex);
        }
    }

    private static void OnRealCombatWon(CombatRoom room) => FinishRealCombat(room, SandboxOutcome.Victory);

    private static void OnRealCombatEnded(CombatRoom room)
    {
        if (_pendingCombat != null)
            FinishRealCombat(room, SandboxOutcome.Defeat);
    }

    private static void FinishRealCombat(CombatRoom room, SandboxOutcome outcome)
    {
        PendingRealCombat? pending = _pendingCombat;
        _pendingCombat = null;
        if (pending == null || !ModRuntime.Enabled || SandboxSession.IsInSandbox)
            return;

        try
        {
            RunManager? rm = RunManager.Instance;
            RunState? state = rm?.DebugOnlyGetState();
            if (rm == null || state == null ||
                !TrialRecordingPolicy.AllowsRun(rm.IsSingleplayerOrFakeMultiplayer, state.Players.Count, rm.DailyTime.HasValue))
                return;

            Player? me = LocalContext.GetMe(state);
            if (me == null)
                return;

            int turns = me.PlayerCombatState?.TurnNumber ?? Math.Max(0, room.CombatState?.RoundNumber ?? 0);
            SandboxRunSummary summary = CombatDiffHelper.BuildOutcomeSummary(
                pending.RealSeed,
                "Real Play",
                pending.EncounterName,
                pending.EncounterId,
                outcome,
                turns,
                pending.StartState.CurrentHp,
                pending.StartState.MaxHp,
                pending.PreHealHp,
                pending.Gold,
                pending.PreStartPotions,
                pending.PreStartDeckCounts,
                pending.PreStartRelicAmounts,
                Array.Empty<string>(),
                me,
                room.CombatState,
                isReal: true,
                sourceFloor: pending.Floor,
                combatRoom: room,
                runState: state,
                preStartRemovedCardsCount: pending.PreStartRemovedCardsCount,
                preStartStolenLoot: pending.PreStartStolenLoot) with
            {
                SourceKind = TrialSourceKind.RealCombat,
                EffectiveStateId = pending.StartState.StateId,
                StartGold = pending.Gold,
                TrialId = CreateTrialId(),
                RecordedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
            };

            if (ShouldPersist(rm))
            {
                var record = new TrialRecord(
                    StateSnapshotHasher.CurrentSchemaVersion,
                    summary.TrialId!,
                    summary.RecordedAtUtc!,
                    IsReal: true,
                    SourceKind: TrialSourceKind.RealCombat,
                    StateId: pending.StartState.StateId,
                    OriginStateId: null,
                    AppliedMutations: new List<string>(),
                    RunId: pending.RunId,
                    RealSeed: pending.RealSeed,
                    ActId: pending.ActId,
                    ActIndex: pending.ActIndex,
                    Floor: pending.Floor,
                    ActFloor: pending.ActFloor,
                    Gold: pending.Gold,
                    RoomType: pending.RoomType,
                    EncounterId: pending.EncounterId,
                    EncounterName: pending.EncounterName,
                    CandidateLabel: "Real Play",
                    AltSeed: pending.RealSeed,
                    HasOutcome: true,
                    Outcome: summary.Outcome,
                    TurnsTaken: summary.TurnsTaken,
                    StartHp: summary.StartHp,
                    StartMaxHp: summary.StartMaxHp,
                    EndHpBeforePostCombatHeals: summary.EndHpBeforePostCombatHeals,
                    EndHpFinal: summary.EndHpFinal,
                    EndMaxHp: summary.EndMaxHp,
                    GoldDelta: summary.GoldDelta,
                    PotionsUsed: summary.PotionsUsed.ToList(),
                    PotionsGained: summary.PotionsGained.ToList(),
                    DeckChanges: summary.DeckChanges.ToList(),
                    RelicCounterChanges: summary.RelicCounterChanges.ToList(),
                    RemainingEnemiesSummary: summary.RemainingEnemiesSummary,
                    CardsStolen: summary.StolenCards.ToList(),
                    IsCancelled: false);

                Store.RecordTrial(pending.StartState, record);
            }

            Sandbox.SpecialFightSession.ClearRealCombat();
            Refight.RefightController.OnRealCombatFinished(pending.EncounterId, summary);
            Staging.PostCombatDebriefHost.OnRealCombatFinished(pending.EncounterId, summary);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable("RunStateRecorder.FinishRealCombat", ex);
        }
    }

    private static List<string> ExtractSortedProps(SavedProperties? props)
    {
        var list = new List<string>();
        if (props == null)
            return list;

        if (props.ints != null)
            foreach (var p in props.ints) list.Add($"{p.name}={p.value.ToString(CultureInfo.InvariantCulture)}");
        if (props.bools != null)
            foreach (var p in props.bools) list.Add($"{p.name}={(p.value ? "1" : "0")}");
        if (props.strings != null)
            foreach (var p in props.strings) list.Add($"{p.name}={p.value}");
        if (props.intArrays != null)
            foreach (var p in props.intArrays) list.Add($"{p.name}=[{string.Join(",", p.value)}]");
        if (props.modelIds != null)
            foreach (var p in props.modelIds) list.Add($"{p.name}={p.value.Entry}");
        if (props.cards != null)
            foreach (var p in props.cards) list.Add($"{p.name}={p.value.Id?.Entry ?? ""}(u{p.value.CurrentUpgradeLevel})");
        if (props.cardArrays != null)
            foreach (var p in props.cardArrays) list.Add($"{p.name}=[{string.Join(",", p.value.Select(c => $"{c.Id?.Entry ?? ""}(u{c.CurrentUpgradeLevel})"))}]");

        list.Sort(StringComparer.Ordinal);
        return list;
    }

    private static readonly System.Reflection.FieldInfo StartTimeField =
        Reflect.Field(typeof(RunManager), "_startTime");

    // STS2 preserves this timestamp on reload and when loading a detached practice run.
    internal static long RunStartSeconds => (long)StartTimeField.GetValue(RunManager.Instance)!;

    internal static string ComputeRunId(RunState state, Player player) =>
        $"{SeedGroupId(state, player)}_{RunStartSeconds.ToString(CultureInfo.InvariantCulture)}";

    internal static string SeedGroupId(RunState state, Player player)
    {
        string raw = $"{state.Rng.StringSeed}|{player.Character.Id.Entry}|{state.AscensionLevel}|{state.GameMode}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return $"run_{Convert.ToHexString(hash)[..12].ToLowerInvariant()}";
    }

    internal static string SeedGroupId(MegaCrit.Sts2.Core.Saves.SerializableRun save)
    {
        string seed = save.SerializableRng?.Seed ?? "";
        string charId = save.Players.Count > 0 ? (save.Players[0].CharacterId?.Entry ?? "") : "";
        string raw = $"{seed}|{charId}|{save.Ascension}|{save.GameMode}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return $"run_{Convert.ToHexString(hash)[..12].ToLowerInvariant()}";
    }

    private static string CreateTrialId() =>
        $"tr_{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid().ToString("N")[..8]}";
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Save;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;
using TrainMode.UI;

namespace TrainMode.StatsMode;

internal readonly record struct EffectiveCombatConfig(bool UseDoubleFight, decimal HpMultiplier);

/// <summary>
/// Owns Stats Mode run lifecycle: Character Select & start-of-run configuration,
/// per-run persistence (including resumable pending paired combats) in
/// user://trainmode_store/stats_mode_runs.json, HUD badge, always-on enemy HP weight,
/// and Easy (Best of 2) / Hard (Worst of 2) paired-fight execution and commitment.
/// </summary>
internal static class StatsModeController
{
    private const string HudBadgeName = "TrainModeStatsModeBadge";

    private static readonly MethodInfo SetShouldSaveMethod =
        Reflect.PropertySetter(typeof(RunManager), "ShouldSave");

    private static readonly object StoreGate = new();
    private static StatsModeStore? _store;

    private static bool _initialized;
    private static bool _pendingNewRunPrompt;
    private static bool _hasExplicitCharSelectConfig;
    private static bool _isCommittingOutcome;
    private static bool _isRunningDoubleFight;
    private static StatsModeRunRecord? _activeRecord;
    private static StatsModeRunConfig _upcomingConfig = StatsModeRunConfig.Default;

    private static PanelContainer? _hudBadge;
    private static Label? _hudBadgeLabel;
    private static NGlobalUi? _mountedGlobalUi;
    private static Action? _resizeHandler;

    internal static event Action? UpcomingConfigChanged;

    internal static StatsModeStore Store
    {
        get
        {
            lock (StoreGate)
            {
                string dir = RunStateRecorder.Store.DirectoryPath;
                if (_store == null || !string.Equals(_store.DirectoryPath, dir, StringComparison.Ordinal))
                    _store = new StatsModeStore(dir);
                return _store;
            }
        }
    }

    internal static StatsModeRunConfig ActiveConfig => _activeRecord?.Config ?? StatsModeRunConfig.Default;
    internal static StatsModeRunConfig UpcomingConfig => _upcomingConfig;
    internal static StatsModeRunRecord? ActiveRecord => _activeRecord;
    internal static bool IsRunningDoubleFight => _isRunningDoubleFight;
    internal static bool IsCommittingOutcome => _isCommittingOutcome;

    internal static void SetUpcomingConfigFromCharSelect(StatsModeRunConfig config)
    {
        _upcomingConfig = config;
        _hasExplicitCharSelectConfig = true;
        UpcomingConfigChanged?.Invoke();
    }

    internal static EffectiveCombatConfig GetEffectiveCombatConfig(RoomType roomType)
    {
        bool isElite = roomType == RoomType.Elite;
        bool isBoss = roomType == RoomType.Boss;
        StatsModeRunConfig cfg = ActiveConfig;
        return new EffectiveCombatConfig(
            UseDoubleFight: cfg.AppliesDoubleFight(isElite, isBoss),
            HpMultiplier: cfg.EffectiveHpMultiplier(isElite, isBoss));
    }

    internal static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        ActiveScreenContext.Instance.Updated += RefreshHudBadge;
        CombatManager.Instance.CombatEnded += OnCombatEnded;
        ModRuntime.Disabled += Cleanup;
    }

    private static void OnCombatEnded(CombatRoom _)
    {
        if (!SandboxSession.BlockPersistence)
            SpecialFightSession.ClearRealCombat();
    }

    internal static void Cleanup()
    {
        _pendingNewRunPrompt = false;
        _isCommittingOutcome = false;
        _isRunningDoubleFight = false;
        _activeRecord = null;
        SpecialFightSession.ClearRealCombat();

        if (NStatsModeSetupScreen.ActiveScreen != null && GodotObject.IsInstanceValid(NStatsModeSetupScreen.ActiveScreen))
            NOverlayStack.Instance?.Remove(NStatsModeSetupScreen.ActiveScreen);
        if (NStatsModeResolutionScreen.ActiveScreen != null && GodotObject.IsInstanceValid(NStatsModeResolutionScreen.ActiveScreen))
            NOverlayStack.Instance?.Remove(NStatsModeResolutionScreen.ActiveScreen);

        DetachHudBadge();
    }

    internal static bool IsCurrentRunModified()
    {
        if (_activeRecord?.Config.IsModified == true)
            return true;
        RunState? state = RunManager.Instance?.DebugOnlyGetState();
        if (state == null || state.Players.Count != 1)
            return false;
        Player? me = LocalContext.GetMe(state) ?? state.Players[0];
        return Store.IsModifiedRun(RunStateRecorder.SeedGroupId(state, me), RunStateRecorder.RunStartSeconds);
    }

    internal static bool IsRunModified(SerializableRun? save)
    {
        if (save == null || save.Players.Count != 1)
            return false;
        return Store.IsModifiedRun(RunStateRecorder.SeedGroupId(save), save.StartTime);
    }

    internal static void OnNewSingleplayerRunSetUp(RunManager rm, RunState state, DateTimeOffset? dailyTime)
    {
        if (!ModRuntime.Enabled || SandboxSession.BlockPersistence || _isCommittingOutcome)
            return;

        _activeRecord = null;
        SpecialFightSession.ClearRealCombat();
        DetachHudBadge();

        if (dailyTime.HasValue || state.Players.Count != 1)
        {
            _pendingNewRunPrompt = false;
            return;
        }

        // If configured explicitly on Character Select, apply immediately with no Act 1 interruption.
        if (_hasExplicitCharSelectConfig)
        {
            _hasExplicitCharSelectConfig = false;
            _pendingNewRunPrompt = false;
            ApplyRunConfig(state, _upcomingConfig);
            return;
        }

        _pendingNewRunPrompt = TrainModeConfig.StatsModeEnabled;
    }

    internal static void OnSavedSingleplayerRunLoaded(RunState state, SerializableRun save)
    {
        if (!ModRuntime.Enabled || SandboxSession.BlockPersistence)
            return;

        _pendingNewRunPrompt = false;
        SpecialFightSession.ClearRealCombat();
        if (_isCommittingOutcome)
            return;

        _activeRecord = null;
        if (save.DailyTime.HasValue || state.Players.Count != 1)
        {
            DetachHudBadge();
            return;
        }

        StatsModeRunRecord? saved = Store.Find(RunStateRecorder.SeedGroupId(save), save.StartTime);
        if (saved != null && saved.Config.IsModified)
        {
            _activeRecord = saved;
            Log.Info($"[TrainingMode] Restored Stats Mode run: {saved.Config.FormatBadgeText()} (fights={saved.FightsResolved})");
        }
        Callable.From(RefreshHudBadge).CallDeferred();
    }

    internal static void OnActEntered(int actIndex)
    {
        if (!ModRuntime.Enabled || SandboxSession.BlockPersistence || _isCommittingOutcome)
            return;

        Callable.From(RefreshHudBadge).CallDeferred();
        if (actIndex != 0 || !_pendingNewRunPrompt)
            return;

        _pendingNewRunPrompt = false;
        Callable.From(OpenSetupOverlayIfEligible).CallDeferred();
    }

    internal static void OnRunCleanedUp()
    {
        if (SandboxSession.BlockPersistence || _isCommittingOutcome)
            return;
        _pendingNewRunPrompt = false;
        SpecialFightSession.ClearRealCombat();
        _activeRecord = null;
        DetachHudBadge();
    }

    internal static void OpenSetupOverlayIfEligible()
    {
        if (!ModRuntime.Enabled || SandboxSession.BlockPersistence || !TrainModeConfig.StatsModeEnabled)
            return;
        RunManager? rm = RunManager.Instance;
        RunState? state = rm?.DebugOnlyGetState();
        if (rm == null || state == null || !rm.IsSingleplayerOrFakeMultiplayer || rm.DailyTime.HasValue || state.Players.Count != 1)
            return;

        StatsModeRunConfig initial = _upcomingConfig.IsModified
            ? _upcomingConfig
            : new StatsModeRunConfig(StatsFightRule.BestOf2, 1m);
        NStatsModeSetupScreen.Open(initial, (confirmed, config) =>
        {
            if (!confirmed)
                return;
            if (!ReferenceEquals(RunManager.Instance?.DebugOnlyGetState(), state))
                return;
            ApplyRunConfig(state, config);
        });
    }

    internal static void ApplyRunConfig(RunState state, StatsModeRunConfig config)
    {
        if (config.IsModified)
            _upcomingConfig = config;

        Player? me = LocalContext.GetMe(state) ?? state.Players.FirstOrDefault();
        if (me == null)
            return;

        string seedGroup = RunStateRecorder.SeedGroupId(state, me);
        long startSeconds = RunStateRecorder.RunStartSeconds;
        var record = new StatsModeRunRecord(
            SeedGroupId: seedGroup,
            RunStartSeconds: startSeconds,
            FightRule: config.FightRule,
            EnemyHpMultiplier: config.EnemyHpMultiplier,
            PairScope: config.PairScope,
            WeightScope: config.WeightScope);

        _activeRecord = record;
        if (config.IsModified)
        {
            Store.Upsert(record);
            Log.Info($"[TrainingMode] Stats Mode active for run: {config.FormatBadgeText()}");
        }
        else
        {
            Log.Info("[TrainingMode] Stats Mode: Standard run selected");
        }
        RefreshHudBadge();
    }

    internal static bool ShouldRunDoubleFight(RunManager rm, CombatRoom room)
    {
        if (!ModRuntime.Enabled || SandboxSession.BlockPersistence || _isRunningDoubleFight || _isCommittingOutcome)
            return false;
        if (room.IsPreFinished || !GetEffectiveCombatConfig(room.RoomType).UseDoubleFight)
            return false;
        if (!rm.IsSingleplayerOrFakeMultiplayer || rm.DailyTime.HasValue)
            return false;
        RunState? state = rm.DebugOnlyGetState();
        return state != null && state.Players.Count == 1;
    }

    internal static void PrepareRealCombatWeight(RunManager rm, CombatRoom room)
    {
        if (!ModRuntime.Enabled || SandboxSession.BlockPersistence || room.IsPreFinished)
            return;
        EffectiveCombatConfig eff = GetEffectiveCombatConfig(room.RoomType);
        if (!eff.UseDoubleFight && eff.HpMultiplier > 1m &&
            rm.IsSingleplayerOrFakeMultiplayer && !rm.DailyTime.HasValue)
        {
            SpecialFightSession.ActivateForRealCombat(eff.HpMultiplier, room.Encounter);
        }
        else
        {
            SpecialFightSession.ClearRealCombat();
        }
    }

    private static bool StillOwnsRun(RunManager rm, RunState expectedOwner) =>
        ModRuntime.Enabled && ReferenceEquals(rm.DebugOnlyGetState(), expectedOwner) &&
        NRun.Instance != null && GodotObject.IsInstanceValid(NRun.Instance);

    internal static async Task RunDoubleFightAsync(RunManager rm, CombatRoom room, AltSeedSession? staged)
    {
        RunState? state = rm.DebugOnlyGetState();
        if (state == null || state.Players.Count != 1)
            return;

        StatsModeRunConfig config = ActiveConfig;
        EffectiveCombatConfig eff = GetEffectiveCombatConfig(room.RoomType);
        if (!eff.UseDoubleFight)
            return;

        _isRunningDoubleFight = true;
        var combatTimer = Stopwatch.StartNew();
        try
        {
            bool realShouldSave = rm.ShouldSave;
            SerializableRun preCombatSave = rm.ToSave(null);
            string preCombatJson = SaveManager.ToJson(preCombatSave);
            string realSeed = state.Rng.StringSeed;

            EncounterModel canonical = room.Encounter.CanonicalInstance;
            SerializableRoom roomDescriptor = room.ToSerializable();
            string encName = GuideResolver.SafeLocText(canonical.Title, canonical.Id.Entry);
            string targetName = SpecialFightLogic.FormatTargetName(new[] { encName }, eff.HpMultiplier);
            string ruleShort = config.FightRule == StatsFightRule.BestOf2 ? "Easy · Best of 2" : "Hard · Worst of 2";
            string weightSuffix = eff.HpMultiplier > 1m
                ? $" · {SpecialFightLogic.FormatMultiplier(eff.HpMultiplier)} HP"
                : "";
            string combatKey = $"{state.TotalFloor}:{canonical.Id.Entry}";

            // Resume any persisted pending pair for this exact combat so reloads never reroll Fight 2.
            StatsPendingCombatRecord pending;
            if (_activeRecord?.PendingCombat is { } existing &&
                string.Equals(existing.CombatKey, combatKey, StringComparison.Ordinal))
            {
                pending = existing;
            }
            else
            {
                AltSeedSession seedSource = staged ?? new AltSeedSession(realSeed);
                pending = new StatsPendingCombatRecord(combatKey, seedSource.NextFreshSeed());
                PersistPending(pending);
            }

            NTransition? transition = NGame.Instance?.Transition;
            if (transition?.InTransition == true)
                await rm.FadeIn(showTransition: true);
            if (!StillOwnsRun(rm, state)) return;

            rm.ActionExecutor.Unpause();
            NMapScreen.Instance?.SetTravelEnabled(enabled: false);

            // Fight 1: Original seed (skip if already recorded before reload)
            StatsAttemptOutcome attempt1;
            if (pending.Attempt1 is { IsTerminalCombatOutcome: true } savedAttempt1)
            {
                attempt1 = savedAttempt1;
            }
            else
            {
                var scenario1 = new SandboxScenario
                {
                    RoomKind = SandboxRoomKind.Combat,
                    CanonicalEncounter = canonical,
                    EnemyHpMultiplier = eff.HpMultiplier,
                    AltSeed = realSeed,
                    CandidateLabel = $"Stats Mode · {ruleShort} (Fight 1)",
                    TargetName = targetName,
                    IsWhatIf = false,
                    OriginFloor = state.TotalFloor,
                    BaseSaveJsonOverride = preCombatJson,
                    PreserveRealSeed = true,
                    PreserveWorldState = true,
                    CombatRoomDescriptor = roomDescriptor,
                    ParentEventIdOverride = room.ParentEventId,
                    ShouldResumeParentEventOverride = room.ShouldResumeParentEventAfterCombat,
                    CapturePostCombatSave = true,
                    IsStatsModeAttempt = true,
                    StatsModeBannerText = $"Stats · {ruleShort} · Fight 1/2 (Original seed){weightSuffix}",
                };

                (SandboxRunSummary summary1, string? postSave1, bool abandon1) =
                    await DetachedSandboxRunner.RunWithSnapshotAsync(scenario1);
                if (abandon1)
                {
                    if (StillOwnsRun(rm, state))
                        rm.Abandon();
                    return;
                }
                if (summary1.Outcome == SandboxOutcome.Cancelled || !StillOwnsRun(rm, state))
                    return;

                attempt1 = new StatsAttemptOutcome(
                    AttemptNumber: 1,
                    Seed: realSeed,
                    IsOriginalSeed: true,
                    Outcome: summary1.Outcome,
                    StartHp: summary1.StartHp,
                    EndHpFinal: summary1.EndHpFinal,
                    EndMaxHp: summary1.EndMaxHp,
                    TurnsTaken: summary1.TurnsTaken,
                    PotionsUsedCount: summary1.PotionsUsed.Count,
                    PostCombatSaveJson: postSave1,
                    Summary: summary1);
                pending = pending with { Attempt1 = attempt1 };
                PersistPending(pending);
            }

            // Fight 2: Fresh random seed (both Easy and Hard always play both fights)
            StatsAttemptOutcome attempt2;
            if (pending.Attempt2 is { IsTerminalCombatOutcome: true } savedAttempt2)
            {
                attempt2 = savedAttempt2;
            }
            else
            {
                if (!TrainModeConfig.StatsModeCompactIntermission)
                {
                    bool proceedFight2 = await NStatsModeResolutionScreen.ShowBetweenFightsAsync(config, encName, attempt1);
                    if (!proceedFight2 || !StillOwnsRun(rm, state))
                        return;
                }

                string fight1Tag = attempt1.IsVictory
                    ? $"Fight 1: {attempt1.EndHpFinal}/{attempt1.EndMaxHp} HP"
                    : "Fight 1: Defeat";
                var scenario2 = new SandboxScenario
                {
                    RoomKind = SandboxRoomKind.Combat,
                    CanonicalEncounter = canonical,
                    EnemyHpMultiplier = eff.HpMultiplier,
                    AltSeed = pending.FreshSeed,
                    CandidateLabel = $"Stats Mode · {ruleShort} (Fight 2)",
                    TargetName = targetName,
                    IsWhatIf = false,
                    OriginFloor = state.TotalFloor,
                    BaseSaveJsonOverride = preCombatJson,
                    PreserveRealSeed = false,
                    PreserveWorldState = true,
                    CombatRoomDescriptor = roomDescriptor,
                    ParentEventIdOverride = room.ParentEventId,
                    ShouldResumeParentEventOverride = room.ShouldResumeParentEventAfterCombat,
                    CapturePostCombatSave = true,
                    IsStatsModeAttempt = true,
                    StatsModeBannerText = $"Stats · {ruleShort} · Fight 2/2 (Fresh seed · {fight1Tag}){weightSuffix}",
                };

                (SandboxRunSummary summary2, string? postSave2, bool abandon2) =
                    await DetachedSandboxRunner.RunWithSnapshotAsync(scenario2);
                if (abandon2)
                {
                    if (StillOwnsRun(rm, state))
                        rm.Abandon();
                    return;
                }
                if (summary2.Outcome == SandboxOutcome.Cancelled || !StillOwnsRun(rm, state))
                    return;

                attempt2 = new StatsAttemptOutcome(
                    AttemptNumber: 2,
                    Seed: pending.FreshSeed,
                    IsOriginalSeed: false,
                    Outcome: summary2.Outcome,
                    StartHp: summary2.StartHp,
                    EndHpFinal: summary2.EndHpFinal,
                    EndMaxHp: summary2.EndMaxHp,
                    TurnsTaken: summary2.TurnsTaken,
                    PotionsUsedCount: summary2.PotionsUsed.Count,
                    PostCombatSaveJson: postSave2,
                    Summary: summary2);
                pending = pending with { Attempt2 = attempt2 };
                PersistPending(pending);
            }

            StatsFightResolution resolution = StatsModeLogic.ResolvePair(config.FightRule, attempt1, attempt2);
            string destinationLabel = resolution.ShouldEndRunInDefeat
                ? "Run summary"
                : room.Encounter.ShouldGiveRewards
                    ? "Rewards"
                    : "Continue";

            bool confirmed = await NStatsModeResolutionScreen.ShowResolutionAsync(
                config, encName, resolution, destinationLabel);
            if (!confirmed || !StillOwnsRun(rm, state))
                return;

            // Record resolution idempotently right before committing the authoritative outcome.
            if (_activeRecord != null)
            {
                _activeRecord = StatsModeLogic.ApplyResolution(_activeRecord, combatKey, resolution);
                Store.Upsert(_activeRecord);
                RefreshHudBadge();
            }

            long elapsedSeconds = Math.Max(0L, (long)Math.Round(combatTimer.Elapsed.TotalSeconds));
            if (resolution.ShouldEndRunInDefeat)
            {
                CommitDefeat(rm, state, resolution.Chosen);
            }
            else
            {
                string chosenJson = resolution.Chosen.PostCombatSaveJson
                    ?? throw new InvalidOperationException("Stats Mode victory is missing its post-combat save snapshot.");
                string rngSourceJson = attempt1.IsVictory && !string.IsNullOrEmpty(attempt1.PostCombatSaveJson)
                    ? attempt1.PostCombatSaveJson!
                    : preCombatJson;
                RunState newState = await CommitVictorySnapshotAsync(
                    rm, preCombatSave, chosenJson, rngSourceJson, elapsedSeconds, realShouldSave);
                Refight.RefightController.BindAfterStatsResolution(
                    newState,
                    realSeed,
                    state.TotalFloor,
                    canonical,
                    encName,
                    room.ParentEventId,
                    room.ShouldResumeParentEventAfterCombat,
                    preCombatJson,
                    eff.HpMultiplier,
                    staged,
                    resolution);
            }
        }
        finally
        {
            _isRunningDoubleFight = false;
        }
    }

    private static void PersistPending(StatsPendingCombatRecord pending)
    {
        if (_activeRecord == null)
            return;
        _activeRecord = _activeRecord with { PendingCombat = pending };
        Store.Upsert(_activeRecord);
    }

    private static void CommitDefeat(RunManager rm, RunState state, StatsAttemptOutcome losingAttempt)
    {
        Player? me = LocalContext.GetMe(state) ?? state.Players.FirstOrDefault();
        if (me != null && me.Creature.CurrentHp > 0)
            me.Creature.SetCurrentHpInternal(0);

        if (state.CurrentMapPointHistoryEntry?.Rooms.Count > 0)
            state.CurrentMapPointHistoryEntry.Rooms[^1].TurnsTaken = losingAttempt.TurnsTaken;

        if (TestMode.IsOff && NRun.Instance != null)
        {
            NRun.Instance.RunMusicController.StopMusic();
            NAudioManager.Instance?.PlayMusic("event:/temp/sfx/game_over");
        }

        if (!rm.HasRunEnded)
        {
            PostRunProgressUpdateResult result = rm.OnEnded(isVictory: false);
            NRun.Instance?.ShowGameOverScreen(result);
        }
    }

    private static async Task<RunState> CommitVictorySnapshotAsync(
        RunManager rm,
        SerializableRun preCombatSave,
        string chosenSaveJson,
        string realSeedRngSourceJson,
        long elapsedSeconds,
        bool realShouldSave)
    {
        var chosenRead = SaveManager.FromJson<SerializableRun>(chosenSaveJson);
        if (!chosenRead.Success || chosenRead.SaveData == null)
            throw new InvalidOperationException($"Failed to decode Stats Mode victory snapshot: {chosenRead.Status}");
        SerializableRun chosenSave = chosenRead.SaveData;

        var rngRead = SaveManager.FromJson<SerializableRun>(realSeedRngSourceJson);
        if (!rngRead.Success || rngRead.SaveData == null)
            throw new InvalidOperationException($"Failed to decode Stats Mode RNG snapshot: {rngRead.Status}");
        SerializableRun rngSource = rngRead.SaveData;

        // Preserve the original run's world-generation state (RNG streams, shared relic bag,
        // and act room queues) while keeping the selected fight's player consequences.
        chosenSave.SerializableRng = rngSource.SerializableRng;
        chosenSave.SerializableSharedRelicGrabBag = preCombatSave.SerializableSharedRelicGrabBag;
        chosenSave.Acts = preCombatSave.Acts;
        if (chosenSave.Players.Count > 0 && rngSource.Players.Count > 0)
            chosenSave.Players[0].Rng = rngSource.Players[0].Rng;
        chosenSave.StartTime = preCombatSave.StartTime;
        chosenSave.RunTime = preCombatSave.RunTime + elapsedSeconds;
        chosenSave.NumReloads = preCombatSave.NumReloads;
        chosenSave.MapDrawings = preCombatSave.MapDrawings;

        _isCommittingOutcome = true;
        try
        {
            rm.CleanUp(graceful: true);
            RunState nextState = RunState.FromSerializable(chosenSave);
            await rm.SetUpSavedSingleplayer(nextState, chosenSave);
            SetShouldSaveMethod.Invoke(rm, new object[] { realShouldSave });

            NGame game = NGame.Instance ?? throw new InvalidOperationException("NGame.Instance is null.");
            await game.LoadRun(nextState, chosenSave.PreFinishedRoom);
            if (realShouldSave)
                await SaveManager.Instance.SaveRun(nextState.CurrentRoom);
            if (game.Transition?.InTransition == true)
                await game.Transition.FadeIn();
            return nextState;
        }
        finally
        {
            _isCommittingOutcome = false;
            Callable.From(RefreshHudBadge).CallDeferred();
        }
    }

    internal static void RefreshHudBadge()
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || !ActiveConfig.IsModified)
        {
            if (_hudBadge != null && GodotObject.IsInstanceValid(_hudBadge))
                _hudBadge.Visible = false;
            return;
        }

        NGlobalUi? globalUi = NRun.Instance?.GlobalUi;
        if (globalUi == null || !GodotObject.IsInstanceValid(globalUi))
        {
            DetachHudBadge();
            return;
        }

        EnsureHudBadge(globalUi);
        if (_hudBadge != null && GodotObject.IsInstanceValid(_hudBadge) && _hudBadgeLabel != null)
        {
            _hudBadgeLabel.Text = ActiveConfig.FormatBadgeText();
            _hudBadge.TooltipText = BuildHudTooltip();
            _hudBadge.Visible = true;
            PositionHudBadge(globalUi);
        }
    }

    private static string BuildHudTooltip()
    {
        StatsModeRunRecord? rec = _activeRecord;
        if (rec == null)
            return ActiveConfig.FormatBadgeText();
        var lines = new List<string>
        {
            $"Stats Mode — {StatsModeLogic.FormatRuleName(rec.FightRule)}",
        };
        if (rec.Config.UsesDoubleFight)
            lines.Add($"Paired fights scope: {StatsModeLogic.FormatScopeName(rec.PairScope)}");
        if (rec.EnemyHpMultiplier > 1m)
            lines.Add($"Enemy HP weight: {SpecialFightLogic.FormatMultiplierOptionLabel(rec.EnemyHpMultiplier)} ({StatsModeLogic.FormatScopeName(rec.WeightScope)})");
        if (rec.Config.UsesDoubleFight)
        {
            lines.Add($"Paired fights resolved: {rec.FightsResolved} (Fight 1 kept: {rec.KeptAttempt1}, Fight 2 kept: {rec.KeptAttempt2})");
            if (rec.DoubleVictories > 0)
                lines.Add($"HP difference across {rec.DoubleVictories} double victories: {StatsModeLogic.FormatSignedHp(rec.NetHpDeltaAcrossDoubleVictories)} HP");
            if (rec.DeathsSaved > 0)
                lines.Add($"Deaths avoided (Easy): {rec.DeathsSaved}");
            if (rec.DeathsCaused > 0)
                lines.Add($"Additional defeats (Hard): {rec.DeathsCaused}");
        }
        lines.Add("Ending HP determines the kept fight; remaining resources carry over. Vanilla progression paused.");
        return string.Join("\n", lines);
    }

    private static void EnsureHudBadge(NGlobalUi globalUi)
    {
        if (_hudBadge != null && GodotObject.IsInstanceValid(_hudBadge) && _mountedGlobalUi == globalUi)
            return;

        DetachHudBadge();
        _mountedGlobalUi = globalUi;

        _hudBadge = new PanelContainer
        {
            Name = HudBadgeName,
            ZIndex = 34,
            MouseFilter = Control.MouseFilterEnum.Pass,
        };
        _hudBadge.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.FrameBg, TrainModeStyle.Gold, borderWidth: 1, radius: 6, padH: 10, padV: 4));

        _hudBadgeLabel = new Label
        {
            Text = ActiveConfig.FormatBadgeText(),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(_hudBadgeLabel, TrainModeStyle.SizeMicro, TrainModeStyle.Gold, bold: true);
        _hudBadge.AddChild(_hudBadgeLabel);
        globalUi.AddChild(_hudBadge);

        _resizeHandler = () => PositionHudBadge(globalUi);
        globalUi.Resized += _resizeHandler;
        PositionHudBadge(globalUi);
    }

    private static void PositionHudBadge(NGlobalUi globalUi)
    {
        if (_hudBadge == null || !GodotObject.IsInstanceValid(_hudBadge) || !GodotObject.IsInstanceValid(globalUi))
            return;
        float topY = globalUi.TopBar != null && GodotObject.IsInstanceValid(globalUi.TopBar)
            ? globalUi.TopBar.GlobalPosition.Y + globalUi.TopBar.Size.Y + 8f
            : 78f;
        Vector2 min = _hudBadge.GetCombinedMinimumSize();
        _hudBadge.Size = min;
        _hudBadge.GlobalPosition = new Vector2(16f, topY);
    }

    private static void DetachHudBadge()
    {
        if (_mountedGlobalUi != null && GodotObject.IsInstanceValid(_mountedGlobalUi) && _resizeHandler != null)
            _mountedGlobalUi.Resized -= _resizeHandler;
        _mountedGlobalUi = null;
        _resizeHandler = null;
        if (_hudBadge != null && GodotObject.IsInstanceValid(_hudBadge))
            _hudBadge.QueueFreeSafely();
        _hudBadge = null;
        _hudBadgeLabel = null;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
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

/// <summary>
/// Owns Stats Mode run lifecycle: start-of-run option selection, per-run persistence in
/// user://trainmode_store/stats_mode_runs.json, HUD badge, always-on enemy HP weight,
/// and Best-of-2 / Worst-of-2 paired-fight execution and outcome commitment.
/// </summary>
internal static class StatsModeController
{
    private const string HudBadgeName = "TrainModeStatsModeBadge";

    private static readonly MethodInfo SetShouldSaveMethod =
        Reflect.PropertySetter(typeof(RunManager), "ShouldSave");

    private static readonly object StoreGate = new();
    private static StatsModeStore? _store;
    private static string? _overrideDir;

    private static bool _initialized;
    private static bool _pendingNewRunPrompt;
    private static bool _isCommittingOutcome;
    private static bool _isRunningDoubleFight;
    private static StatsModeRunRecord? _activeRecord;
    private static StatsModeRunConfig _lastSelectedConfig = new(StatsFightRule.BestOf2, 1m);

    private static PanelContainer? _hudBadge;
    private static Label? _hudBadgeLabel;
    private static NGlobalUi? _mountedGlobalUi;
    private static Action? _resizeHandler;

    internal static StatsModeStore Store
    {
        get
        {
            lock (StoreGate)
            {
                string dir = _overrideDir ?? RunStateRecorder.Store.DirectoryPath;
                if (_store == null || !string.Equals(_store.DirectoryPath, dir, StringComparison.Ordinal))
                    _store = new StatsModeStore(dir);
                return _store;
            }
        }
    }

    internal static StatsModeRunConfig ActiveConfig => _activeRecord?.Config ?? StatsModeRunConfig.Default;
    internal static StatsModeRunRecord? ActiveRecord => _activeRecord;
    internal static bool IsRunningDoubleFight => _isRunningDoubleFight;
    internal static bool IsCommittingOutcome => _isCommittingOutcome;

    internal static void SetStoreDirectoryForTesting(string directoryPath)
    {
        lock (StoreGate)
        {
            _overrideDir = directoryPath;
            _store = new StatsModeStore(directoryPath);
        }
    }

    internal static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        ActiveScreenContext.Instance.Updated += RefreshHudBadge;
        ModRuntime.Disabled += Cleanup;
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

        if (!TrainModeConfig.StatsModeEnabled || dailyTime.HasValue || state.Players.Count != 1)
        {
            _pendingNewRunPrompt = false;
            return;
        }

        _pendingNewRunPrompt = true;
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

    internal static void OnRunExiting()
    {
        _pendingNewRunPrompt = false;
        SpecialFightSession.ClearRealCombat();
        if (!_isCommittingOutcome)
            _activeRecord = null;
        _hudBadge = null;
        _hudBadgeLabel = null;
        _mountedGlobalUi = null;
        _resizeHandler = null;
    }

    internal static void OpenSetupOverlayIfEligible()
    {
        if (!ModRuntime.Enabled || SandboxSession.BlockPersistence || !TrainModeConfig.StatsModeEnabled)
            return;
        RunManager? rm = RunManager.Instance;
        RunState? state = rm?.DebugOnlyGetState();
        if (rm == null || state == null || !rm.IsSingleplayerOrFakeMultiplayer || rm.DailyTime.HasValue || state.Players.Count != 1)
            return;

        NStatsModeSetupScreen.Open(_lastSelectedConfig, config => ApplyRunConfig(state, config));
    }

    internal static void ApplyRunConfig(RunState state, StatsModeRunConfig config)
    {
        if (config.IsModified)
            _lastSelectedConfig = config;

        Player? me = LocalContext.GetMe(state) ?? state.Players.FirstOrDefault();
        if (me == null)
            return;

        string seedGroup = RunStateRecorder.SeedGroupId(state, me);
        long startSeconds = RunStateRecorder.RunStartSeconds;
        var record = new StatsModeRunRecord(
            SeedGroupId: seedGroup,
            RunStartSeconds: startSeconds,
            FightRule: config.FightRule,
            EnemyHpMultiplier: config.EnemyHpMultiplier);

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
        if (!ActiveConfig.UsesDoubleFight || room.IsPreFinished)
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
        if (!ActiveConfig.UsesDoubleFight && ActiveConfig.EnemyHpMultiplier > 1m &&
            rm.IsSingleplayerOrFakeMultiplayer && !rm.DailyTime.HasValue)
        {
            SpecialFightSession.ActivateForRealCombat(ActiveConfig.EnemyHpMultiplier, room.Encounter);
        }
        else
        {
            SpecialFightSession.ClearRealCombat();
        }
    }

    internal static async Task RunDoubleFightAsync(RunManager rm, CombatRoom room, AltSeedSession? staged)
    {
        RunState? state = rm.DebugOnlyGetState();
        if (state == null || state.Players.Count != 1)
            return;

        StatsModeRunConfig config = ActiveConfig;
        if (!config.UsesDoubleFight)
            return;

        _isRunningDoubleFight = true;
        try
        {
            bool realShouldSave = rm.ShouldSave;
            SerializableRun preCombatSave = rm.ToSave(null);
            string preCombatJson = SaveManager.ToJson(preCombatSave);
            string realSeed = state.Rng.StringSeed;

            AltSeedSession seedSource = staged ?? new AltSeedSession(realSeed);
            string freshSeed = seedSource.NextFreshSeed();

            EncounterModel canonical = room.Encounter.CanonicalInstance;
            string encName = GuideResolver.SafeLocText(canonical.Title, canonical.Id.Entry);
            string targetName = SpecialFightLogic.FormatTargetName(new[] { encName }, config.EnemyHpMultiplier);
            string ruleShort = config.FightRule == StatsFightRule.BestOf2 ? "Best of 2" : "Worst of 2";
            string weightSuffix = config.EnemyHpMultiplier > 1m
                ? $" · {SpecialFightLogic.FormatMultiplier(config.EnemyHpMultiplier)} HP"
                : "";

            NTransition? transition = NGame.Instance?.Transition;
            if (transition?.InTransition == true)
                await rm.FadeIn(showTransition: true);

            rm.ActionExecutor.Unpause();
            NMapScreen.Instance?.SetTravelEnabled(enabled: false);

            // Fight 1: Original seed
            var scenario1 = new SandboxScenario
            {
                RoomKind = SandboxRoomKind.Combat,
                CanonicalEncounter = canonical,
                EnemyHpMultiplier = config.EnemyHpMultiplier,
                AltSeed = realSeed,
                CandidateLabel = $"Stats Mode · {ruleShort} (Fight 1)",
                TargetName = targetName,
                IsWhatIf = false,
                OriginFloor = state.TotalFloor,
                BaseSaveJsonOverride = preCombatJson,
                PreserveRealSeed = true,
                ParentEventIdOverride = room.ParentEventId,
                ShouldResumeParentEventOverride = room.ShouldResumeParentEventAfterCombat,
                CapturePostCombatSave = true,
                IsStatsModeAttempt = true,
                StatsModeBannerText = $"Stats Mode · {ruleShort} · Fight 1 of 2 (Original seed){weightSuffix}",
            };

            (SandboxRunSummary summary1, string? postSave1) = await DetachedSandboxRunner.RunWithSnapshotAsync(scenario1);
            if (summary1.Outcome == SandboxOutcome.Cancelled || !ModRuntime.Enabled)
                return;

            var attempt1 = new StatsAttemptOutcome(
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

            StatsAttemptOutcome? attempt2 = null;
            if (StatsModeLogic.NeedsSecondFight(config.FightRule, attempt1.Outcome))
            {
                await NStatsModeResolutionScreen.ShowBetweenFightsAsync(config, encName, attempt1);
                if (!ModRuntime.Enabled || NRun.Instance == null || !GodotObject.IsInstanceValid(NRun.Instance))
                    return;

                var scenario2 = new SandboxScenario
                {
                    RoomKind = SandboxRoomKind.Combat,
                    CanonicalEncounter = canonical,
                    EnemyHpMultiplier = config.EnemyHpMultiplier,
                    AltSeed = freshSeed,
                    CandidateLabel = $"Stats Mode · {ruleShort} (Fight 2)",
                    TargetName = targetName,
                    IsWhatIf = false,
                    OriginFloor = state.TotalFloor,
                    BaseSaveJsonOverride = preCombatJson,
                    PreserveRealSeed = false,
                    ParentEventIdOverride = room.ParentEventId,
                    ShouldResumeParentEventOverride = room.ShouldResumeParentEventAfterCombat,
                    CapturePostCombatSave = true,
                    IsStatsModeAttempt = true,
                    StatsModeBannerText = $"Stats Mode · {ruleShort} · Fight 2 of 2 (Fresh seed){weightSuffix}",
                };

                (SandboxRunSummary summary2, string? postSave2) = await DetachedSandboxRunner.RunWithSnapshotAsync(scenario2);
                if (summary2.Outcome == SandboxOutcome.Cancelled || !ModRuntime.Enabled)
                    return;

                attempt2 = new StatsAttemptOutcome(
                    AttemptNumber: 2,
                    Seed: freshSeed,
                    IsOriginalSeed: false,
                    Outcome: summary2.Outcome,
                    StartHp: summary2.StartHp,
                    EndHpFinal: summary2.EndHpFinal,
                    EndMaxHp: summary2.EndMaxHp,
                    TurnsTaken: summary2.TurnsTaken,
                    PotionsUsedCount: summary2.PotionsUsed.Count,
                    PostCombatSaveJson: postSave2,
                    Summary: summary2);
            }

            StatsFightResolution resolution = StatsModeLogic.ResolvePair(config.FightRule, attempt1, attempt2);
            if (_activeRecord != null)
            {
                _activeRecord = StatsModeLogic.ApplyResolution(_activeRecord, resolution);
                Store.Upsert(_activeRecord);
                RefreshHudBadge();
            }

            await NStatsModeResolutionScreen.ShowResolutionAsync(config, encName, resolution);
            if (!ModRuntime.Enabled || NRun.Instance == null || !GodotObject.IsInstanceValid(NRun.Instance))
                return;

            if (resolution.ShouldEndRunInDefeat)
            {
                CommitDefeat(rm, state);
            }
            else
            {
                string chosenJson = resolution.Chosen.PostCombatSaveJson
                    ?? throw new InvalidOperationException("Stats Mode victory is missing its post-combat save snapshot.");
                string rngSourceJson = attempt1.IsVictory && !string.IsNullOrEmpty(attempt1.PostCombatSaveJson)
                    ? attempt1.PostCombatSaveJson!
                    : preCombatJson;
                await CommitVictorySnapshotAsync(rm, preCombatSave, chosenJson, rngSourceJson, realShouldSave);
            }
        }
        finally
        {
            _isRunningDoubleFight = false;
        }
    }

    private static void CommitDefeat(RunManager rm, RunState state)
    {
        Player? me = LocalContext.GetMe(state) ?? state.Players.FirstOrDefault();
        if (me != null && me.Creature.CurrentHp > 0)
            me.Creature.SetCurrentHpInternal(0);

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

    private static async Task CommitVictorySnapshotAsync(
        RunManager rm,
        SerializableRun preCombatSave,
        string chosenSaveJson,
        string realSeedRngSourceJson,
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

        // Keep the real run's RNG streams and metadata so map/rewards/history stay on the original run identity.
        chosenSave.SerializableRng = rngSource.SerializableRng;
        if (chosenSave.Players.Count > 0 && rngSource.Players.Count > 0)
            chosenSave.Players[0].Rng = rngSource.Players[0].Rng;
        chosenSave.StartTime = preCombatSave.StartTime;
        chosenSave.RunTime = preCombatSave.RunTime;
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
        if (rec.EnemyHpMultiplier > 1m)
            lines.Add($"Enemy HP weight: {SpecialFightLogic.FormatMultiplierOptionLabel(rec.EnemyHpMultiplier)}");
        if (rec.Config.UsesDoubleFight)
        {
            lines.Add($"Fights resolved: {rec.FightsResolved} (kept Fight 1: {rec.KeptAttempt1}, Fight 2: {rec.KeptAttempt2})");
            lines.Add($"Net HP from rule: {StatsModeLogic.FormatSignedHp(rec.NetHpDeltaFromRule)} HP");
            if (rec.DeathsSaved > 0)
                lines.Add($"Deaths saved by Best of 2: {rec.DeathsSaved}");
            if (rec.DeathsCaused > 0)
                lines.Add($"Deaths caused by Worst of 2: {rec.DeathsCaused}");
        }
        lines.Add("Judged by ending HP, ignoring potions. Vanilla progress paused.");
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

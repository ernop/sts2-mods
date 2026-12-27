using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;
using TrainMode.UI;

namespace TrainMode.Refight;

// Runs changed by earlier releases must remain excluded from game progress on reload.
internal static class InvalidatedRunRegistry
{
    private static readonly object Gate = new();
    private static InvalidatedRunStore? _store;
    private static string? _overrideDir;

    internal static InvalidatedRunStore Store
    {
        get
        {
            lock (Gate)
            {
                string targetDir = _overrideDir ?? RunStateRecorder.Store.DirectoryPath;
                if (_store == null || !string.Equals(_store.DirectoryPath, targetDir, StringComparison.Ordinal))
                    _store = new InvalidatedRunStore(targetDir);
                return _store;
            }
        }
    }

    internal static void SetStoreDirectoryForTesting(string directoryPath)
    {
        lock (Gate)
        {
            _overrideDir = directoryPath;
            _store = new InvalidatedRunStore(directoryPath);
        }
    }

    internal static bool IsCurrentRunInvalidated()
    {
        if (StatsMode.StatsModeController.IsCurrentRunModified())
            return true;
        RunState? state = RunManager.Instance?.DebugOnlyGetState();
        if (state == null || state.Players.Count == 0)
            return false;
        Player? me = LocalContext.GetMe(state) ?? state.Players[0];
        return Store.Count > 0 && Store.Excludes(RunStateRecorder.SeedGroupId(state, me), RunStateRecorder.RunStartSeconds);
    }

    internal static bool IsRunInvalidated(SerializableRun? save)
    {
        if (StatsMode.StatsModeController.IsRunModified(save))
            return true;
        if (save == null || save.Players.Count == 0)
            return false;
        return Store.Count > 0 && Store.Excludes(RunStateRecorder.SeedGroupId(save), save.StartTime);
    }
}

internal static class RefightController
{
    private const string RefightButtonName = "TrainModeRefightButton";
    private const string InvalidBadgeName = "TrainModeInvalidRunBadge";

    internal sealed class RefightSessionSnapshot
    {
        public required RunState Owner { get; init; }
        public required string RealSeed { get; init; }
        public required int Floor { get; init; }
        public required string EncounterId { get; init; }
        public required string EncounterName { get; init; }
        public required EncounterModel CanonicalEncounter { get; init; }
        public ModelId? ParentEventId { get; init; }
        public bool ShouldResumeParentEvent { get; init; } = true;
        public required string PreCombatSaveJson { get; init; }
        public required AltSeedSession AltSeeds { get; init; }
        public bool IsPairedFight { get; init; }
        public bool CanDoubleOrNothing => !IsPairedFight && RealOutcome?.IsWin == true;
        public SandboxRunSummary? RealOutcome { get; set; }
    }

    private static bool _initialized;
    private static RefightSessionSnapshot? _activeSnapshot;

    private static Button? _refightButton;
    private static PanelContainer? _invalidBadge;
    private static NGlobalUi? _mountedGlobalUi;
    private static Action? _resizeHandler;

    internal static bool HasActiveSnapshot =>
        _activeSnapshot?.RealOutcome != null &&
        ReferenceEquals(_activeSnapshot.Owner, RunManager.Instance?.DebugOnlyGetState());
    internal static RefightSessionSnapshot? ActiveSnapshot => _activeSnapshot;

    internal static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        ActiveScreenContext.Instance.Updated += RefreshFloatingUi;
        TrainModeConfig.Changed += RefreshFloatingUi;
        ModRuntime.Disabled += Cleanup;
    }

    internal static void Cleanup()
    {
        _activeSnapshot = null;

        if (NRefightOverlay.ActiveOverlay != null && GodotObject.IsInstanceValid(NRefightOverlay.ActiveOverlay))
            NOverlayStack.Instance?.Remove(NRefightOverlay.ActiveOverlay);

        DetachFloatingUi();
    }

    internal static void CapturePreCombatSnapshot(
        RunManager rm,
        CombatRoom room,
        AltSeedSession? staged)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox)
            return;
        _activeSnapshot = null;
        if (!rm.IsSingleplayerOrFakeMultiplayer || rm.DailyTime.HasValue || room.IsPreFinished ||
            (!TrainModeConfig.RoomStagingEnabled && !TrainModeConfig.PostFightRefightEnabled))
            return;

        RunState? state = rm.DebugOnlyGetState();
        if (state == null || state.Players.Count != 1)
            return;
        Player? me = LocalContext.GetMe(state);
        if (me == null)
            return;

        try
        {
            string preCombatJson = SaveManager.ToJson(rm.ToSave(null));
            var altSeeds = new AltSeedSession(state.Rng.StringSeed);
            EncounterModel canonicalEnc = room.Encounter.CanonicalInstance;
            string encId = canonicalEnc.Id.Entry;
            decimal effectiveMult = StatsMode.StatsModeController.GetEffectiveCombatConfig(room.RoomType).HpMultiplier;
            int multIndex = 0;
            for (int i = 0; i < SpecialFightLogic.HpMultipliers.Count; i++)
            {
                if (SpecialFightLogic.HpMultipliers[i] == effectiveMult)
                {
                    multIndex = i;
                    break;
                }
            }
            altSeeds.SelectedHpMultiplierIndex = multIndex;
            if (staged != null)
            {
                StateSnapshot start = RunStateRecorder.BuildStateSnapshot(state, me);
                foreach (var trial in TrialComparison.ForStateAcrossMultipliers(staged.History, encId, start))
                    altSeeds.RecordSummary(trial);
            }
            string encName = GuideResolver.SafeLocText(canonicalEnc.Title, encId);

            _activeSnapshot = new RefightSessionSnapshot
            {
                Owner = state,
                RealSeed = state.Rng.StringSeed,
                Floor = state.TotalFloor,
                EncounterId = encId,
                EncounterName = encName,
                CanonicalEncounter = canonicalEnc,
                ParentEventId = room.ParentEventId,
                ShouldResumeParentEvent = room.ShouldResumeParentEventAfterCombat,
                PreCombatSaveJson = preCombatJson,
                AltSeeds = altSeeds,
            };
        }
        catch (Exception ex)
        {
            Log.Error($"[TrainingMode] Failed to capture pre-combat refight snapshot: {ex}");
            _activeSnapshot = null;
        }
    }

    internal static void OnNonCombatRealRoomEntering(AbstractRoom room, bool isRestoringRoomStackBase)
    {
        if (SandboxSession.IsInSandbox || isRestoringRoomStackBase)
            return;
        if (room is MapRoom)
            return;

        _activeSnapshot = null;
        RefreshFloatingUi();
    }

    internal static void OnRealCombatFinished(string encounterId, SandboxRunSummary summary)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox)
            return;
        if (_activeSnapshot == null || !ReferenceEquals(_activeSnapshot.Owner, RunManager.Instance?.DebugOnlyGetState()))
            return;
        string canonicalId = SpecialFightLogic.ParseEncounterKey(encounterId).EncounterIds[0];
        if (!string.Equals(_activeSnapshot.EncounterId, canonicalId, StringComparison.Ordinal))
            return;

        _activeSnapshot.RealOutcome = summary with
        {
            IsReal = true,
            IsCrossRun = false,
            CandidateLabel = "Real fight",
        };

        RefreshFloatingUi();
        if (NRefightOverlay.ActiveOverlay != null && GodotObject.IsInstanceValid(NRefightOverlay.ActiveOverlay))
            NRefightOverlay.ActiveOverlay.RefreshResults();
    }

    internal static void BindAfterStatsResolution(
        RunState newOwner,
        string realSeed,
        int floor,
        EncounterModel canonicalEncounter,
        string encounterName,
        ModelId? parentEventId,
        bool shouldResumeParentEvent,
        string preCombatSaveJson,
        decimal effectiveHpMultiplier,
        AltSeedSession? staged,
        StatsFightResolution resolution)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || !TrainModeConfig.PostFightRefightEnabled)
            return;

        var altSeeds = new AltSeedSession(realSeed);
        for (int i = 0; i < SpecialFightLogic.HpMultipliers.Count; i++)
        {
            if (SpecialFightLogic.HpMultipliers[i] == effectiveHpMultiplier)
            {
                altSeeds.SelectedHpMultiplierIndex = i;
                break;
            }
        }
        if (staged != null)
        {
            foreach (var t in staged.History)
                altSeeds.RecordSummary(t);
        }
        if (resolution.Chosen.AttemptNumber != 1 && resolution.Attempt1.Summary != null)
            altSeeds.RecordSummary(resolution.Attempt1.Summary);
        if (resolution.Chosen.AttemptNumber != 2 && resolution.Attempt2.Summary != null)
            altSeeds.RecordSummary(resolution.Attempt2.Summary);

        SandboxRunSummary? realSummary = resolution.Chosen.Summary;
        _activeSnapshot = new RefightSessionSnapshot
        {
            Owner = newOwner,
            RealSeed = realSeed,
            Floor = floor,
            EncounterId = canonicalEncounter.Id.Entry,
            EncounterName = encounterName,
            CanonicalEncounter = canonicalEncounter,
            ParentEventId = parentEventId,
            ShouldResumeParentEvent = shouldResumeParentEvent,
            PreCombatSaveJson = preCombatSaveJson,
            AltSeeds = altSeeds,
            IsPairedFight = true,
            RealOutcome = realSummary == null ? null : realSummary with
            {
                IsReal = true,
                IsCrossRun = false,
                CandidateLabel = "Kept fight",
            },
        };
        Callable.From(RefreshFloatingUi).CallDeferred();
    }

    internal static void OpenOverlay()
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || !TrainModeConfig.PostFightRefightEnabled ||
            !HasActiveSnapshot || _activeSnapshot == null)
            return;

        NRefightOverlay.Open(_activeSnapshot, _activeSnapshot.Owner);
    }

    internal static async Task<SandboxRunSummary> RunRefightAsync(
        RefightSessionSnapshot snapshot,
        bool sameSeed,
        decimal hpMultiplier)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || !TrainModeConfig.PostFightRefightEnabled ||
            !ReferenceEquals(snapshot, _activeSnapshot) || !HasActiveSnapshot)
            throw new InvalidOperationException("This fight is no longer available for practice.");

        string seed = sameSeed ? snapshot.RealSeed : snapshot.AltSeeds.NextFreshSeed();
        string baseLabel = sameSeed ? "Same seed" : "Practice";
        string candidateLabel = hpMultiplier > 1m
            ? $"{baseLabel} · {SpecialFightLogic.FormatMultiplier(hpMultiplier)} HP"
            : baseLabel;

        var scenario = new SandboxScenario
        {
            RoomKind = SandboxRoomKind.Combat,
            CanonicalEncounter = snapshot.CanonicalEncounter,
            EnemyHpMultiplier = hpMultiplier,
            AltSeed = seed,
            CandidateLabel = candidateLabel,
            TargetName = SpecialFightLogic.FormatTargetName(new[] { snapshot.EncounterName }, hpMultiplier),
            IsWhatIf = false,
            OriginFloor = snapshot.Floor,
            BaseSaveJsonOverride = snapshot.PreCombatSaveJson,
            PreserveRealSeed = sameSeed,
            IsPostFightRefight = true,
            ParentTrialId = snapshot.RealOutcome!.TrialId,
            ParentEventIdOverride = snapshot.ParentEventId,
            ShouldResumeParentEventOverride = snapshot.ShouldResumeParentEvent,
        };

        SandboxRunSummary result = await DetachedSandboxRunner.RunAsync(scenario);
        snapshot.AltSeeds.RecordSummary(result);
        return result;
    }

    internal static void RefreshFloatingUi()
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox)
        {
            HideFloatingUi();
            return;
        }

        RunManager? rm = RunManager.Instance;
        NGlobalUi? globalUi = NRun.Instance?.GlobalUi;
        RunState? state = rm?.DebugOnlyGetState();
        if (rm == null || globalUi == null || !GodotObject.IsInstanceValid(globalUi) ||
            state == null || rm.DailyTime.HasValue || !rm.IsSingleplayerOrFakeMultiplayer || state.Players.Count != 1)
        {
            HideFloatingUi();
            return;
        }

        EnsureFloatingUiMounted(globalUi);

        bool invalid = InvalidatedRunRegistry.IsCurrentRunInvalidated() &&
                       !StatsMode.StatsModeController.IsCurrentRunModified();
        if (_invalidBadge != null && GodotObject.IsInstanceValid(_invalidBadge))
        {
            _invalidBadge.Visible = invalid;
            if (invalid)
                _invalidBadge.MoveToFront();
        }

        IScreenContext? current = ActiveScreenContext.Instance?.GetCurrentScreen();
        bool onPostCombatScreen = current is NRewardsScreen or NGameOverScreen ||
                                  (current is NCombatRoom && !CombatManager.Instance.IsInProgress);

        bool showButton = TrainModeConfig.PostFightRefightEnabled && HasActiveSnapshot && onPostCombatScreen;
        if (_refightButton != null && GodotObject.IsInstanceValid(_refightButton))
        {
            _refightButton.Visible = showButton;
            if (showButton)
            {
                _refightButton.MoveToFront();
                PositionFloatingUi(globalUi);
                Callable.From(() => PositionFloatingUi(globalUi)).CallDeferred();
            }
        }
    }

    internal static void RepositionFloatingUi()
    {
        if (_mountedGlobalUi != null && GodotObject.IsInstanceValid(_mountedGlobalUi))
            PositionFloatingUi(_mountedGlobalUi);
    }

    private static void HideFloatingUi()
    {
        if (_refightButton != null && GodotObject.IsInstanceValid(_refightButton))
            _refightButton.Visible = false;
        if (_invalidBadge != null && GodotObject.IsInstanceValid(_invalidBadge))
            _invalidBadge.Visible = false;
    }

    private static void DetachFloatingUi()
    {
        if (_mountedGlobalUi != null && GodotObject.IsInstanceValid(_mountedGlobalUi) && _resizeHandler != null)
            _mountedGlobalUi.Resized -= _resizeHandler;
        _mountedGlobalUi = null;
        _resizeHandler = null;

        if (_refightButton != null && GodotObject.IsInstanceValid(_refightButton))
        {
            _refightButton.GetParent()?.RemoveChild(_refightButton);
            _refightButton.QueueFree();
        }
        _refightButton = null;

        if (_invalidBadge != null && GodotObject.IsInstanceValid(_invalidBadge))
        {
            _invalidBadge.GetParent()?.RemoveChild(_invalidBadge);
            _invalidBadge.QueueFree();
        }
        _invalidBadge = null;
    }

    private static void EnsureFloatingUiMounted(NGlobalUi globalUi)
    {
        if (_refightButton != null && GodotObject.IsInstanceValid(_refightButton) &&
            _invalidBadge != null && GodotObject.IsInstanceValid(_invalidBadge) &&
            _refightButton.GetParent() == globalUi)
        {
            return;
        }

        DetachFloatingUi();

        var btn = new Button
        {
            Name = RefightButtonName,
            Text = "Refight...",
            TooltipText = "Replay on the original seed or a fresh seed.",
            FocusMode = Control.FocusModeEnum.All,
            ZIndex = 50,
            Visible = false,
        };
        TrainModeStyle.StyleActionButton(btn, ActionButtonRole.SafeTest, TrainModeStyle.SizeCaption, minHeight: 38f, radius: 6, padH: 14, padV: 4);
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => OpenOverlay()));
        globalUi.AddChild(btn);
        _refightButton = btn;

        PanelContainer badge = TrainModeStyle.MakeBadgePill(
            "REFOUGHT · INVALID RUN",
            bg: new Color("4A230D"),
            border: TrainModeStyle.WarnAmber,
            fg: new Color("FFE5A3"),
            fontSize: TrainModeStyle.SizeMicro);
        badge.Name = InvalidBadgeName;
        badge.ZIndex = 46;
        badge.Visible = false;
        badge.GlobalPosition = new Vector2(20f, 92f);
        globalUi.AddChild(badge);
        _invalidBadge = badge;

        Action updatePos = () => PositionFloatingUi(globalUi);
        globalUi.Resized += updatePos;
        _mountedGlobalUi = globalUi;
        _resizeHandler = updatePos;
        btn.TreeExiting += () =>
        {
            if (GodotObject.IsInstanceValid(globalUi))
                globalUi.Resized -= updatePos;
            if (ReferenceEquals(_resizeHandler, updatePos))
            {
                _mountedGlobalUi = null;
                _resizeHandler = null;
                _activeSnapshot = null;
                Staging.PostCombatDebriefHost.OnRunExiting();
            }
        };

        PositionFloatingUi(globalUi);
    }

    private static void PositionFloatingUi(NGlobalUi globalUi)
    {
        if (!GodotObject.IsInstanceValid(globalUi) || !globalUi.IsInsideTree() || globalUi.IsQueuedForDeletion() ||
            !ReferenceEquals(globalUi, _mountedGlobalUi))
            return;

        if (_invalidBadge != null && GodotObject.IsInstanceValid(_invalidBadge))
        {
            _invalidBadge.GlobalPosition = new Vector2(20f, 92f);
        }

        if (_refightButton == null || !GodotObject.IsInstanceValid(_refightButton))
            return;

        TrainModeStyle.ComputeUpperRightDockBounds(globalUi, out float topY, out float rightEdge, out _);
        Button? whatIfBtn = globalUi.GetNodeOrNull<Button>("TrainModeWhatIfButton");
        if (whatIfBtn != null && GodotObject.IsInstanceValid(whatIfBtn) && whatIfBtn.Visible && whatIfBtn.GlobalPosition.X > 200f)
            rightEdge = Math.Min(rightEdge, whatIfBtn.GlobalPosition.X - 10f);

        Font? font = TrainModeStyle.FontBold ?? _refightButton.GetThemeDefaultFont();
        float textW = font != null
            ? font.GetStringSize(_refightButton.Text, HorizontalAlignment.Left, -1, TrainModeStyle.SizeCaption).X + 6f
            : _refightButton.Text.Length * 9f;
        float w = Math.Max(128f, textW + 30f);
        const float h = 38f;

        _refightButton.CustomMinimumSize = new Vector2(w, h);
        _refightButton.Size = new Vector2(w, h);
        _refightButton.GlobalPosition = new Vector2(Math.Max(16f, rightEdge - w), topY);
    }
}

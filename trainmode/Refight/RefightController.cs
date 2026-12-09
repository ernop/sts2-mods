using System;
using System.Collections.Generic;
using System.Globalization;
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
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;
using TrainMode.UI;

namespace TrainMode.Refight;

/// <summary>
/// Manages persistent recording of runs where the player explicitly opted in to accepting a
/// post-fight refight outcome, keeping those RunIds permanently excluded from STS2 unlocks,
/// achievements, run history, and telemetry across reloads.
/// </summary>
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
        RunState? state = RunManager.Instance?.DebugOnlyGetState();
        if (state == null || state.Players.Count == 0)
            return false;
        Player? me = LocalContext.GetMe(state) ?? state.Players[0];
        return Store.IsInvalidated(RunStateRecorder.ComputeRunId(state, me));
    }

    internal static bool IsRunInvalidated(SerializableRun? save)
    {
        if (save == null || save.Players.Count == 0)
            return false;
        return Store.IsInvalidated(RunStateRecorder.ComputeRunId(save));
    }

    internal static void MarkInvalidated(InvalidatedRunRecord record)
    {
        Store.MarkInvalidated(record);
    }
}

internal static class RefightSaveMerger
{
    internal static SerializableRun MergeRefightOutcome(
        SerializableRun basePreCombat,
        SerializableRun winningPostCombat,
        ModelId? parentEventId,
        bool shouldResumeParentEvent)
    {
        if (basePreCombat.Players.Count == 0 || winningPostCombat.Players.Count == 0)
            throw new InvalidOperationException("Cannot merge refight save without player state.");
        if (winningPostCombat.PreFinishedRoom == null)
            throw new InvalidOperationException("Winning refight save has no PreFinishedRoom.");

        SerializablePlayer dst = basePreCombat.Players[0];
        SerializablePlayer src = winningPostCombat.Players[0];

        dst.CurrentHp = src.CurrentHp;
        dst.MaxHp = src.MaxHp;
        dst.Gold = src.Gold;
        dst.MaxPotionSlotCount = src.MaxPotionSlotCount;
        dst.MaxEnergy = src.MaxEnergy;
        dst.BaseOrbSlotCount = src.BaseOrbSlotCount;
        dst.Deck = src.Deck;
        dst.Relics = src.Relics;
        dst.Potions = src.Potions;
        dst.ExtraFields = src.ExtraFields;

        basePreCombat.PreFinishedRoom = winningPostCombat.PreFinishedRoom;
        basePreCombat.PreFinishedRoom.IsPreFinished = true;
        if (parentEventId != null)
        {
            basePreCombat.PreFinishedRoom.ParentEventId = parentEventId;
            basePreCombat.PreFinishedRoom.ShouldResumeParentEvent = shouldResumeParentEvent;
        }

        if (basePreCombat.MapPointHistory.Count > 0 && winningPostCombat.MapPointHistory.Count > 0)
        {
            List<MapPointHistoryEntry> dstAct = basePreCombat.MapPointHistory[^1];
            List<MapPointHistoryEntry> srcAct = winningPostCombat.MapPointHistory[^1];
            if (dstAct.Count > 0 && srcAct.Count > 0)
            {
                MapPointHistoryEntry dstEntry = dstAct[^1];
                MapPointHistoryEntry srcEntry = srcAct[^1];
                if (dstEntry.Rooms.Count > 0 && srcEntry.Rooms.Count > 0)
                {
                    dstEntry.Rooms[^1].TurnsTaken = srcEntry.Rooms[^1].TurnsTaken;
                    if (srcEntry.Rooms[^1].MonsterIds.Count > 0)
                        dstEntry.Rooms[^1].MonsterIds = srcEntry.Rooms[^1].MonsterIds;
                }
            }
        }

        return basePreCombat;
    }
}

/// <summary>
/// Captures a clean SerializableRun snapshot right before every real singleplayer combat,
/// tracks refights on fresh alt seeds or the exact real seed, intercepts combat defeat (when
/// AllowAcceptRefightResult is opted in) before vanilla deletes the save, and can resume a
/// winning refight onto the real run while permanently flagging that run as invalid.
/// </summary>
internal static class RefightController
{
    private const string RefightButtonName = "TrainModeRefightButton";
    private const string InvalidBadgeName = "TrainModeInvalidRunBadge";

    private static readonly MethodInfo RunManagerShouldSaveSetter =
        Reflect.PropertySetter(typeof(RunManager), "ShouldSave");

    internal sealed class RefightSessionSnapshot
    {
        public required string RunId { get; init; }
        public required string RealSeed { get; init; }
        public required string CharacterId { get; init; }
        public required int AscensionLevel { get; init; }
        public required int Floor { get; init; }
        public required string EncounterId { get; init; }
        public required string EncounterName { get; init; }
        public required EncounterModel CanonicalEncounter { get; init; }
        public ModelId? ParentEventId { get; init; }
        public bool ShouldResumeParentEvent { get; init; } = true;
        public required string PreCombatSaveJson { get; init; }
        public required StateSnapshot StartState { get; init; }
        public required AltSeedSession AltSeeds { get; init; }
        public Dictionary<string, string> WinningPostCombatSavesByTrialId { get; } = new(StringComparer.Ordinal);
        public SandboxRunSummary? RealOutcome { get; set; }
    }

    private static bool _initialized;
    private static RefightSessionSnapshot? _activeSnapshot;
    private static bool _pendingDefeatIntercept;
    private static bool _allowRealDefeatThrough;
    private static bool _isAcceptingRefight;

    private static Button? _refightButton;
    private static PanelContainer? _invalidBadge;
    private static NGlobalUi? _mountedGlobalUi;
    private static Action? _resizeHandler;

    internal static bool HasActiveSnapshot => _activeSnapshot != null && _activeSnapshot.RealOutcome != null;
    internal static RefightSessionSnapshot? ActiveSnapshot => _activeSnapshot;
    internal static bool IsAcceptingRefight => _isAcceptingRefight;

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
        _pendingDefeatIntercept = false;
        _allowRealDefeatThrough = false;
        _isAcceptingRefight = false;

        if (NRefightOverlay.ActiveOverlay != null && GodotObject.IsInstanceValid(NRefightOverlay.ActiveOverlay))
            NOverlayStack.Instance?.Remove(NRefightOverlay.ActiveOverlay);

        DetachFloatingUi();
    }

    internal static void CapturePreCombatSnapshot(
        RunManager rm,
        CombatRoom room,
        IReadOnlyList<SandboxRunSummary>? stagedTrials)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || _isAcceptingRefight)
            return;
        if (!rm.IsSingleplayerOrFakeMultiplayer || room.IsPreFinished)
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
            if (stagedTrials != null)
            {
                foreach (SandboxRunSummary s in stagedTrials)
                {
                    if (!s.IsCancelledEffective)
                        altSeeds.RecordSummary(s);
                }
            }

            EncounterModel canonicalEnc = room.Encounter.CanonicalInstance;
            string encId = canonicalEnc.Id.Entry;
            string encName = GuideResolver.SafeLocText(canonicalEnc.Title, encId);

            _pendingDefeatIntercept = false;
            _activeSnapshot = new RefightSessionSnapshot
            {
                RunId = RunStateRecorder.ComputeRunId(state, me),
                RealSeed = state.Rng.StringSeed,
                CharacterId = me.Character.Id.Entry,
                AscensionLevel = state.AscensionLevel,
                Floor = state.TotalFloor,
                EncounterId = encId,
                EncounterName = encName,
                CanonicalEncounter = canonicalEnc,
                ParentEventId = room.ParentEventId,
                ShouldResumeParentEvent = room.ShouldResumeParentEventAfterCombat,
                PreCombatSaveJson = preCombatJson,
                StartState = RunStateRecorder.BuildStateSnapshot(state, me),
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
        if (SandboxSession.IsInSandbox || _isAcceptingRefight || isRestoringRoomStackBase)
            return;
        if (room is MapRoom)
            return;

        _activeSnapshot = null;
        _pendingDefeatIntercept = false;
        RefreshFloatingUi();
    }

    internal static void OnRealCombatFinished(string encounterId, SandboxRunSummary summary)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || _isAcceptingRefight)
            return;
        if (_activeSnapshot == null || !string.Equals(_activeSnapshot.EncounterId, encounterId, StringComparison.Ordinal))
            return;

        _activeSnapshot.RealOutcome = summary with
        {
            IsReal = true,
            IsCrossRun = false,
            CandidateLabel = "REAL (Actual)",
        };

        RefreshFloatingUi();
        if (NRefightOverlay.ActiveOverlay != null && GodotObject.IsInstanceValid(NRefightOverlay.ActiveOverlay))
            NRefightOverlay.ActiveOverlay.RefreshResults();
    }

    internal static bool ShouldInterceptCombatDefeat(RunManager rm, bool isVictory)
    {
        if (isVictory || rm.IsAbandoned || !ModRuntime.Enabled || SandboxSession.IsInSandbox || _isAcceptingRefight || _allowRealDefeatThrough)
            return false;
        if (!TrainModeConfig.PostFightRefightEnabled || !TrainModeConfig.AllowAcceptRefightResult)
            return false;
        if (!rm.IsSingleplayerOrFakeMultiplayer || _activeSnapshot == null)
            return false;

        RunState? state = rm.DebugOnlyGetState();
        if (state == null || state.Players.Count != 1)
            return false;
        if (state.CurrentRoom is not CombatRoom cr)
            return false;

        return string.Equals(cr.Encounter.CanonicalInstance.Id.Entry, _activeSnapshot.EncounterId, StringComparison.Ordinal);
    }

    internal static void MarkPendingDefeatIntercept()
    {
        _pendingDefeatIntercept = true;
    }

    internal static bool ConsumePendingDefeatIntercept()
    {
        if (!_pendingDefeatIntercept)
            return false;
        _pendingDefeatIntercept = false;
        if (_activeSnapshot == null || !ModRuntime.Enabled || SandboxSession.IsInSandbox)
            return false;
        if (_activeSnapshot.RealOutcome == null)
        {
            RunManager? rm = RunManager.Instance;
            RunState? state = rm?.DebugOnlyGetState();
            Player? me = state != null ? LocalContext.GetMe(state) : null;
            if (state != null && me != null)
            {
                _activeSnapshot.RealOutcome = new SandboxRunSummary(
                    _activeSnapshot.RealSeed,
                    "REAL (Actual)",
                    _activeSnapshot.EncounterName,
                    SandboxOutcome.Defeat,
                    me.PlayerCombatState?.TurnNumber ?? 0,
                    _activeSnapshot.StartState.CurrentHp,
                    _activeSnapshot.StartState.MaxHp,
                    me.Creature.CurrentHp,
                    me.Creature.CurrentHp,
                    me.Creature.MaxHp,
                    0,
                    Array.Empty<string>(),
                    Array.Empty<string>(),
                    Array.Empty<string>(),
                    Array.Empty<string>(),
                    "",
                    IsReal: true,
                    SourceFloor: _activeSnapshot.Floor,
                    EncounterId: _activeSnapshot.EncounterId);
            }
        }

        Callable.From(() => OpenOverlay(isDefeatIntercept: true)).CallDeferred();
        return true;
    }

    internal static void OpenOverlay(bool isDefeatIntercept = false)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || !TrainModeConfig.PostFightRefightEnabled)
            return;
        if (_activeSnapshot == null)
            return;

        RunState? state = RunManager.Instance?.DebugOnlyGetState();
        if (state == null)
            return;

        NRefightOverlay.Open(_activeSnapshot, state, isDefeatIntercept);
    }

    internal static async Task<SandboxRunSummary?> RunRefightAsync(RefightSessionSnapshot snapshot, bool sameSeed)
    {
        string seed = sameSeed ? snapshot.RealSeed : snapshot.AltSeeds.NextFreshSeed();
        var scenario = new SandboxScenario
        {
            RoomKind = SandboxRoomKind.Combat,
            CanonicalEncounter = snapshot.CanonicalEncounter,
            AltSeed = seed,
            CandidateLabel = sameSeed ? "Refight (Same Seed)" : "Refight (Alt Seed)",
            TargetName = snapshot.EncounterName,
            IsWhatIf = false,
            OriginFloor = snapshot.Floor,
            BaseSaveJsonOverride = snapshot.PreCombatSaveJson,
            PreserveRealSeed = sameSeed,
            CapturePostCombatSave = true,
            IsPostFightRefight = true,
            ParentEventIdOverride = snapshot.ParentEventId,
            ShouldResumeParentEventOverride = snapshot.ShouldResumeParentEvent,
        };

        SandboxRunResult result = await DetachedSandboxRunner.RunDetailedAsync(scenario);
        if (result.Summary.Outcome == SandboxOutcome.Victory &&
            !string.IsNullOrEmpty(result.PostCombatSaveJson) &&
            !string.IsNullOrEmpty(result.Summary.TrialId))
        {
            snapshot.WinningPostCombatSavesByTrialId[result.Summary.TrialId] = result.PostCombatSaveJson;
        }
        snapshot.AltSeeds.RecordSummary(result.Summary);
        return result.Summary;
    }

    internal static void CommitRealDefeat(NRefightOverlay? overlayToClose)
    {
        if (overlayToClose != null && GodotObject.IsInstanceValid(overlayToClose))
            NOverlayStack.Instance?.Remove(overlayToClose);

        RunManager? rm = RunManager.Instance;
        if (rm == null)
            return;

        _pendingDefeatIntercept = false;
        _allowRealDefeatThrough = true;
        try
        {
            PostRunProgressUpdateResult result = rm.OnEnded(isVictory: false);
            NRun.Instance?.ShowGameOverScreen(result);
        }
        finally
        {
            _allowRealDefeatThrough = false;
        }
    }

    internal static async Task<bool> AcceptRefightAndContinueAsync(
        RefightSessionSnapshot snapshot,
        SandboxRunSummary chosenWin,
        NRefightOverlay? overlayToClose)
    {
        if (!TrainModeConfig.AllowAcceptRefightResult || !TrainModeConfig.PostFightRefightEnabled)
            return false;
        if (chosenWin.Outcome != SandboxOutcome.Victory || string.IsNullOrEmpty(chosenWin.TrialId))
            return false;
        if (!snapshot.WinningPostCombatSavesByTrialId.TryGetValue(chosenWin.TrialId, out string? winSaveJson) ||
            string.IsNullOrEmpty(winSaveJson))
        {
            return false;
        }

        RunManager? rm = RunManager.Instance;
        NGame? game = NGame.Instance;
        if (rm == null || game == null)
            return false;

        ReadSaveResult<SerializableRun> preParsed = SaveManager.FromJson<SerializableRun>(snapshot.PreCombatSaveJson);
        ReadSaveResult<SerializableRun> winParsed = SaveManager.FromJson<SerializableRun>(winSaveJson);
        if (!preParsed.Success || preParsed.SaveData == null || !winParsed.Success || winParsed.SaveData == null)
            return false;

        bool wasRealSaving = rm.ShouldSave;

        // Permanently mark RunId as invalidated BEFORE mutating live RunManager state.
        var invalidRecord = new InvalidatedRunRecord(
            snapshot.RunId,
            snapshot.RealSeed,
            snapshot.CharacterId,
            snapshot.AscensionLevel,
            DateTimeOffset.UtcNow.ToString("O"),
            snapshot.Floor,
            snapshot.EncounterId,
            snapshot.EncounterName,
            chosenWin.AltSeed,
            chosenWin.IsSameSeedReplay,
            snapshot.RealOutcome?.EndHpFinal ?? 0,
            chosenWin.EndHpFinal);
        InvalidatedRunRegistry.MarkInvalidated(invalidRecord);

        if (overlayToClose != null && GodotObject.IsInstanceValid(overlayToClose))
            NOverlayStack.Instance?.Remove(overlayToClose);
        Staging.PostCombatDebriefHost.ClearActive();
        CombatMonsterHoverHost.HideAll();

        _isAcceptingRefight = true;
        try
        {
            SerializableRun mergedSave = RefightSaveMerger.MergeRefightOutcome(
                preParsed.SaveData,
                winParsed.SaveData,
                snapshot.ParentEventId,
                snapshot.ShouldResumeParentEvent);

            RunState restoredState = RunState.FromSerializable(mergedSave);

            NRun? oldNRun = NRun.Instance;
            if (oldNRun != null && GodotObject.IsInstanceValid(oldNRun))
            {
                int rescued = RunContextSwapper.DetachAndRescuePoolables(oldNRun);
                if (rescued > 0)
                    Log.Info($"[TrainingMode] Refight resume rescued {rescued} pooled node(s) before CleanUp");
            }

            rm.CleanUp(graceful: true);
            await rm.SetUpSavedSingleplayer(restoredState, mergedSave);
            RunManagerShouldSaveSetter.Invoke(rm, new object[] { wasRealSaving });

            _activeSnapshot = null;
            _pendingDefeatIntercept = false;

            await game.LoadRun(restoredState, mergedSave.PreFinishedRoom);

            if (wasRealSaving)
                await SaveManager.Instance.SaveRun(restoredState.CurrentRoom, saveProgress: false);

            Log.Info($"[TrainingMode] Accepted refight on Floor {snapshot.Floor} ({snapshot.EncounterName}, sameSeed={chosenWin.IsSameSeedReplay}, endHp={chosenWin.EndHpFinal}). Run {snapshot.RunId} permanently marked INVALID.");
            RefreshFloatingUi();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"[TrainingMode] Failed to resume accepted refight: {ex}");
            return false;
        }
        finally
        {
            _isAcceptingRefight = false;
        }
    }

    internal static void RefreshFloatingUi()
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || _isAcceptingRefight)
        {
            HideFloatingUi();
            return;
        }

        RunManager? rm = RunManager.Instance;
        NGlobalUi? globalUi = NRun.Instance?.GlobalUi;
        RunState? state = rm?.DebugOnlyGetState();
        if (rm == null || globalUi == null || !GodotObject.IsInstanceValid(globalUi) ||
            state == null || !rm.IsSingleplayerOrFakeMultiplayer || state.Players.Count != 1)
        {
            HideFloatingUi();
            return;
        }

        EnsureFloatingUiMounted(globalUi);

        bool invalid = InvalidatedRunRegistry.IsCurrentRunInvalidated();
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
            TooltipText = "Replay this exact pre-combat snapshot on alternative seeds or retry the real seed to analyze outcomes.",
            FocusMode = Control.FocusModeEnum.None,
            ZIndex = 50,
            Visible = false,
        };
        TrainModeStyle.StyleActionButton(btn, ActionButtonRole.SafeTest, TrainModeStyle.SizeCaption, minHeight: 38f, radius: 6, padH: 14, padV: 4);
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => OpenOverlay(isDefeatIntercept: false)));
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
            }
        };

        PositionFloatingUi(globalUi);
    }

    private static void PositionFloatingUi(NGlobalUi globalUi)
    {
        if (!GodotObject.IsInstanceValid(globalUi))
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

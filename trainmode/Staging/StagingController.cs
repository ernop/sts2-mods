using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;

namespace TrainMode.Staging;

/// <summary>
/// Intercepts singleplayer room entry right before any room-internal RNG runs, presents
/// NStagingScreen via NOverlayStack with DLL-extracted guides and unlimited detached alt-seed
/// practice, and releases control to vanilla EnterRoomInternal once the player confirms.
/// </summary>
internal static class StagingController
{
    private static readonly MethodInfo EnterRoomInternalMethod =
        Reflect.Method(typeof(RunManager), "EnterRoomInternal", new[] { typeof(AbstractRoom), typeof(bool) });

    private static readonly HashSet<AbstractRoom> ApprovedRooms = new();
    private static NStagingScreen? _activeScreen;

    internal static bool IsStagingActive => _activeScreen != null && GodotObject.IsInstanceValid(_activeScreen);

    internal static bool ConsumeApprovedRealRoom(AbstractRoom room)
    {
        lock (ApprovedRooms)
            return ApprovedRooms.Remove(room);
    }

    internal static bool ShouldStage(RunManager rm, AbstractRoom room, bool isRestoringRoomStackBase)
    {
        if (!ModRuntime.Enabled || !TrainModeConfig.RoomStagingEnabled)
            return false;
        if (SandboxSession.IsInSandbox || isRestoringRoomStackBase || room.IsPreFinished)
            return false;
        if (room is not (CombatRoom or EventRoom))
            return false;
        if (room is EventRoom er)
        {
            if (!TrainModeConfig.StageEvents || er.CanonicalEvent is AncientEventModel or TheArchitect)
                return false;
        }
        else if (TrainModeConfig.MajorFightsOnly && room is not CombatRoom { RoomType: RoomType.Boss or RoomType.Elite })
        {
            return false;
        }
        if (!rm.IsSingleplayerOrFakeMultiplayer || rm.DailyTime.HasValue)
            return false;
        RunState? state = rm.DebugOnlyGetState();
        if (state == null || state.Players.Count != 1)
            return false;
        return true;
    }

    internal static async Task RunStagingGateAsync(RunManager rm, AbstractRoom room, bool isRestoringRoomStackBase)
    {
        RunState? state = rm.DebugOnlyGetState();
        NOverlayStack? overlayStack = NOverlayStack.Instance;
        if (state == null || NRun.Instance == null || overlayStack == null)
        {
            await ApproveAndEnter(rm, room, isRestoringRoomStackBase);
            return;
        }

        // Unpause action executor so UI clicks & TopBar remain responsive during staging.
        rm.ActionExecutor.Unpause();
        NMapScreen.Instance?.SetTravelEnabled(enabled: false);

        var altSeeds = new AltSeedSession(state.Rng.StringSeed);
        decimal effectiveMult = room is CombatRoom crMult
            ? StatsMode.StatsModeController.GetEffectiveCombatConfig(crMult.RoomType).HpMultiplier
            : 1m;
        for (int i = 0; i < SpecialFightLogic.HpMultipliers.Count; i++)
        {
            if (SpecialFightLogic.HpMultipliers[i] == effectiveMult)
            {
                altSeeds.SelectedHpMultiplierIndex = i;
                break;
            }
        }
        CombatGuide? combatGuide = room is CombatRoom crGuide
            ? GuideResolver.BuildCombatGuide(crGuide.Encounter, state, effectiveMult)
            : null;
        EventGuide? eventGuide = room is EventRoom erGuide
            ? GuideResolver.BuildEventGuide(erGuide.CanonicalEvent, state)
            : null;

        var proceedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        NTransition? transition = NGame.Instance?.Transition;
        bool wasFadedOut = transition?.InTransition == true;
        // NMainMenu.OnContinueButtonPressedAsync / NCharacterSelectScreen wrap LoadRun /
        // StartNewSingleplayerRun in NTransition.FadeOut() (shader threshold=1) ... Transition.FadeIn().
        // RoomFadeIn() resets threshold to 0, and NTransition.FadeIn() returns early without clearing
        // MouseFilter=Stop when threshold < 1e-6; skip RoomFadeOut on shader-faded entry so
        // NTransition never gets stranded at MouseFilter=Stop with threshold=0.
        bool wasShaderFadeOut = wasFadedOut
            && transition?.Material is ShaderMaterial sm
            && sm.GetShaderParameter("threshold").AsSingle() > 0.5f;

        NStagingScreen? screen = null;
        screen = new NStagingScreen(
            room,
            state,
            altSeeds,
            combatGuide,
            eventGuide,
            onEnterReal: () => proceedTcs.TrySetResult(),
            onRunAltSeed: async (seed, hpMultiplier) =>
            {
                SandboxScenario scenario = BuildPracticeScenario(room, state, seed, hpMultiplier);
                SandboxRunSummary summary = await DetachedSandboxRunner.RunAsync(scenario);
                if (!GodotObject.IsInstanceValid(screen))
                    return;
                altSeeds.RecordSummary(summary);
            });

        screen.TreeExiting += () => proceedTcs.TrySetCanceled();
        _activeScreen = screen;
        overlayStack.Push(screen);
        PrimeTopBarIconsIfUnentered(state, room);
        Callable.From(() => PrimeTopBarIconsIfUnentered(state, room)).CallDeferred();

        bool cancelled = false;
        try
        {
            if (wasFadedOut)
                await rm.FadeIn(showTransition: true);

            await proceedTcs.Task;

            if (wasFadedOut && !wasShaderFadeOut)
                await rm.FadeOut();
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            _activeScreen = null;
            if (GodotObject.IsInstanceValid(screen))
                NOverlayStack.Instance?.Remove(screen);
        }

        if (cancelled)
            return;

        rm.ActionExecutor.Pause();
        if (room is CombatRoom cr)
        {
            if (StatsMode.StatsModeController.ShouldRunDoubleFight(rm, cr))
            {
                await StatsMode.StatsModeController.RunDoubleFightAsync(rm, cr, altSeeds);
                return;
            }
            PrepareRealCombat(rm, cr, altSeeds);
        }
        else
        {
            SpecialFightSession.ClearRealCombat();
            Refight.RefightController.OnNonCombatRealRoomEntering(room, isRestoringRoomStackBase);
            PostCombatDebriefHost.OnRealRoomStarting();
        }
        await ApproveAndEnter(rm, room, isRestoringRoomStackBase);
    }

    internal static void PrepareRealCombat(RunManager rm, CombatRoom room, AltSeedSession? staged)
    {
        if (SandboxSession.IsInSandbox)
            return;
        PostCombatDebriefHost.OnRealRoomStarting();
        StatsMode.StatsModeController.PrepareRealCombatWeight(rm, room);
        Refight.RefightController.CapturePreCombatSnapshot(rm, room, staged);
        var snapshot = Refight.RefightController.ActiveSnapshot;
        if (snapshot != null)
            PostCombatDebriefHost.ArmForRealCombat(snapshot.Floor, snapshot.EncounterId,
                snapshot.EncounterName, snapshot.AltSeeds.History);
    }

    private static async Task ApproveAndEnter(RunManager rm, AbstractRoom room, bool isRestoringRoomStackBase)
    {
        lock (ApprovedRooms)
            ApprovedRooms.Add(room);
        try
        {
            await (Task)EnterRoomInternalMethod.Invoke(rm, new object[] { room, isRestoringRoomStackBase })!;
        }
        finally
        {
            // A different patch can reject entry before our prefix consumes the approval.
            lock (ApprovedRooms)
                ApprovedRooms.Remove(room);
        }
    }

    private static void PrimeTopBarIconsIfUnentered(RunState state, AbstractRoom room)
    {
        if (state.CurrentRoom != null)
            return;

        NTopBar? topBar = NRun.Instance?.GlobalUi?.TopBar;
        if (topBar == null || !GodotObject.IsInstanceValid(topBar))
            return;

        if (topBar.FloorIcon != null && GodotObject.IsInstanceValid(topBar.FloorIcon))
        {
            MegaLabel? floorLbl = FindDescendant<MegaLabel>(topBar.FloorIcon);
            floorLbl?.SetTextAutoSize(state.TotalFloor.ToString());
        }

        if (topBar.RoomIcon != null && GodotObject.IsInstanceValid(topBar.RoomIcon))
        {
            MapPointType mpt = state.CurrentMapPoint?.PointType ?? MapPointType.Unassigned;
            ModelId? modelId = mpt switch
            {
                MapPointType.Boss => (state.CurrentMapPoint == state.Map.SecondBossMapPoint
                    ? state.Act.SecondBossEncounter?.Id
                    : state.Act.BossEncounter?.Id),
                MapPointType.Ancient => state.Act.Ancient?.Id,
                _ => null,
            };

            string? iconPath = ImageHelper.GetRoomIconPath(mpt, room.RoomType, modelId);
            TextureRect? mainIcon = topBar.RoomIcon.GetNodeOrNull<TextureRect>("Icon");
            if (mainIcon != null)
            {
                if (iconPath != null)
                {
                    mainIcon.Texture = PreloadManager.Cache.GetCompressedTexture2D(iconPath);
                    mainIcon.Visible = true;
                }
                else
                {
                    mainIcon.Visible = false;
                }
            }

            string? outlinePath = ImageHelper.GetRoomIconOutlinePath(mpt, room.RoomType, modelId);
            TextureRect? outlineIcon = topBar.RoomIcon.GetNodeOrNull<TextureRect>("Icon/Outline");
            if (outlineIcon != null)
            {
                if (outlinePath != null)
                {
                    outlineIcon.Texture = PreloadManager.Cache.GetCompressedTexture2D(outlinePath);
                    outlineIcon.Visible = true;
                }
                else
                {
                    outlineIcon.Visible = false;
                }
            }
        }
    }

    private static T? FindDescendant<T>(Node root) where T : Node
    {
        if (root is T hit)
            return hit;
        foreach (Node ch in root.GetChildren())
        {
            T? res = FindDescendant<T>(ch);
            if (res != null)
                return res;
        }
        return null;
    }

    private static SandboxScenario BuildPracticeScenario(AbstractRoom room, RunState state, string altSeed, decimal hpMultiplier)
    {
        return room switch
        {
            CombatRoom cr => BuildCombatPracticeScenario(cr, state, altSeed, hpMultiplier),
            EventRoom er => new SandboxScenario
            {
                RoomKind = SandboxRoomKind.Event,
                CanonicalEvent = er.CanonicalEvent.CanonicalInstance,
                AltSeed = altSeed,
                CandidateLabel = "Current State",
                TargetName = GuideResolver.SafeLocText(er.CanonicalEvent.Title, er.CanonicalEvent.Id.Entry),
                IsWhatIf = false,
                OriginFloor = state.TotalFloor,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(room), $"Unexpected staged room type: {room.GetType().Name}"),
        };
    }

    private static SandboxScenario BuildCombatPracticeScenario(
        CombatRoom cr,
        RunState state,
        string altSeed,
        decimal hpMultiplier)
    {
        EncounterModel canonical = cr.Encounter.CanonicalInstance;
        string baseName = GuideResolver.SafeLocText(canonical.Title, canonical.Id.Entry);
        return new SandboxScenario
        {
            RoomKind = SandboxRoomKind.Combat,
            CanonicalEncounter = canonical,
            EnemyHpMultiplier = hpMultiplier,
            ParentEventIdOverride = cr.ParentEventId,
            ShouldResumeParentEventOverride = cr.ShouldResumeParentEventAfterCombat,
            AltSeed = altSeed,
            CandidateLabel = "Current State",
            TargetName = SpecialFightLogic.FormatTargetName(new[] { baseName }, hpMultiplier),
            IsWhatIf = false,
            OriginFloor = state.TotalFloor,
        };
    }

    /// <summary>
    /// Programmatic hook used by LiveVerifyMod to drive staging screen verification without mouse clicking.
    /// </summary>
    internal static NStagingScreen? GetActiveScreenForTest() =>
        IsStagingActive ? _activeScreen : null;

    internal static void ConfirmEnterRealForTest()
    {
        if (!IsStagingActive) return;
        Button? enterBtn = FindButtonByName(_activeScreen!, "TrainModeStagingEnterRealBtn");
        enterBtn?.EmitSignal(BaseButton.SignalName.Pressed);
    }

    private static Button? FindButtonByName(Node root, string name)
    {
        if (root is Button b && b.Name == name)
            return b;
        foreach (Node child in root.GetChildren())
        {
            Button? hit = FindButtonByName(child, name);
            if (hit != null) return hit;
        }
        return null;
    }
}

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;

namespace TrainMode.Staging;

/// <summary>
/// Intercepts singleplayer room entry right before any room-internal RNG runs, presents
/// NStagingScreen with DLL-extracted guides and unlimited detached alt-seed practice,
/// and releases control to vanilla EnterRoomInternal once the player clicks Enter Real Room.
/// </summary>
internal static class StagingController
{
    private static readonly MethodInfo EnterRoomInternalMethod =
        Reflect.Method(typeof(RunManager), "EnterRoomInternal", new[] { typeof(AbstractRoom), typeof(bool) });

    private static readonly FieldInfo RunManagerStateField =
        Reflect.Field(typeof(RunManager), "<State>k__BackingField");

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
        if (room is MapRoom)
            return false;
        if (!rm.IsSingleplayerOrFakeMultiplayer)
            return false;
        RunState? state = RunManagerStateField.GetValue(rm) as RunState;
        if (state == null || state.Players.Count != 1)
            return false;
        if (!TrainModeConfig.StageUtilityRooms && room is MerchantRoom or TreasureRoom or RestSiteRoom)
            return false;
        return true;
    }

    internal static async Task RunStagingGateAsync(RunManager rm, AbstractRoom room, bool isRestoringRoomStackBase)
    {
        RunState state = (RunState)RunManagerStateField.GetValue(rm)!;
        NRun? nRun = NRun.Instance;
        if (nRun == null)
        {
            await ApproveAndEnter(rm, room, isRestoringRoomStackBase);
            return;
        }

        // Unpause action executor so UI clicks & TopBar remain responsive during staging.
        rm.ActionExecutor.Unpause();
        NMapScreen.Instance?.SetTravelEnabled(enabled: false);

        var altSeeds = new AltSeedSession(state.Rng.StringSeed);
        string guideText = BuildGuideText(room, state);

        var proceedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool wasFadedOut = NGame.Instance?.Transition.InTransition == true;

        var screen = new NStagingScreen(
            room,
            state,
            altSeeds,
            guideText,
            onEnterReal: () => proceedTcs.TrySetResult(),
            onRunAltSeed: async (seed, _) =>
            {
                SandboxScenario scenario = BuildPracticeScenario(room, state, seed);
                SandboxRunSummary summary = await DetachedSandboxRunner.RunAsync(scenario);
                altSeeds.RecordSummary(summary);
            });

        _activeScreen = screen;
        nRun.AddChild(screen);
        // Place just beneath GlobalUi so TopBar (Deck, Map, Settings, Potions) stays visible & clickable.
        int globalUiIdx = nRun.GlobalUi.GetIndex();
        nRun.MoveChild(screen, Math.Max(0, globalUiIdx));

        try
        {
            if (wasFadedOut)
                await rm.FadeIn(showTransition: true);

            await proceedTcs.Task;

            if (wasFadedOut)
                await rm.FadeOut();
        }
        finally
        {
            _activeScreen = null;
            if (GodotObject.IsInstanceValid(screen))
            {
                screen.GetParent()?.RemoveChild(screen);
                screen.QueueFree();
            }
        }

        rm.ActionExecutor.Pause();
        await ApproveAndEnter(rm, room, isRestoringRoomStackBase);
    }

    private static Task ApproveAndEnter(RunManager rm, AbstractRoom room, bool isRestoringRoomStackBase)
    {
        lock (ApprovedRooms)
            ApprovedRooms.Add(room);
        return (Task)EnterRoomInternalMethod.Invoke(rm, new object[] { room, isRestoringRoomStackBase })!;
    }

    private static string BuildGuideText(AbstractRoom room, RunState state) => room switch
    {
        CombatRoom cr => GuideResolver.BuildCombatGuide(cr.Encounter, state).FormatRichSummary(),
        EventRoom er => GuideResolver.BuildEventGuide(er.CanonicalEvent, state).FormatRichSummary(),
        _ => GuideResolver.BuildUtilityRoomGuide(room, state),
    };

    private static SandboxScenario BuildPracticeScenario(AbstractRoom room, RunState state, string altSeed)
    {
        return room switch
        {
            CombatRoom cr => new SandboxScenario
            {
                RoomKind = SandboxRoomKind.Combat,
                CanonicalEncounter = cr.Encounter.CanonicalInstance,
                AltSeed = altSeed,
                CandidateLabel = "Current State",
                TargetName = GuideResolver.SafeLocText(cr.Encounter.Title, cr.Encounter.Id.Entry),
            },
            EventRoom er => new SandboxScenario
            {
                RoomKind = SandboxRoomKind.Event,
                CanonicalEvent = er.CanonicalEvent.CanonicalInstance,
                AltSeed = altSeed,
                CandidateLabel = "Current State",
                TargetName = GuideResolver.SafeLocText(er.CanonicalEvent.Title, er.CanonicalEvent.Id.Entry),
            },
            MerchantRoom => new SandboxScenario
            {
                RoomKind = SandboxRoomKind.Shop,
                AltSeed = altSeed,
                CandidateLabel = "Current State",
                TargetName = "Merchant Shop",
            },
            TreasureRoom => new SandboxScenario
            {
                RoomKind = SandboxRoomKind.Treasure,
                AltSeed = altSeed,
                CandidateLabel = "Current State",
                TargetName = "Treasure Chest",
            },
            RestSiteRoom => new SandboxScenario
            {
                RoomKind = SandboxRoomKind.Combat,
                CanonicalEncounter = state.Act.BossEncounter.CanonicalInstance,
                AltSeed = altSeed,
                CandidateLabel = "Current State",
                TargetName = GuideResolver.SafeLocText(state.Act.BossEncounter.Title, "Act Boss"),
            },
            _ => new SandboxScenario
            {
                RoomKind = SandboxRoomKind.Combat,
                CanonicalEncounter = state.Act.BossEncounter.CanonicalInstance,
                AltSeed = altSeed,
                CandidateLabel = "Current State",
                TargetName = "Boss",
            },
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
        Button? enterBtn = FindButtonByPrefix(_activeScreen!, "Enter Real");
        enterBtn?.EmitSignal(BaseButton.SignalName.Pressed);
    }

    private static Button? FindButtonByPrefix(Node root, string prefix)
    {
        if (root is Button b && b.Text.StartsWith(prefix, StringComparison.Ordinal))
            return b;
        foreach (Node child in root.GetChildren())
        {
            Button? hit = FindButtonByPrefix(child, prefix);
            if (hit != null) return hit;
        }
        return null;
    }
}

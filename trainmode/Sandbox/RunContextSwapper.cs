using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.PeerInput;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Runs;

namespace TrainMode.Sandbox;

/// <summary>
/// Atomically swaps RunManager.Instance, CombatManager.Instance, ActiveScreenContext.Instance,
/// LocalContext.NetId, and NGame.Instance.RootSceneContainer between the real run and a
/// detached sandbox NRun without freeing the real NRun node or touching real-run listeners.
/// </summary>
internal static class RunContextSwapper
{
    private static readonly BindingFlags InstAll = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly FieldInfo RunManagerStateField =
        Reflect.Field(typeof(RunManager), "<State>k__BackingField");

    private static readonly MethodInfo InitializeSharedMethod =
        Reflect.Method(typeof(RunManager), "InitializeShared", new[]
        {
            typeof(INetGameService),
            typeof(PeerInputSynchronizer),
            typeof(bool),
            typeof(DateTimeOffset?),
            typeof(long),
            typeof(long),
            typeof(long),
            typeof(int),
        });

    private static readonly MethodInfo InitializeRunLobbyMethod =
        Reflect.Method(typeof(RunManager), "InitializeRunLobby");

    private static readonly Type RunLobbyPlayerType =
        InitializeRunLobbyMethod.GetParameters()[2].ParameterType.GetGenericArguments()[0];

    private static readonly FieldInfo CombatStateTrackerField =
        Reflect.Field(typeof(CombatManager), "<StateTracker>k__BackingField");

    private static readonly FieldInfo CombatHistoryField =
        Reflect.Field(typeof(CombatManager), "<History>k__BackingField");

    private static readonly FieldInfo CombatTurnStateField =
        Reflect.Field(typeof(CombatManager), "_turnState");

    private static readonly FieldInfo CombatTurnLoopTaskField =
        Reflect.Field(typeof(CombatManager), "_turnLoopTask");

    private static readonly FieldInfo CombatEffectDepthField =
        Reflect.Field(typeof(CombatManager), "_cardOrPotionEffectDepth");

    private static readonly FieldInfo CombatPlayerActionsDisabledField =
        Reflect.Field(typeof(CombatManager), "_playerActionsDisabled");

    private static readonly FieldInfo CombatIsPausedField =
        Reflect.Field(typeof(CombatManager), "<IsPaused>k__BackingField");

    private static readonly FieldInfo SceneContainerCurrentField =
        Reflect.Field(typeof(NSceneContainer), "_currentScene");

    private static readonly FieldInfo ActiveScreenUpdatedField =
        Reflect.Field(typeof(ActiveScreenContext), "Updated");

    private static readonly FieldInfo[] RunManagerInstanceFields =
        typeof(RunManager).GetFields(InstAll);

    private static readonly string[] CombatEventFieldNames =
    {
        "CombatSetUp",
        "CombatBegan",
        "CombatEnded",
        "CombatWon",
        "CreaturesChanged",
        "TurnStarted",
        "TurnEnded",
        "PlayerEndedTurn",
        "PlayerUnendedTurn",
        "AboutToSwitchToEnemyTurn",
        "PlayerActionsDisabledChanged",
    };

    private static readonly FieldInfo[] CombatEventFields =
        CombatEventFieldNames.Select(n => Reflect.Field(typeof(CombatManager), n)).ToArray();

    internal sealed class SavedContext
    {
        public readonly Dictionary<FieldInfo, object?> RunManagerFields = new();
        public readonly Dictionary<FieldInfo, object?> CombatEventValues = new();
        public object? SavedCombatStateTracker;
        public object? SavedCombatHistory;
        public object? SavedTurnState;
        public object? SavedTurnLoopTask;
        public object? SavedEffectDepth;
        public bool SavedPlayerActionsDisabled;
        public bool SavedCombatPaused;
        public Delegate? SavedActiveScreenUpdated;
        public ulong? SavedLocalNetId;
        public NRun? RealNRun;
        public Node.ProcessModeEnum RealProcessMode;
        public bool RealVisible;
        public NRun? SandboxNRun;
    }

    internal static SavedContext EnterSandbox(RunState sandboxState, Player sandboxPlayer)
    {
        var saved = new SavedContext();
        RunManager rm = RunManager.Instance;
        CombatManager cm = CombatManager.Instance;
        NGame? game = NGame.Instance;
        if (game == null)
            throw new InvalidOperationException("NGame.Instance is null.");

        // 1. Stash all RunManager fields and clear event delegates so sandbox cannot notify real NRun.
        foreach (FieldInfo fi in RunManagerInstanceFields)
        {
            saved.RunManagerFields[fi] = fi.GetValue(rm);
            if (typeof(Delegate).IsAssignableFrom(fi.FieldType))
                fi.SetValue(rm, null);
        }

        // 2. Stash CombatManager state and event delegates, then clear them before creating sandbox NRun.
        saved.SavedCombatStateTracker = CombatStateTrackerField.GetValue(cm);
        saved.SavedCombatHistory = CombatHistoryField.GetValue(cm);
        saved.SavedTurnState = CombatTurnStateField.GetValue(cm);
        saved.SavedTurnLoopTask = CombatTurnLoopTaskField.GetValue(cm);
        saved.SavedEffectDepth = CombatEffectDepthField.GetValue(cm);
        saved.SavedPlayerActionsDisabled = (bool)(CombatPlayerActionsDisabledField.GetValue(cm) ?? false);
        saved.SavedCombatPaused = (bool)(CombatIsPausedField.GetValue(cm) ?? false);

        foreach (FieldInfo ef in CombatEventFields)
        {
            saved.CombatEventValues[ef] = ef.GetValue(cm);
            ef.SetValue(cm, null);
        }

        // Reset combat manager internals cleanly for sandbox without touching real-run subscriptions.
        CombatTurnStateField.SetValue(cm, null);
        CombatTurnLoopTaskField.SetValue(cm, null);
        CombatEffectDepthField.SetValue(cm, new Dictionary<Player, int>());
        CombatPlayerActionsDisabledField.SetValue(cm, false);
        CombatIsPausedField.SetValue(cm, false);
        CombatHistoryField.SetValue(cm, new CombatHistory());
        CombatStateTrackerField.SetValue(cm, new CombatStateTracker(cm));

        // 3. Stash ActiveScreenContext listeners and clear them.
        saved.SavedActiveScreenUpdated = ActiveScreenUpdatedField.GetValue(ActiveScreenContext.Instance) as Delegate;
        ActiveScreenUpdatedField.SetValue(ActiveScreenContext.Instance, null);

        // 4. Stash LocalContext.NetId.
        saved.SavedLocalNetId = LocalContext.NetId;

        // 5. Suspend real NRun in place WITHOUT removing it from tree (preserves all screens/overlays/state).
        NRun? realNRun = NRun.Instance;
        saved.RealNRun = realNRun;
        if (realNRun != null)
        {
            saved.RealVisible = realNRun.Visible;
            saved.RealProcessMode = realNRun.ProcessMode;
            realNRun.Visible = false;
            realNRun.ProcessMode = Node.ProcessModeEnum.Disabled;
        }

        NHoverTipSet.Clear();

        // 6. Initialize RunManager for sandboxState (shouldSave: false, zero disk writes).
        RunManagerStateField.SetValue(rm, sandboxState);
        var netService = new NetSingleplayerGameService();
        var peerInput = new PeerInputSynchronizer(netService);
        InitializeSharedMethod.Invoke(rm, new object?[]
        {
            netService,
            peerInput,
            false, // shouldSave
            null,  // dailyTime
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            0L,
            0L,
            0,
        });
        Array emptyLobbyPlayers = Array.CreateInstance(RunLobbyPlayerType, 0);
        InitializeRunLobbyMethod.Invoke(rm, new object?[] { netService, sandboxState, emptyLobbyPlayers });
        rm.CombatReplayWriter.IsEnabled = false;
        LocalContext.NetId = sandboxPlayer.NetId;

        // 7. Create sandbox NRun and swap RootSceneContainer._currentScene without destroying realNRun.
        NRun sandboxNRun = NRun.Create(sandboxState);
        saved.SandboxNRun = sandboxNRun;
        NSceneContainer container = game.RootSceneContainer;
        SceneContainerCurrentField.SetValue(container, sandboxNRun);
        container.AddChildSafely(sandboxNRun);
        ActiveScreenContext.Instance.Update();

        return saved;
    }

    internal static void Restore(SavedContext saved)
    {
        RunManager rm = RunManager.Instance;
        CombatManager cm = CombatManager.Instance;
        NGame? game = NGame.Instance;

        // 1. Gracefully tear down any active sandbox combat turn loop while sandbox listeners are active.
        try { cm.Reset(graceful: true); }
        catch { /* ensure restore always completes */ }

        // 2. Clean up sandbox RunManager synchronizers before swapping back.
        try
        {
            rm.ActionQueueSet?.Reset();
            rm.ActionQueueSynchronizer?.Dispose();
            rm.PlayerChoiceSynchronizer?.Dispose();
            rm.RewardSynchronizer?.Dispose();
            rm.RewardsSetSynchronizer?.Dispose();
            rm.RestSiteSynchronizer?.Dispose();
            rm.FlavorSynchronizer?.Dispose();
            rm.ChecksumTracker?.Dispose();
            rm.CombatReplayWriter?.Dispose();
            rm.NetService?.Disconnect(NetError.Quit, now: false);
        }
        catch { /* ignore partial teardown errors */ }

        NHoverTipSet.Clear();
        if (NModalContainer.Instance?.OpenModal != null)
            NModalContainer.Instance.Clear();

        // 3. Remove and free sandbox NRun BEFORE restoring real event delegates so _ExitTree only affects sandbox.
        if (saved.SandboxNRun != null && GodotObject.IsInstanceValid(saved.SandboxNRun))
        {
            if (game != null)
                game.RootSceneContainer.RemoveChildSafely(saved.SandboxNRun);
            saved.SandboxNRun.QueueFreeSafely();
        }

        // 4. Restore CombatManager state & real event delegates.
        foreach (FieldInfo ef in CombatEventFields)
            ef.SetValue(cm, saved.CombatEventValues[ef]);
        CombatStateTrackerField.SetValue(cm, saved.SavedCombatStateTracker);
        CombatHistoryField.SetValue(cm, saved.SavedCombatHistory);
        CombatTurnStateField.SetValue(cm, saved.SavedTurnState);
        CombatTurnLoopTaskField.SetValue(cm, saved.SavedTurnLoopTask);
        CombatEffectDepthField.SetValue(cm, saved.SavedEffectDepth);
        CombatPlayerActionsDisabledField.SetValue(cm, saved.SavedPlayerActionsDisabled);
        CombatIsPausedField.SetValue(cm, saved.SavedCombatPaused);

        // 5. Restore ActiveScreenContext delegates & LocalContext.NetId.
        ActiveScreenUpdatedField.SetValue(ActiveScreenContext.Instance, saved.SavedActiveScreenUpdated);
        LocalContext.NetId = saved.SavedLocalNetId;

        // 6. Restore all RunManager fields (including _state, synchronizers, active timers, and events).
        foreach (var (fi, val) in saved.RunManagerFields)
            fi.SetValue(rm, val);

        // 7. Re-expose real NRun and refresh screen/audio state.
        if (game != null && saved.RealNRun != null && GodotObject.IsInstanceValid(saved.RealNRun))
        {
            SceneContainerCurrentField.SetValue(game.RootSceneContainer, saved.RealNRun);
            saved.RealNRun.ProcessMode = saved.RealProcessMode;
            saved.RealNRun.Visible = saved.RealVisible;
            try
            {
                saved.RealNRun.RunMusicController?.UpdateMusic();
                saved.RealNRun.RunMusicController?.UpdateTrack();
                saved.RealNRun.RunMusicController?.UpdateAmbience();
            }
            catch { /* audio reload optional */ }
        }

        ActiveScreenContext.Instance.Update();
    }
}

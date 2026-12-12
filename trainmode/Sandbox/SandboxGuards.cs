using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Achievements;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Save;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Vfx.Cards;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.Metrics;
using MegaCrit.Sts2.Core.Saves;
using TrainMode.Core;
using TrainMode.Refight;

namespace TrainMode.Sandbox;

internal static class SandboxSession
{
    internal static bool IsInSandbox { get; private set; }
    // Feature shutdown must never remove containment from a live or delayed practice call.
    internal static bool BlockPersistence => IsInSandbox || SandboxProfile.IsDetachedCall;
    internal static bool IsCurrent => IsInSandbox && !SandboxProfile.IsDetachedCall;
    internal static int PreHealEndHp { get; private set; } = -1;

    private static TaskCompletionSource<SandboxOutcome>? _completionTcs;
    private static bool _victoryArmed;
    private static CancellationTokenSource? _vfxWaitCts;
    private static readonly List<CancellationTokenSource> _linkedVfxCts = new();
    [ThreadStatic]
    private static int _cancellableVfxWaitDepth;

    internal static bool InCancellableVfxWait => _cancellableVfxWaitDepth > 0;

    internal static void Begin()
    {
        if (BlockPersistence)
            throw new InvalidOperationException("Cannot nest a practice session.");
        _vfxWaitCts = new CancellationTokenSource();
        _cancellableVfxWaitDepth = 0;
        PreHealEndHp = -1;
        _victoryArmed = false;
        _completionTcs = new TaskCompletionSource<SandboxOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        ModRuntime.Disabled += OnDisabled;
        IsInSandbox = true;
    }

    // Runtime shutdown applies to the active trial even when a retired callback triggered it.
    private static void OnDisabled() => _completionTcs?.TrySetResult(SandboxOutcome.Cancelled);

    private static void End()
    {
        CancelVfxWaits();
        DisposeVfxWaitCts();
        _cancellableVfxWaitDepth = 0;
        ModRuntime.Disabled -= OnDisabled;
        IsInSandbox = false;
        _completionTcs = null;
        _victoryArmed = false;
        PreHealEndHp = -1;
    }

    internal static void CompleteAndEnd(SandboxOutcome outcome)
    {
        TaskCompletionSource<SandboxOutcome>? tcs = _completionTcs;
        End();
        tcs?.TrySetResult(outcome);
    }

    internal static void EnterCancellableVfxWait() => _cancellableVfxWaitDepth++;

    internal static void ExitCancellableVfxWait()
    {
        if (_cancellableVfxWaitDepth > 0)
            _cancellableVfxWaitDepth--;
    }

    internal static CancellationToken LinkVfxCancellationToken(CancellationToken existing)
    {
        if (_vfxWaitCts == null)
            return existing;
        if (!existing.CanBeCanceled)
            return _vfxWaitCts.Token;
        var linked = CancellationTokenSource.CreateLinkedTokenSource(existing, _vfxWaitCts.Token);
        _linkedVfxCts.Add(linked);
        return linked.Token;
    }

    internal static void CancelVfxWaits()
    {
        try { _vfxWaitCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private static void DisposeVfxWaitCts()
    {
        foreach (CancellationTokenSource cts in _linkedVfxCts)
            cts.Dispose();
        _linkedVfxCts.Clear();
        _vfxWaitCts?.Dispose();
        _vfxWaitCts = null;
    }

    internal static Task<SandboxOutcome> WaitForCompletionAsync()
    {
        return _completionTcs?.Task ?? throw new InvalidOperationException("No active practice session.");
    }

    internal static void RecordPreHealHp(CombatState? state)
    {
        if (!IsCurrent || state == null ||
            !ReferenceEquals(state.RunState, RunManager.Instance.DebugOnlyGetState())) return;
        Player? me = LocalContext.GetMe(state);
        if (me != null)
            PreHealEndHp = me.Creature.CurrentHp;
    }

    internal static void NotifyCombatVictory(CombatRoom? room = null)
    {
        if (!IsCurrent || _victoryArmed) return;
        if (room != null && !ReferenceEquals(room.CombatState.RunState, RunManager.Instance.DebugOnlyGetState())) return;
        _victoryArmed = true;
        _completionTcs?.TrySetResult(SandboxOutcome.Victory);
    }

    internal static void NotifyDefeat()
    {
        if (!IsCurrent) return;
        _completionTcs?.TrySetResult(SandboxOutcome.Defeat);
    }

    internal static void NotifyEndedEarly()
    {
        if (!IsCurrent) return;
        _completionTcs?.TrySetResult(SandboxOutcome.EndedEarly);
    }

    internal static void NotifyCancelled()
    {
        if (!IsCurrent) return;
        _completionTcs?.TrySetResult(SandboxOutcome.Cancelled);
    }

    internal static void NotifyRoomCompleted()
    {
        if (!IsCurrent) return;
        _completionTcs?.TrySetResult(SandboxOutcome.Completed);
    }
}

[HarmonyPatch(typeof(SaveManager), "Instance", MethodType.Getter)]
internal static class SaveManager_Instance_SandboxGuard
{
    private static void Postfix(ref SaveManager __result)
    {
        if (SandboxProfile.IsDetachedCall)
            __result = SandboxProfile.CallingProfile!;
    }
}

[HarmonyPatch(typeof(SaveManager), "SaveRun")]
internal static class SaveManager_SaveRun_SandboxGuard
{
    private static bool Prefix(ref Task __result)
    {
        if (!SandboxSession.BlockPersistence) return true;
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(SaveManager), "SaveProgressFile")]
internal static class SaveManager_SaveProgressFile_SandboxGuard
{
    private static bool Prefix() => !SandboxSession.BlockPersistence;
}

[HarmonyPatch(typeof(SaveManager), "UpdateProgressAfterCombatWon")]
internal static class SaveManager_UpdateProgressAfterCombatWon_SandboxGuard
{
    private static bool Prefix() =>
        !SandboxSession.BlockPersistence && !(ModRuntime.Enabled && InvalidatedRunRegistry.IsCurrentRunInvalidated());
}

[HarmonyPatch(typeof(SaveManager), "UpdateProgressWithRunData")]
internal static class SaveManager_UpdateProgressWithRunData_SandboxGuard
{
    private static bool Prefix(SerializableRun serializableRun, ref PostRunProgressUpdateResult __result)
    {
        if (!SandboxSession.BlockPersistence &&
            (!ModRuntime.Enabled || (!InvalidatedRunRegistry.IsRunInvalidated(serializableRun) &&
                                     !InvalidatedRunRegistry.IsCurrentRunInvalidated())))
        {
            return true;
        }
        __result = PostRunProgressUpdateResult.Unsuccessful(serializableRun);
        return false;
    }
}

[HarmonyPatch(typeof(SaveManager), "DeleteCurrentRun")]
internal static class SaveManager_DeleteCurrentRun_SandboxGuard
{
    private static bool Prefix() => !SandboxSession.BlockPersistence;
}

[HarmonyPatch(typeof(SaveManager), "SaveRunHistory")]
internal static class SaveManager_SaveRunHistory_SandboxGuard
{
    private static bool Prefix() => !SandboxSession.BlockPersistence;
}

[HarmonyPatch(typeof(SaveManager), "IncrementNumReloads")]
internal static class SaveManager_IncrementNumReloads_SandboxGuard
{
    private static bool Prefix(ref Task __result)
    {
        if (!SandboxSession.BlockPersistence)
            return true;
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(AchievementsHelper), "CheckForDefeatedAllEnemiesAchievement")]
internal static class AchievementsHelper_DefeatedEnemies_SandboxGuard
{
    private static bool Prefix() =>
        !SandboxSession.BlockPersistence && !(ModRuntime.Enabled && InvalidatedRunRegistry.IsCurrentRunInvalidated());
}

[HarmonyPatch(typeof(AchievementsHelper), "AfterBossDefeated")]
internal static class AchievementsHelper_AfterBoss_SandboxGuard
{
    private static bool Prefix() =>
        !SandboxSession.BlockPersistence && !(ModRuntime.Enabled && InvalidatedRunRegistry.IsCurrentRunInvalidated());
}

[HarmonyPatch(typeof(AchievementsHelper), "AfterRunEnded")]
internal static class AchievementsHelper_AfterRunEnded_SandboxGuard
{
    private static bool Prefix() =>
        !SandboxSession.BlockPersistence && !(ModRuntime.Enabled && InvalidatedRunRegistry.IsCurrentRunInvalidated());
}

[HarmonyPatch(typeof(RunHistoryUtilities), "CreateRunHistoryEntry")]
internal static class RunHistoryUtilities_CreateRunHistoryEntry_SandboxGuard
{
    private static bool Prefix(SerializableRun run) =>
        !SandboxSession.BlockPersistence &&
        !(ModRuntime.Enabled && (InvalidatedRunRegistry.IsRunInvalidated(run) ||
                                 InvalidatedRunRegistry.IsCurrentRunInvalidated()));
}

[HarmonyPatch(typeof(MetricUtilities), "UploadRunMetrics", new[] { typeof(SerializableRun), typeof(bool), typeof(ulong) })]
internal static class MetricUtilities_UploadRunMetrics_SandboxGuard
{
    private static bool Prefix(SerializableRun run) =>
        !SandboxSession.BlockPersistence &&
        !(ModRuntime.Enabled && (InvalidatedRunRegistry.IsRunInvalidated(run) ||
                                 InvalidatedRunRegistry.IsCurrentRunInvalidated()));
}

[HarmonyPatch(typeof(StatsManager), "IncrementArchitectDamage")]
internal static class StatsManager_IncrementArchitectDamage_SandboxGuard
{
    private static bool Prefix() =>
        !SandboxSession.BlockPersistence && !(ModRuntime.Enabled && InvalidatedRunRegistry.IsCurrentRunInvalidated());
}

[HarmonyPatch(typeof(RunManager), "WriteReplay")]
internal static class RunManager_WriteReplay_SandboxGuard
{
    private static bool Prefix() => !SandboxSession.BlockPersistence;
}

[HarmonyPatch(typeof(RunManager), "OnEnded")]
internal static class RunManager_OnEnded_SandboxGuard
{
    private static bool Prefix(ref PostRunProgressUpdateResult __result)
    {
        if (!SandboxSession.BlockPersistence) return true;
        __result = default;
        return false;
    }
}

// Trial.DoubleDown and the pause menu both use this global modal. Vanilla's confirmation
// abandons whichever run happens to be current when pressed, even if practice has ended.
[HarmonyPatch(typeof(NModalContainer), "Add")]
internal static class NModalContainer_Add_SandboxGuard
{
    private static bool Prefix(Node modalToCreate)
    {
        if (!SandboxSession.BlockPersistence) return true;
        if (SandboxSession.IsCurrent && modalToCreate is not NAbandonRunConfirmPopup) return true;
        modalToCreate?.QueueFreeSafely();
        if (SandboxSession.IsCurrent)
            DetachedSandboxRunner.ConfirmPracticeExit();
        return false;
    }
}

[HarmonyPatch(typeof(RunManager), "Abandon")]
internal static class RunManager_Abandon_SandboxGuard
{
    private static bool Prefix()
    {
        if (!SandboxSession.BlockPersistence) return true;
        SandboxSession.NotifyCancelled();
        return false;
    }
}

[HarmonyPatch(typeof(Hook), "AfterCombatEnd")]
internal static class Hook_AfterCombatEnd_SandboxGuard
{
    private static void Prefix(CombatState combatState)
    {
        if (SandboxSession.BlockPersistence)
            SandboxSession.RecordPreHealHp(combatState);
        else if (ModRuntime.Enabled)
            RunStateRecorder.OnRealCombatPreHeal(combatState);
    }
}

[HarmonyPatch(typeof(NCombatUi), "OnCombatWon")]
internal static class NCombatUi_OnCombatWon_SandboxGuard
{
    private static bool Prefix(CombatRoom room)
    {
        if (!SandboxSession.BlockPersistence) return true;
        SandboxSession.NotifyCombatVictory(room);
        return false;
    }
}

[HarmonyPatch(typeof(CombatRoom), "OfferRoomEndRewards")]
internal static class CombatRoom_OfferRoomEndRewards_SandboxGuard
{
    private static bool Prefix(CombatRoom __instance, ref Task __result)
    {
        if (!SandboxSession.BlockPersistence) return true;
        SandboxSession.NotifyCombatVictory(__instance);
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(NRun), "ShowGameOverScreen")]
internal static class NRun_ShowGameOverScreen_SandboxGuard
{
    private static bool Prefix(NRun __instance)
    {
        if (!SandboxSession.BlockPersistence) return true;
        if (ReferenceEquals(__instance, NRun.Instance)) SandboxSession.NotifyDefeat();
        return false;
    }
}

[HarmonyPatch(typeof(CombatManager), "LoseCombat")]
internal static class CombatManager_LoseCombat_SandboxGuard
{
    private static bool Prefix() => !SandboxProfile.IsDetachedCall;

    private static void Postfix()
    {
        if (SandboxSession.IsCurrent)
            SandboxSession.NotifyDefeat();
    }
}

[HarmonyPatch(typeof(RunManager), "Proceed")]
internal static class RunManager_Proceed_SandboxGuard
{
    private static bool Prefix()
    {
        if (!SandboxSession.BlockPersistence) return true;
        SandboxSession.NotifyRoomCompleted();
        return false;
    }
}

[HarmonyPatch(typeof(RunManager), "ProceedFromTerminalRewardsScreen")]
internal static class RunManager_ProceedTerminal_SandboxGuard
{
    private static bool Prefix()
    {
        if (!SandboxSession.BlockPersistence) return true;
        SandboxSession.NotifyCombatVictory();
        return false;
    }
}

[HarmonyPatch(typeof(RunManager), "ProceedFromTerminalRewardsScreenAsync")]
internal static class RunManager_ProceedTerminalAsync_SandboxGuard
{
    private static bool Prefix(ref Task __result)
    {
        if (!SandboxSession.BlockPersistence) return true;
        SandboxSession.NotifyCombatVictory();
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(NMapScreen), "Open")]
internal static class NMapScreen_Open_SandboxGuard
{
    private static bool Prefix(NMapScreen __instance, bool isOpenedFromTopBar, ref NMapScreen __result)
    {
        if (!SandboxSession.BlockPersistence) return true;
        if (isOpenedFromTopBar && SandboxSession.IsCurrent)
        {
            // Allow inspecting the map via M / top-bar Map button mid-sandbox without exiting
            // the sample event/combat; keep travel disabled so closing returns straight to the room.
            __instance.SetTravelEnabled(enabled: false);
            return true;
        }
        __result = __instance;
        SandboxSession.NotifyRoomCompleted();
        return false;
    }
}

[HarmonyPatch(typeof(NGame), "ReturnToMainMenu")]
internal static class NGame_ReturnToMainMenu_SandboxGuard
{
    private static bool Prefix(ref Task __result)
    {
        if (DetachedSandboxRunner.AbortForMainMenu()) return true;
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(NGame), "GoToTimeline")]
internal static class NGame_GoToTimeline_SandboxGuard
{
    private static bool Prefix(ref Task __result)
    {
        if (DetachedSandboxRunner.AbortForMainMenu()) return true;
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(NCardExhaustQuickVfx), "PlayAnimation")]
internal static class NCardExhaustQuickVfx_PlayAnimation_SandboxGuard
{
    private static void Prefix(out bool __state)
    {
        __state = SandboxSession.IsCurrent;
        if (__state)
            SandboxSession.EnterCancellableVfxWait();
    }

    private static void Postfix(bool __state)
    {
        if (__state)
            SandboxSession.ExitCancellableVfxWait();
    }
}

[HarmonyPatch(typeof(Cmd), "Wait", new[] { typeof(float), typeof(CancellationToken), typeof(bool) })]
internal static class Cmd_Wait_SandboxVfxGuard
{
    private static void Prefix(ref CancellationToken cancelToken)
    {
        if (SandboxSession.IsCurrent && SandboxSession.InCancellableVfxWait)
            cancelToken = SandboxSession.LinkVfxCancellationToken(cancelToken);
    }
}

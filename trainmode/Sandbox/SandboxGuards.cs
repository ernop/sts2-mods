using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Achievements;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Save;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using TrainMode.Core;

namespace TrainMode.Sandbox;

internal static class SandboxSession
{
    internal static bool IsInSandbox { get; private set; }
    internal static int PreHealEndHp { get; private set; } = -1;

    private static TaskCompletionSource<SandboxOutcome>? _completionTcs;
    private static bool _victoryArmed;

    internal static void Begin()
    {
        IsInSandbox = true;
        PreHealEndHp = -1;
        _victoryArmed = false;
        _completionTcs = new TaskCompletionSource<SandboxOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal static void End()
    {
        IsInSandbox = false;
        _completionTcs = null;
        _victoryArmed = false;
        PreHealEndHp = -1;
    }

    internal static Task<SandboxOutcome> WaitForCompletionAsync()
    {
        return _completionTcs?.Task ?? Task.FromResult(SandboxOutcome.EndedEarly);
    }

    internal static void RecordPreHealHp(CombatState? state)
    {
        if (!IsInSandbox || state == null) return;
        Player? me = LocalContext.GetMe(state);
        if (me != null)
            PreHealEndHp = me.Creature.CurrentHp;
    }

    internal static void NotifyCombatVictory()
    {
        if (!IsInSandbox || _victoryArmed) return;
        _victoryArmed = true;
        _completionTcs?.TrySetResult(SandboxOutcome.Victory);
    }

    internal static void NotifyDefeat()
    {
        if (!IsInSandbox) return;
        _completionTcs?.TrySetResult(SandboxOutcome.Defeat);
    }

    internal static void NotifyEndedEarly()
    {
        if (!IsInSandbox) return;
        _completionTcs?.TrySetResult(SandboxOutcome.EndedEarly);
    }

    internal static void NotifyCancelled()
    {
        if (!IsInSandbox) return;
        _completionTcs?.TrySetResult(SandboxOutcome.Cancelled);
    }

    internal static void NotifyRoomCompleted()
    {
        if (!IsInSandbox) return;
        _completionTcs?.TrySetResult(SandboxOutcome.Completed);
    }
}

[HarmonyPatch(typeof(SaveManager), "SaveRun")]
internal static class SaveManager_SaveRun_SandboxGuard
{
    private static bool Prefix(ref Task __result)
    {
        if (!ModRuntime.Enabled || !SandboxSession.IsInSandbox) return true;
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(SaveManager), "SaveProgressFile")]
internal static class SaveManager_SaveProgressFile_SandboxGuard
{
    private static bool Prefix() => !(ModRuntime.Enabled && SandboxSession.IsInSandbox);
}

[HarmonyPatch(typeof(SaveManager), "UpdateProgressAfterCombatWon")]
internal static class SaveManager_UpdateProgressAfterCombatWon_SandboxGuard
{
    private static bool Prefix() => !(ModRuntime.Enabled && SandboxSession.IsInSandbox);
}

[HarmonyPatch(typeof(SaveManager), "DeleteCurrentRun")]
internal static class SaveManager_DeleteCurrentRun_SandboxGuard
{
    private static bool Prefix() => !(ModRuntime.Enabled && SandboxSession.IsInSandbox);
}

[HarmonyPatch(typeof(SaveManager), "SaveRunHistory")]
internal static class SaveManager_SaveRunHistory_SandboxGuard
{
    private static bool Prefix() => !(ModRuntime.Enabled && SandboxSession.IsInSandbox);
}

[HarmonyPatch(typeof(SaveManager), "IncrementNumReloads")]
internal static class SaveManager_IncrementNumReloads_SandboxGuard
{
    private static bool Prefix(ref Task __result)
    {
        if (!ModRuntime.Enabled || !SandboxSession.IsInSandbox) return true;
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(AchievementsHelper), "CheckForDefeatedAllEnemiesAchievement")]
internal static class AchievementsHelper_DefeatedEnemies_SandboxGuard
{
    private static bool Prefix() => !(ModRuntime.Enabled && SandboxSession.IsInSandbox);
}

[HarmonyPatch(typeof(AchievementsHelper), "AfterBossDefeated")]
internal static class AchievementsHelper_AfterBoss_SandboxGuard
{
    private static bool Prefix() => !(ModRuntime.Enabled && SandboxSession.IsInSandbox);
}

[HarmonyPatch(typeof(RunManager), "WriteReplay")]
internal static class RunManager_WriteReplay_SandboxGuard
{
    private static bool Prefix() => !(ModRuntime.Enabled && SandboxSession.IsInSandbox);
}

[HarmonyPatch(typeof(RunManager), "OnEnded")]
internal static class RunManager_OnEnded_SandboxGuard
{
    private static bool Prefix(ref PostRunProgressUpdateResult __result)
    {
        if (!ModRuntime.Enabled || !SandboxSession.IsInSandbox) return true;
        __result = default;
        return false;
    }
}

[HarmonyPatch(typeof(Hook), "AfterCombatEnd")]
internal static class Hook_AfterCombatEnd_SandboxGuard
{
    private static void Prefix(CombatState combatState)
    {
        if (!ModRuntime.Enabled)
            return;
        if (SandboxSession.IsInSandbox)
            SandboxSession.RecordPreHealHp(combatState);
        else
            RunStateRecorder.OnRealCombatPreHeal(combatState);
    }
}

[HarmonyPatch(typeof(NCombatUi), "OnCombatWon")]
internal static class NCombatUi_OnCombatWon_SandboxGuard
{
    private static bool Prefix()
    {
        if (!ModRuntime.Enabled || !SandboxSession.IsInSandbox) return true;
        SandboxSession.NotifyCombatVictory();
        return false;
    }
}

[HarmonyPatch(typeof(CombatRoom), "OfferRoomEndRewards")]
internal static class CombatRoom_OfferRoomEndRewards_SandboxGuard
{
    private static bool Prefix(ref Task __result)
    {
        if (!ModRuntime.Enabled || !SandboxSession.IsInSandbox) return true;
        SandboxSession.NotifyCombatVictory();
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(NRun), "ShowGameOverScreen")]
internal static class NRun_ShowGameOverScreen_SandboxGuard
{
    private static bool Prefix()
    {
        if (!ModRuntime.Enabled || !SandboxSession.IsInSandbox) return true;
        SandboxSession.NotifyDefeat();
        return false;
    }
}

[HarmonyPatch(typeof(CombatManager), "LoseCombat")]
internal static class CombatManager_LoseCombat_SandboxGuard
{
    private static void Postfix()
    {
        if (ModRuntime.Enabled && SandboxSession.IsInSandbox)
            SandboxSession.NotifyDefeat();
    }
}

[HarmonyPatch(typeof(RunManager), "Proceed")]
internal static class RunManager_Proceed_SandboxGuard
{
    private static bool Prefix()
    {
        if (!ModRuntime.Enabled || !SandboxSession.IsInSandbox) return true;
        SandboxSession.NotifyRoomCompleted();
        return false;
    }
}

[HarmonyPatch(typeof(RunManager), "ProceedFromTerminalRewardsScreen")]
internal static class RunManager_ProceedTerminal_SandboxGuard
{
    private static bool Prefix()
    {
        if (!ModRuntime.Enabled || !SandboxSession.IsInSandbox) return true;
        SandboxSession.NotifyCombatVictory();
        return false;
    }
}

[HarmonyPatch(typeof(RunManager), "ProceedFromTerminalRewardsScreenAsync")]
internal static class RunManager_ProceedTerminalAsync_SandboxGuard
{
    private static bool Prefix(ref Task __result)
    {
        if (!ModRuntime.Enabled || !SandboxSession.IsInSandbox) return true;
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
        if (!ModRuntime.Enabled || !SandboxSession.IsInSandbox) return true;
        if (isOpenedFromTopBar)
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

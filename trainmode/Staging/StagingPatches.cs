using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;

namespace TrainMode.Staging;

[HarmonyPatch(typeof(RunManager), "EnterRoomInternal")]
internal static class RunManager_EnterRoomInternal_StagingPatch
{
    private static bool Prefix(RunManager __instance, AbstractRoom room, bool isRestoringRoomStackBase, ref Task __result)
    {
        if (!ModRuntime.Enabled) return true;
        RunStateRecorder.EnsureSubscribed();
        if (StagingController.ConsumeApprovedRealRoom(room))
            return true;
        if (!StagingController.ShouldStage(__instance, room, isRestoringRoomStackBase))
        {
            if (room is CombatRoom unStagedCombat && !isRestoringRoomStackBase && !room.IsPreFinished)
            {
                if (StatsMode.StatsModeController.ShouldRunDoubleFight(__instance, unStagedCombat))
                {
                    __result = StatsMode.StatsModeController.RunDoubleFightAsync(__instance, unStagedCombat, null);
                    return false;
                }
                StagingController.PrepareRealCombat(__instance, unStagedCombat, null);
            }
            else
            {
                if (!Sandbox.SandboxSession.IsInSandbox && !isRestoringRoomStackBase && room is not MapRoom)
                    Sandbox.SpecialFightSession.ClearRealCombat();
                Refight.RefightController.OnNonCombatRealRoomEntering(room, isRestoringRoomStackBase);
            }
            return true;
        }

        __result = StagingController.RunStagingGateAsync(__instance, room, isRestoringRoomStackBase);
        return false;
    }
}

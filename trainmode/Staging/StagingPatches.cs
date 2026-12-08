using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace TrainMode.Staging;

[HarmonyPatch(typeof(RunManager), "EnterRoomInternal")]
internal static class RunManager_EnterRoomInternal_StagingPatch
{
    private static bool Prefix(RunManager __instance, AbstractRoom room, bool isRestoringRoomStackBase, ref Task __result)
    {
        if (!ModRuntime.Enabled) return true;
        if (StagingController.ConsumeApprovedRealRoom(room))
            return true;
        if (!StagingController.ShouldStage(__instance, room, isRestoringRoomStackBase))
            return true;

        __result = StagingController.RunStagingGateAsync(__instance, room, isRestoringRoomStackBase);
        return false;
    }
}

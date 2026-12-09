using MegaCrit.Sts2.Core.Debug;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace TrainMode;

// Training Mode — non-game-impacting training and probability overlay for Slay the Spire 2.
//
// Four pillars:
//   1. Combat & Event Staging & Alt-Seed Practice — intercepts combat and event entry after floor commit
//      and before any room/combat/event RNG runs, displays odds, hoverable monster behavior graph,
//      and repeatable alternative-seed practice before entering the real room once.
//   2. Decision-Point What-If Simulator — from card rewards, rewards screen, shops (multi-item visual
//      package builder), rest sites, and events, simulate hypothetical choices against the Act Boss or
//      any public-legal Elite or Hallway using alt seeds and compare results.
//   3. Map Hover Predictor — mouseover any map node to see the exact ex-seed room-type and
//      encounter/event distribution derived solely from canonical Act pools and public run history.
//   4. Post-Fight Refight & Live Combat Monster Graph — hover any live combat enemy for its state-machine
//      behavior graph; refight any finished fight from its exact pre-combat snapshot (or opt-in to accept
//      a winning refight on an invalidated run).
[ModInitializer(nameof(Init))]
public static class TrainModeMod
{
    public const string TestedGameVersion = "v0.114.0";

    public static void Init()
    {
        if (!ModRuntime.TryEnable(typeof(TrainModeMod).Assembly))
            return;

        WhatIf.WhatIfHost.Initialize();
        Staging.PostCombatDebriefHost.Initialize();
        Guides.CombatMonsterHoverHost.Initialize();
        Refight.RefightController.Initialize();
        Core.RunStateRecorder.Initialize();

        string? gameVersion = ReleaseInfoManager.Instance.ReleaseInfo?.Version;
        string versionNote = gameVersion == TestedGameVersion
            ? ""
            : $" — NOTE: game '{gameVersion ?? "unknown"}' is not the tested {TestedGameVersion}; re-verify";
        Log.Info($"[TrainingMode] loaded — staging={TrainModeConfig.RoomStagingEnabled}, " +
                 $"whatif={TrainModeConfig.WhatIfSimEnabled}, " +
                 $"predictor={TrainModeConfig.MapHoverPredictorEnabled}, " +
                 $"graph={TrainModeConfig.MonsterHoverGraphEnabled}, " +
                 $"refight={TrainModeConfig.PostFightRefightEnabled}, " +
                 $"acceptRefight={TrainModeConfig.AllowAcceptRefightResult}{versionNote}");
    }
}

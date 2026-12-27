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
//   3. Public map estimates for reachable nodes.
//   4. Monster behavior graphs and practice-only replays of completed fights.
[ModInitializer(nameof(Init))]
public static class TrainModeMod
{
    public const string TestedGameVersion = "v0.115.0";

    public static void Init()
    {
        if (!ModRuntime.TryEnable(typeof(TrainModeMod).Assembly))
            return;

        WhatIf.WhatIfHost.Initialize();
        Staging.PostCombatDebriefHost.Initialize();
        Guides.CombatMonsterHoverHost.Initialize();
        Refight.RefightController.Initialize();
        StatsMode.StatsModeController.Initialize();
        Core.RunStateRecorder.Initialize();

        string? gameVersion = ReleaseInfoManager.Instance.ReleaseInfo?.Version;
        string versionNote = gameVersion == TestedGameVersion
            ? ""
            : $" — NOTE: game '{gameVersion ?? "unknown"}' is not the tested {TestedGameVersion}; re-verify";
        Log.Info($"[TrainingMode] loaded — staging={TrainModeConfig.RoomStagingEnabled}, " +
                 $"stageEvents={TrainModeConfig.StageEvents}, " +
                 $"whatif={TrainModeConfig.WhatIfSimEnabled}, " +
                 $"predictor={TrainModeConfig.MapHoverPredictorEnabled}, " +
                 $"graph={TrainModeConfig.MonsterHoverGraphEnabled}, " +
                 $"refight={TrainModeConfig.PostFightRefightEnabled}, " +
                 $"statsMode={TrainModeConfig.StatsModeEnabled}{versionNote}");
    }
}

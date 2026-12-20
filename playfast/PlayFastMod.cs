using MegaCrit.Sts2.Core.Debug;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace PlayFast;

// Play Fast — presentation-only pacing mod for Slay the Spire 2.
//
// Strips dead-air waits, slow fades, and unskippable UI animation locks across three
// independently toggleable pillars in Settings -> General (persisted in user://playfast.cfg):
//   1. Combat & End Turn — removes turn/combat-start dead pauses, HP bar entrance delays,
//      rapid-fades turn banners, trims per-enemy wrapper padding (while leaving enemy move
//      animations readable), and speeds up combat HUD, card draw, shuffles, powers, potions,
//      orbs, and status previews.
//   2. Game Over & Post-Run — speeds up the death dissolve, score lines, badges, unlock bar,
//      discoveries, and return-to-menu / Timeline transitions.
//   3. Rooms, Rewards & Transitions — skips the startup intro logo, speeds up main-menu/room
//      fades, map travel, start-of-act scroll, post-combat reward delay, campfire rest/smith,
//      shop, events, and treasure animations.
//      Intentionally leaves NCardRewardSelectionScreen's 0.35s click guard untouched.
//
// Never touches Engine.TimeScale, networking/save Task.Delay loops, RNG, or combat rules.
[ModInitializer(nameof(Init))]
public static class PlayFastMod
{
    public const string TestedGameVersion = "v0.115.0";

    public static void Init()
    {
        if (!ModRuntime.TryEnable(typeof(PlayFastMod).Assembly))
            return;

        string? gameVersion = ReleaseInfoManager.Instance.ReleaseInfo?.Version;
        string versionNote = gameVersion == TestedGameVersion
            ? ""
            : $" — NOTE: game '{gameVersion ?? "unknown"}' is not the tested {TestedGameVersion}; re-verify";
        Log.Info($"[PlayFast] loaded — combat={PlayFastConfig.FastCombat}, " +
                 $"gameover={PlayFastConfig.FastGameOver}, rooms={PlayFastConfig.FastRooms}{versionNote}");
    }
}

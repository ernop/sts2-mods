using System;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using TrainMode.Core;
using TrainMode.Sandbox;
using TrainMode.UI;

namespace TrainMode.StatsMode;

[HarmonyPatch(typeof(RunManager), "SetUpNewSingleplayer")]
internal static class RunManager_SetUpNewSingleplayer_StatsModePatch
{
    private static void Postfix(RunManager __instance, RunState state, DateTimeOffset? dailyTime)
    {
        if (!ModRuntime.Enabled) return;
        StatsModeController.OnNewSingleplayerRunSetUp(__instance, state, dailyTime);
    }
}

[HarmonyPatch(typeof(RunManager), "SetUpSavedSingleplayer")]
internal static class RunManager_SetUpSavedSingleplayer_StatsModePatch
{
    private static void Postfix(RunState state, SerializableRun save)
    {
        if (!ModRuntime.Enabled) return;
        StatsModeController.OnSavedSingleplayerRunLoaded(state, save);
    }
}

[HarmonyPatch(typeof(RunManager), "CleanUp")]
internal static class RunManager_CleanUp_StatsModePatch
{
    private static void Postfix()
    {
        if (!ModRuntime.Enabled) return;
        StatsModeController.OnRunCleanedUp();
    }
}

[HarmonyPatch(typeof(RunManager), "EnterAct")]
internal static class RunManager_EnterAct_StatsModePatch
{
    private static void Postfix(int currentActIndex, ref Task __result)
    {
        if (!ModRuntime.Enabled || SandboxSession.BlockPersistence || StatsModeController.IsCommittingOutcome)
            return;
        if (currentActIndex != 0)
            return;

        Task original = __result;
        __result = NotifyAfterEnterActAsync(original, currentActIndex);
    }

    private static async Task NotifyAfterEnterActAsync(Task original, int currentActIndex)
    {
        await original;
        if (ModRuntime.Enabled)
            StatsModeController.OnActEntered(currentActIndex);
    }
}

[HarmonyPatch(typeof(NCharacterSelectScreen), "_Ready")]
internal static class NCharacterSelectScreen_Ready_StatsModePatch
{
    private const string ToggleName = "TrainModeStatsModeCharSelectToggle";

    private static void Postfix(NCharacterSelectScreen __instance)
    {
        if (!ModRuntime.Enabled) return;
        if (__instance.GetNodeOrNull<Button>(ToggleName) != null)
            return;

        var btn = new Button
        {
            Name = ToggleName,
            FocusMode = Control.FocusModeEnum.All,
            ZIndex = 20,
        };
        SyncButton(btn);
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            if (!ModRuntime.Enabled) return;
            StatsModeRunConfig initial = StatsModeController.UpcomingConfig.IsModified
                ? StatsModeController.UpcomingConfig
                : new StatsModeRunConfig(StatsFightRule.BestOf2, 1m);
            NStatsModeSetupScreen.Open(initial, (confirmed, config) =>
            {
                if (!confirmed) return;
                StatsModeController.SetUpcomingConfigFromCharSelect(config);
                if (GodotObject.IsInstanceValid(btn))
                    SyncButton(btn);
            });
        }));

        Action onChanged = () =>
        {
            if (GodotObject.IsInstanceValid(btn))
                SyncButton(btn);
        };
        TrainModeConfig.Changed += onChanged;
        StatsModeController.UpcomingConfigChanged += onChanged;
        btn.TreeExiting += () =>
        {
            TrainModeConfig.Changed -= onChanged;
            StatsModeController.UpcomingConfigChanged -= onChanged;
        };

        __instance.AddChild(btn);
        PositionButton(__instance, btn);
        Action onResize = () => PositionButton(__instance, btn);
        __instance.Resized += onResize;
        btn.TreeExiting += () =>
        {
            if (GodotObject.IsInstanceValid(__instance))
                __instance.Resized -= onResize;
        };
    }

    private static void SyncButton(Button btn)
    {
        StatsModeRunConfig upcoming = StatsModeController.UpcomingConfig;
        bool active = upcoming.IsModified;
        btn.Text = active
            ? upcoming.FormatBadgeText()
            : (TrainModeConfig.StatsModeEnabled ? "Stats Mode setup: On" : "Stats Mode: Off");
        btn.TooltipText = active
            ? $"Upcoming run: {upcoming.FormatBadgeText()}."
            : "Run-start Stats Mode options (Easy Best of 2, Hard Worst of 2, encounter scopes, and enemy HP weight).";
        TrainModeStyle.StyleActionButton(
            btn,
            active ? ActionButtonRole.SafeTest : ActionButtonRole.Neutral,
            TrainModeStyle.SizeCaption,
            minHeight: 38f,
            radius: 7,
            padH: 14,
            padV: 5);
    }

    private static void PositionButton(NCharacterSelectScreen screen, Button btn)
    {
        if (!GodotObject.IsInstanceValid(screen) || !GodotObject.IsInstanceValid(btn))
            return;
        Vector2 min = btn.GetCombinedMinimumSize();
        btn.Size = min;
        btn.Position = new Vector2(28f, 28f);
    }
}

// Installing a resolved pair is not a player reload. Vanilla also writes the
// supplied save immediately, before the selected outcome is mounted.
[HarmonyPatch(typeof(SaveManager), "IncrementNumReloads")]
internal static class SaveManager_StatsCommitPatch
{
    private static bool Prefix(ref Task __result)
    {
        if (!StatsModeController.IsCommittingOutcome) return true;
        __result = Task.CompletedTask;
        return false;
    }
}

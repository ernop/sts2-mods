using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace LiveVerify;

internal sealed class ShowcaseConfig
{
    public string SavePath { get; set; } = "";
    public string Mode { get; set; } = "run";
    public string StoreDir { get; set; } = "";
    public string OutputDir { get; set; } = "";
}

/// <summary>
/// Read-only showcase capture harness used to grab genuine real-run UI screenshots from an
/// existing saved run snapshot without ever mutating current_run.save, progress.save, prefs.save,
/// runitback/, or user://trainmode_store.
/// </summary>
internal static class TrainModeShowcaseScenario
{
    private const BindingFlags AllStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags AllInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static async Task RunAsync(
        LiveVerifyContext ctx,
        NMainMenu menu,
        ShowcaseConfig cfg,
        Assembly trainModeAsm)
    {
        for (int i = 0; i < 100 && (NGame.Instance?.Transition?.InTransition ?? false); i++)
            await Task.Delay(50);
        await LiveVerifyContext.AwaitFrames(menu, 8);

        NGame? game = NGame.Instance;
        if (game == null || !GodotObject.IsInstanceValid(game))
        {
            ctx.Fail("NGame.Instance is null during showcase run");
            return;
        }
        if (!File.Exists(cfg.SavePath))
        {
            ctx.Fail($"Showcase save file missing: {cfg.SavePath}");
            return;
        }

        Type recorderType = trainModeAsm.GetType("TrainMode.Core.RunStateRecorder")
            ?? throw new MissingMemberException("TrainMode.Core.RunStateRecorder");
        MethodInfo setOverrideDirMethod = recorderType.GetMethod("SetOverrideDirectoryForTest", AllStatic)
            ?? throw new MissingMemberException("RunStateRecorder.SetOverrideDirectoryForTest");

        string? fallbackTempStore = null;
        string storeDirToUse = cfg.StoreDir;
        if (string.IsNullOrWhiteSpace(storeDirToUse))
        {
            fallbackTempStore = Path.Combine(Path.GetTempPath(), $"trainmode_showcase_empty_{Guid.NewGuid():N}");
            Directory.CreateDirectory(fallbackTempStore);
            storeDirToUse = fallbackTempStore;
        }
        setOverrideDirMethod.Invoke(null, new object?[] { storeDirToUse });

        try
        {
            string json = File.ReadAllText(cfg.SavePath);
            var readRes = JsonSerializationUtility.FromJson<SerializableRun>(json);
            if (!ctx.Assert(readRes != null && readRes.Success && readRes.SaveData != null,
                    $"Failed to deserialize showcase save: {cfg.SavePath}"))
                return;

            SerializableRun save = readRes!.SaveData!;
            RunState state = RunState.FromSerializable(save);
            RunManager rm = RunManager.Instance;

            await rm.SetUpSavedSingleplayer(state, save);
            FieldInfo shouldSaveField = typeof(RunManager).GetField("<ShouldSave>k__BackingField", AllInst)
                ?? throw new MissingFieldException(nameof(RunManager), "<ShouldSave>k__BackingField");
            shouldSaveField.SetValue(rm, false);
            rm.CombatReplayWriter.IsEnabled = false;

            game.ReactionContainer.InitializeNetworking(new NetSingleplayerGameService());

            Type stagingType = trainModeAsm.GetType("TrainMode.Staging.StagingController")
                ?? throw new MissingMemberException("TrainMode.Staging.StagingController");
            MethodInfo getActiveStaging = stagingType.GetMethod("GetActiveScreenForTest", AllStatic)
                ?? throw new MissingMemberException("StagingController.GetActiveScreenForTest");
            MethodInfo confirmEnterReal = stagingType.GetMethod("ConfirmEnterRealForTest", AllStatic)
                ?? throw new MissingMemberException("StagingController.ConfirmEnterRealForTest");

            Type sessionType = trainModeAsm.GetType("TrainMode.Sandbox.SandboxSession")
                ?? throw new MissingMemberException("TrainMode.Sandbox.SandboxSession");
            PropertyInfo isInSandboxProp = sessionType.GetProperty("IsInSandbox", AllStatic)!;
            bool IsSandbox() => (bool)isInSandboxProp.GetValue(null)!;

            Task loadTask = game.LoadRun(state, save.PreFinishedRoom);

            if (string.Equals(cfg.Mode, "shop", StringComparison.OrdinalIgnoreCase))
            {
                await RunShopShowcaseAsync(ctx, rm, game, cfg, loadTask, getActiveStaging, confirmEnterReal, IsSandbox);
            }
            else
            {
                await RunPrimaryRunShowcaseAsync(ctx, rm, state, game, cfg, loadTask, getActiveStaging, IsSandbox);
            }

            ctx.LogInfo("[LiveVerify] SHOWCASE_PASSED");
        }
        finally
        {
            setOverrideDirMethod.Invoke(null, new object?[] { null });
            if (fallbackTempStore != null && Directory.Exists(fallbackTempStore))
                Directory.Delete(fallbackTempStore, recursive: true);
        }
    }

    private static async Task RunPrimaryRunShowcaseAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        RunState state,
        NGame game,
        ShowcaseConfig cfg,
        Task loadTask,
        MethodInfo getActiveStaging,
        Func<bool> isSandbox)
    {
        // Loading floor_15.save enters Floor 15 Elite -> NStagingScreen pauses loadTask until Enter Real.
        Control? stagingScreen = null;
        for (int i = 0; i < 600 && !loadTask.IsCompleted; i++)
        {
            if (getActiveStaging.Invoke(null, null) is Control sc && GodotObject.IsInstanceValid(sc) && sc.Visible)
            {
                stagingScreen = sc;
                break;
            }
            await Task.Delay(100);
        }

        if (!ctx.Assert(stagingScreen != null, "Expected NStagingScreen on Floor 15 entry for run showcase"))
            return;

        for (int i = 0; i < 100 && (game.Transition?.InTransition ?? false); i++)
            await Task.Delay(50);
        await LiveVerifyContext.AwaitFrames(stagingScreen!, 6);

        // 1. Detached Alt-Seed Practice Combat from Floor 15 Staging
        Button? practiceBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingPracticeBtn");
        ctx.ClickButton(practiceBtn, "TrainModeStagingPracticeBtn (Showcase)");
        bool practiceStarted = await ctx.WaitUntilAsync(
            () => isSandbox() && CombatManager.Instance.IsInProgress &&
                  (CombatManager.Instance.DebugOnlyGetState()?.Enemies.Any(e => e.IsAlive) == true),
            12000,
            "Showcase practice combat");
        if (practiceStarted)
        {
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 22);
            SaveShowcaseShot(NRun.Instance!, cfg.OutputDir, "trainmode-sandbox-combat");
            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"), "TrainModeEndSandboxButton (Showcase practice)");
        }

        await ctx.WaitUntilAsync(
            () => !isSandbox() && GodotObject.IsInstanceValid(stagingScreen) && stagingScreen!.Visible,
            10000,
            "Showcase restore to NStagingScreen");
        await LiveVerifyContext.AwaitFrames(stagingScreen!, 4);

        // 3. Real-run Staging Screen with richest historical trial scope selected
        ClickBestScopeButton(stagingScreen!);
        await LiveVerifyContext.AwaitFrames(stagingScreen!, 4);
        SaveShowcaseShot(stagingScreen!, cfg.OutputDir, "trainmode-staging");

        // 4. What If Last Card Choice? counterfactual simulation + comparison
        Button? lastChoiceBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingLastChoiceBtn");
        if (ctx.Assert(lastChoiceBtn != null, "Showcase NStagingScreen missing TrainModeStagingLastChoiceBtn"))
        {
            ctx.ClickButton(lastChoiceBtn, "TrainModeStagingLastChoiceBtn (Showcase)");
            Control? whatIfPanel = null;
            bool opened = await ctx.WaitUntilAsync(() =>
            {
                whatIfPanel = NOverlayStack.Instance?.Peek() as Control;
                return whatIfPanel != null && whatIfPanel.Name == "TrainModeWhatIfPanel";
            }, 4000, "Showcase Last Card Choice NWhatIfPanel");

            if (opened && whatIfPanel != null)
            {
                await LiveVerifyContext.AwaitFrames(whatIfPanel, 3);
                Button? altCand = LiveVerifyContext.FindVisibleButtonByName(whatIfPanel, "TrainModeWhatIfCandidateBtn_1");
                if (altCand != null)
                    ctx.ClickButton(altCand, "TrainModeWhatIfCandidateBtn_1 (Showcase)");
                await LiveVerifyContext.AwaitFrames(whatIfPanel, 2);

                ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(whatIfPanel, "TrainModeWhatIfSimFresh"), "TrainModeWhatIfSimFresh (Showcase Last Choice)");
                bool wiStarted = await ctx.WaitUntilAsync(
                    () => isSandbox() && CombatManager.Instance.IsInProgress,
                    12000,
                    "Showcase Last Card Choice sandbox");
                if (wiStarted)
                {
                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 4);
                    ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"), "TrainModeEndSandboxButton (Showcase Last Choice)");
                }
                await ctx.WaitUntilAsync(
                    () => !isSandbox() && GodotObject.IsInstanceValid(whatIfPanel) && NOverlayStack.Instance?.Peek() == (IOverlayScreen)whatIfPanel,
                    10000,
                    "Showcase restore to Last Card Choice NWhatIfPanel");
                ClickBestScopeButton(whatIfPanel);
                await LiveVerifyContext.AwaitFrames(whatIfPanel, 4);
                SaveShowcaseShot(whatIfPanel, cfg.OutputDir, "trainmode-last-choice");

                ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(whatIfPanel, "TrainModeWhatIfClose"), "TrainModeWhatIfClose (Showcase)");
                await LiveVerifyContext.AwaitFrames(stagingScreen!, 3);
            }
        }

        // 5. Enter Real Combat -> Complete Combat -> Post-Real-Fight Debrief Card on Rewards Screen
        Button? enterRealBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingEnterRealBtn");
        ctx.ClickButton(enterRealBtn, "TrainModeStagingEnterRealBtn (Showcase)");

        bool realCombatActive = await ctx.WaitUntilAsync(
            () => CombatManager.Instance.IsInProgress && (CombatManager.Instance.DebugOnlyGetState()?.Enemies.Any(e => e.IsAlive) == true),
            10000,
            "Showcase real combat active");
        if (realCombatActive)
        {
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 4);
            List<Creature> enemies = CombatManager.Instance.DebugOnlyGetState()!.Enemies.Where(e => e.IsAlive).ToList();
            await CreatureCmd.Kill(enemies, force: true);
            await CombatManager.Instance.CheckWinCondition();

            bool gotRewards = await ctx.WaitUntilAsync(
                () => NOverlayStack.Instance?.Peek() is NRewardsScreen,
                10000,
                "Showcase NRewardsScreen after real combat");
            if (gotRewards)
            {
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 38);
                SaveShowcaseShot(NRun.Instance!, cfg.OutputDir, "trainmode-debrief");
            }
        }
    }

    private static async Task RunShopShowcaseAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        NGame game,
        ShowcaseConfig cfg,
        Task loadTask,
        MethodInfo getActiveStaging,
        MethodInfo confirmEnterReal,
        Func<bool> isSandbox)
    {
        bool confirmedFloor6 = false;
        for (int i = 0; i < 600 && !loadTask.IsCompleted; i++)
        {
            if (!confirmedFloor6 && getActiveStaging.Invoke(null, null) != null)
            {
                confirmedFloor6 = true;
                await LiveVerifyContext.AwaitFrames(game, 2);
                confirmEnterReal.Invoke(null, null);
            }
            await Task.Delay(100);
        }
        if (!loadTask.IsCompleted)
        {
            ctx.Fail("Timed out waiting for floor_6 showcase LoadRun");
            return;
        }
        await loadTask;
        for (int i = 0; i < 100 && (game.Transition?.InTransition ?? false); i++)
            await Task.Delay(50);

        NOverlayStack.Instance?.Clear();
        NCapstoneContainer.Instance?.Close();
        NMapScreen.Instance?.Close(animateOut: false);
        rm.ActionExecutor.Unpause();

        // Capture real-run Map Hover Ex-Seed Predictor on a future unvisited Elite node (Floor 8/9 in floor_6.save)
        RunState? shopRunState = rm.DebugOnlyGetState();
        NMapScreen? mapScreen = NMapScreen.Instance;
        if (ctx.Assert(shopRunState != null && mapScreen != null && GodotObject.IsInstanceValid(mapScreen), "NMapScreen unavailable for showcase"))
        {
            if (!mapScreen!.IsOpen)
                mapScreen.Open(isOpenedFromTopBar: true);
            await LiveVerifyContext.AwaitFrames(mapScreen, 10);

            var pointDictField = AccessTools.Field(typeof(NMapScreen), "_mapPointDictionary")!;
            var dict = (Dictionary<MapCoord, NMapPoint>)pointDictField.GetValue(mapScreen)!;
            int completedFloors = shopRunState!.MapPointHistory.Count > 0 ? shopRunState.MapPointHistory[0].Count : 0;
            NMapPoint? elitePt = dict.Values
                .Where(p => GodotObject.IsInstanceValid(p) &&
                            p.Point.PointType == MapPointType.Elite &&
                            !shopRunState.VisitedMapCoords.Contains(p.Point.coord) &&
                            p.Point.coord.row >= Math.Max(completedFloors, 7) &&
                            p.Point.coord.row <= 10)
                .OrderBy(p => p.Point.coord.row)
                .FirstOrDefault()
                ?? dict.Values
                    .Where(p => GodotObject.IsInstanceValid(p) &&
                                p.Point.PointType == MapPointType.Elite &&
                                p.Point.coord.row >= completedFloors)
                    .OrderBy(p => p.Point.coord.row)
                    .FirstOrDefault();

            Control? predPanel = mapScreen.GetNodeOrNull<Control>("TrainModeMapPredictorPanel");
            if (ctx.Assert(elitePt != null && predPanel != null, "No future Elite node or TrainModeMapPredictorPanel found for showcase"))
            {
                elitePt!.EmitSignal(Control.SignalName.MouseEntered);
                await LiveVerifyContext.AwaitFrames(mapScreen, 8);
                ctx.Assert(predPanel!.Visible, "MapPredictor panel did not appear on future showcase Elite hover");
                string predText = CollectVisibleTexts(predPanel);
                ctx.Assert(!predText.Contains("(Visited)", StringComparison.OrdinalIgnoreCase),
                    $"Expected future Elite prediction, got visited tooltip: {predText}");
                SaveShowcaseShot(mapScreen, cfg.OutputDir, "trainmode-map-predictor");
                elitePt.EmitSignal(Control.SignalName.MouseExited);
                await LiveVerifyContext.AwaitFrames(mapScreen, 2);
            }
            mapScreen.Close(animateOut: false);
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 6);
        }

        await rm.EnterRoom(new MerchantRoom());
        ctx.Assert(getActiveStaging.Invoke(null, null) == null, "Showcase MerchantRoom unexpectedly opened NStagingScreen");

        bool shopReady = await ctx.WaitUntilAsync(
            () => NMerchantRoom.Instance != null && GodotObject.IsInstanceValid(NMerchantRoom.Instance),
            6000,
            "Showcase NMerchantRoom");
        if (!shopReady || NMerchantRoom.Instance == null)
            return;

        NMerchantRoom.Instance.OpenInventory();
        Button? whatIfBtn = null;
        bool invReady = await ctx.WaitUntilAsync(() =>
        {
            if (ActiveScreenContext.Instance.GetCurrentScreen() is not NMerchantInventory)
                return false;
            whatIfBtn = LiveVerifyContext.FindVisibleButtonByName(NRun.Instance?.GlobalUi, "TrainModeWhatIfButton");
            return whatIfBtn != null;
        }, 6000, "Showcase NMerchantInventory & TrainModeWhatIfButton");

        if (!invReady || whatIfBtn == null)
            return;

        // Allow rug slide-in tween (0.7s) to finish cleanly.
        await LiveVerifyContext.AwaitFrames(NRun.Instance!, 48);
        SaveShowcaseShot(NRun.Instance!, cfg.OutputDir, "trainmode-shop-room");

        ctx.ClickButton(whatIfBtn, "TrainModeWhatIfButton (Showcase Shop)");
        Control? shopPanel = null;
        bool panelOpened = await ctx.WaitUntilAsync(() =>
        {
            shopPanel = NOverlayStack.Instance?.Peek() as Control;
            return shopPanel != null && shopPanel.Name == "TrainModeWhatIfPanel";
        }, 4000, "Showcase Shop NWhatIfPanel");

        if (panelOpened && shopPanel != null)
        {
            await LiveVerifyContext.AwaitFrames(shopPanel, 4);

            // Pick up to 2 stocked cards + 1 relic + card removal (respecting gold lockouts).
            int cardsPicked = 0;
            for (int i = 0; i < 8 && cardsPicked < 2; i++)
            {
                Button? cb = LiveVerifyContext.FindVisibleButtonByName(shopPanel, $"TrainModeShopCard_{i}");
                if (cb != null && !cb.Disabled)
                {
                    ctx.ClickButton(cb, $"TrainModeShopCard_{i}");
                    await LiveVerifyContext.AwaitFrames(shopPanel, 1);
                    cardsPicked++;
                }
            }
            for (int i = 0; i < 4; i++)
            {
                Button? rb = LiveVerifyContext.FindVisibleButtonByName(shopPanel, $"TrainModeShopRelic_{i}");
                if (rb != null && !rb.Disabled)
                {
                    ctx.ClickButton(rb, $"TrainModeShopRelic_{i}");
                    await LiveVerifyContext.AwaitFrames(shopPanel, 1);
                    break;
                }
            }
            Button? remBtn = LiveVerifyContext.FindVisibleButtonByName(shopPanel, "TrainModeShopRemovalToggle");
            if (remBtn != null && !remBtn.Disabled)
            {
                ctx.ClickButton(remBtn, "TrainModeShopRemovalToggle");
                await LiveVerifyContext.AwaitFrames(shopPanel, 1);
            }

            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(shopPanel, "TrainModeWhatIfSimFresh"), "TrainModeWhatIfSimFresh (Showcase Shop)");
            bool simStarted = await ctx.WaitUntilAsync(
                () => isSandbox() && CombatManager.Instance.IsInProgress,
                12000,
                "Showcase Shop Package sandbox");
            if (simStarted)
            {
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 4);
                ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"), "TrainModeEndSandboxButton (Showcase Shop)");
            }
            await ctx.WaitUntilAsync(
                () => !isSandbox() && GodotObject.IsInstanceValid(shopPanel) && NOverlayStack.Instance?.Peek() == (IOverlayScreen)shopPanel,
                10000,
                "Showcase restore to Shop NWhatIfPanel");
            await LiveVerifyContext.AwaitFrames(shopPanel, 4);
            SaveShowcaseShot(shopPanel, cfg.OutputDir, "trainmode-shop-sim");
        }
    }

    private static void ClickBestScopeButton(Node root)
    {
        Button? bestBtn = null;
        int bestCount = -1;
        foreach (string name in new[] { "TrainModeScopeExact", "TrainModeScopeNearHp", "TrainModeScopeSession" })
        {
            Button? b = LiveVerifyContext.FindVisibleButtonByName(root, name);
            if (b == null) continue;
            Match m = Regex.Match(b.Text, @"\((\d+)\)");
            int cnt = m.Success && int.TryParse(m.Groups[1].Value, out int parsed) ? parsed : 0;
            if (cnt > bestCount)
            {
                bestCount = cnt;
                bestBtn = b;
            }
        }
        if (bestBtn != null && bestCount > 0)
            bestBtn.EmitSignal(BaseButton.SignalName.Pressed);
    }

    private static void SaveShowcaseShot(Node anyNode, string outputDir, string nameWithoutExt)
    {
        string dir = !string.IsNullOrWhiteSpace(outputDir)
            ? outputDir
            : (System.Environment.GetEnvironmentVariable("LIVEVERIFY_SCREENSHOT_DIR") ?? "");
        if (string.IsNullOrWhiteSpace(dir)) return;

        Image? img = anyNode.GetViewport()?.GetTexture()?.GetImage();
        if (img == null) return;
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"{nameWithoutExt}.png");
        img.SavePng(path);
        Log.Info($"[LiveVerify] Saved showcase screenshot: {path}");
    }

    private static string CollectVisibleTexts(Node root)
    {
        var sb = new System.Text.StringBuilder();
        void Walk(Node n)
        {
            if (n is Control c && !c.Visible) return;
            if (n is Label l && !string.IsNullOrWhiteSpace(l.Text)) sb.AppendLine(l.Text);
            else if (n is RichTextLabel rtl && !string.IsNullOrWhiteSpace(rtl.Text)) sb.AppendLine(rtl.Text);
            foreach (Node ch in n.GetChildren()) Walk(ch);
        }
        Walk(root);
        return sb.ToString();
    }
}

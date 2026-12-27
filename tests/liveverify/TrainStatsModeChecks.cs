using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Factories;
using HarmonyLib;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace LiveVerify;

[HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpSavedSingleplayer))]
internal static class TrainStatsModeChecks
{
    // Compare before vanilla generates rewards, which consumes RNG.
    private static Action<SerializableRun>? inspectCommit;
    private static void Prefix(SerializableRun save) => inspectCommit?.Invoke(save);

    internal static async Task RunAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        Assembly trainModeAsm,
        Func<bool> isSandbox, bool hard = false)
    {
        ctx.LogInfo("TrainingMode Stats Mode live verification starting...");
        RunState? initialState = rm.DebugOnlyGetState();
        if (!ctx.Assert(initialState != null && initialState.Players.Count == 1,
                "StatsMode live check requires an active singleplayer run"))
            return;

        int failuresBefore = ctx.Failures.Count;
        string originalSeed = initialState!.Rng.StringSeed;
        Player initialMe = LocalContext.GetMe(initialState)!;
        int startHp = initialMe.Creature.CurrentHp;

        Type ctrlType = trainModeAsm.GetType("TrainMode.StatsMode.StatsModeController", true)!;
        Type setupType = trainModeAsm.GetType("TrainMode.StatsMode.NStatsModeSetupScreen", true)!;
        Type resType = trainModeAsm.GetType("TrainMode.StatsMode.NStatsModeResolutionScreen", true)!;
        Type cfgType = trainModeAsm.GetType("TrainMode.TrainModeConfig", true)!;

        PropertyInfo activeSetupProp = setupType.GetProperty("ActiveScreen", BindingFlags.Static | BindingFlags.NonPublic)!;
        PropertyInfo activeResProp = resType.GetProperty("ActiveScreen", BindingFlags.Static | BindingFlags.NonPublic)!;
        PropertyInfo activeRecordProp = ctrlType.GetProperty("ActiveRecord", BindingFlags.Static | BindingFlags.NonPublic)!;
        PropertyInfo runningProp = ctrlType.GetProperty("IsRunningDoubleFight", BindingFlags.Static | BindingFlags.NonPublic)!;
        MethodInfo openSetupMethod = ctrlType.GetMethod("OpenSetupOverlayIfEligible", BindingFlags.Static | BindingFlags.NonPublic)!;
        MethodInfo applyConfigMethod = ctrlType.GetMethod("ApplyRunConfig", BindingFlags.Static | BindingFlags.NonPublic)!;
        Type runCfgType = trainModeAsm.GetType("TrainMode.Core.StatsModeRunConfig", true)!;
        object defaultCfg = runCfgType.GetField("Default", BindingFlags.Static | BindingFlags.Public)!.GetValue(null)!;

        // Temporarily enable StatsModeEnabled and disable RoomStagingEnabled so double-fight runs directly.
        FieldInfo statsEnabledField = cfgType.GetField("_statsModeEnabled", BindingFlags.Static | BindingFlags.NonPublic)!;
        FieldInfo stagingEnabledField = cfgType.GetField("_roomStagingEnabled", BindingFlags.Static | BindingFlags.NonPublic)!;
        // Touch properties first so TrainModeConfig.EnsureLoaded() runs.
        bool prevStats = (bool)cfgType.GetProperty("StatsModeEnabled", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        bool prevStaging = (bool)cfgType.GetProperty("RoomStagingEnabled", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        statsEnabledField.SetValue(null, true);
        stagingEnabledField.SetValue(null, false);

        try
        {
            // 1. Open setup overlay, verify focusability, pick Easy · Best of 2 + 1.5x HP, confirm.
            openSetupMethod.Invoke(null, null);
            bool setupOpened = await ctx.WaitUntilAsync(() => activeSetupProp.GetValue(null) is Control c && GodotObject.IsInstanceValid(c), 5000, "StatsMode setup screen open");
            if (!ctx.Assert(setupOpened, "NStatsModeSetupScreen did not open"))
                return;

            var setupScreen = (Control)activeSetupProp.GetValue(null)!;
            var best2Btn = FindByName<Button>(setupScreen, "TrainModeStatsRule_BestOf2");
            var weight15Btn = FindByName<Button>(setupScreen, "TrainModeStatsWeight_1_5");
            var confirmBtn = FindByName<Button>(setupScreen, "TrainModeStatsConfirmButton");
            ctx.Assert(best2Btn != null && best2Btn.FocusMode == Control.FocusModeEnum.All, "BestOf2 button missing or unfocusable");
            ctx.Assert(weight15Btn != null && weight15Btn.FocusMode == Control.FocusModeEnum.All, "1.5x weight button missing or unfocusable");
            ctx.Assert(confirmBtn != null && confirmBtn.FocusMode == Control.FocusModeEnum.All, "Confirm button missing or unfocusable");

            void Select(string name)
            {
                var button = FindByName<Button>(setupScreen, "TrainModeStats" + name)!;
                button.GrabFocus();
                ctx.Assert(button.HasFocus(), $"Stats setup focus failed for {name}");
                ctx.ClickButton(button, name);
            }
            Select("Rule_WorstOf2");
            Select("PairScope_BossesOnly");
            ctx.ClickButton(best2Btn!, "TrainModeStatsRule_BestOf2");
            ctx.ClickButton(weight15Btn!, "TrainModeStatsWeight_1_5");
            await LiveVerifyContext.AwaitFrames(setupScreen, 2);
            Select("WeightScope_ElitesAndBosses");
            Select("PairScope_AllFights");
            Select("WeightScope_AllFights");
            if (hard) Select("Rule_WorstOf2");
            ctx.ClickButton(confirmBtn!, "TrainModeStatsConfirmButton");

            await ctx.WaitUntilAsync(() => activeSetupProp.GetValue(null) == null, 5000, "StatsMode setup screen close");
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 2);

            Control? hudBadge = FindByName<Control>(NRun.Instance!.GlobalUi, "TrainModeStatsModeBadge");
            ctx.Assert(hudBadge != null && hudBadge.Visible, "Stats Mode HUD badge not visible after setup");

            // 2. Enter a real Monster combat -> intercepted by Stats Mode Best of 2 (two fresh seeds).
            EncounterModel? enc = initialState.Act.AllEncounters.FirstOrDefault(e => e.RoomType == RoomType.Monster);
            if (!ctx.Assert(enc != null, "No Monster encounter found in act"))
                return;

            if (!hard)
                initialMe.AddPotionInternal(PotionFactory.GetPotionOptions(initialMe).First().ToMutable());
            int potionCount = initialMe.Potions.Count();
            var before = JsonNode.Parse(SaveManager.ToJson(rm.ToSave(null)))!;
            var realRoom = new CombatRoom(enc!.ToMutable(), initialState);
            Task enterTask = rm.EnterRoom(realRoom);

            bool Ready()
            {
                if (enterTask.IsFaulted) throw enterTask.Exception!;
                return isSandbox() && CombatManager.Instance.IsInProgress &&
                    rm.ActionQueueSynchronizer.CombatState == ActionSynchronizerCombatState.PlayPhase &&
                    PileType.Hand.GetPile(rm.DebugOnlyGetState()!.Players[0]).Cards.Count > 0;
            }

            void LogOpening(Player player)
            {
                var cards = PileType.Hand.GetPile(player).Cards.Select(c => c.Id.Entry);
                var enemies = CombatManager.Instance.DebugOnlyGetState()!.Enemies.Select(e => e.MaxHp);
                ctx.LogInfo($"Stats opening hand {string.Join(",", cards)} enemy HP {string.Join(",", enemies)}");
            }

            // Wait for Fight 1 (Fresh seed A)
            bool fight1Started = await ctx.WaitUntilAsync(
                () => Ready() &&
                      (rm.DebugOnlyGetState()?.CurrentRoom as CombatRoom)?.CombatState?.Enemies.Any(e => e.IsAlive) == true,
                15000,
                "Stats Mode Fight 1 start");
            if (!ctx.Assert(fight1Started, "Stats Mode Fight 1 did not start"))
                return;

            RunState fight1State = rm.DebugOnlyGetState()!;
            string fight1Seed = fight1State.Rng.StringSeed;
            Player fight1Me = LocalContext.GetMe(fight1State)!;
            LogOpening(fight1Me);
            ctx.Assert(fight1Seed != originalSeed, $"Fight 1 should use a fresh seed distinct from original ({fight1Seed} vs {originalSeed})");
            ctx.Assert(fight1Me.Creature.CurrentHp == startHp, $"Fight 1 start HP mismatch ({fight1Me.Creature.CurrentHp} vs {startHp})");

            if (hard)
            {
                // A consequence unique to the losing attempt must survive commitment.
                fight1Me.Gold += 7;
                await CreatureCmd.Kill(new List<Creature> { fight1Me.Creature }, force: true);
            }
            else
            {
                fight1Me.Creature.SetCurrentHpInternal(Math.Max(1, startHp - 10));
                await CreatureCmd.Kill(((CombatRoom)fight1State.CurrentRoom!).CombatState.Enemies.Where(e => e.IsAlive).ToList(), force: true);
            }
            await CombatManager.Instance.CheckWinCondition();

            // Wait for between-fights resolution overlay
            bool betweenShown = await ctx.WaitUntilAsync(
                () => !isSandbox() && activeResProp.GetValue(null) is Control c && GodotObject.IsInstanceValid(c),
                15000,
                "Stats Mode between-fights overlay");
            if (!ctx.Assert(betweenShown, "Between-fights overlay did not appear after Fight 1"))
                return;

            // Reopen the on-disk store, independently of the controller's cached record.
            object record = activeRecordProp.GetValue(null)!;
            object store = ctrlType.GetProperty("Store", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            object reopened = Activator.CreateInstance(store.GetType(), store.GetType().GetProperty("DirectoryPath")!.GetValue(store))!;
            object persisted = store.GetType().GetMethod("Find")!.Invoke(reopened, new[]
            {
                record.GetType().GetProperty("SeedGroupId")!.GetValue(record),
                record.GetType().GetProperty("RunStartSeconds")!.GetValue(record)
            })!;
            object pending = persisted.GetType().GetProperty("PendingCombat")!.GetValue(persisted)!;
            ctx.Assert((string)pending.GetType().GetProperty("FreshSeed1")!.GetValue(pending)! == fight1Seed &&
                pending.GetType().GetProperty("Attempt1")!.GetValue(pending) != null, "Fight 1 was not persisted");
            var betweenScreen = (Control)activeResProp.GetValue(null)!;
            var startFight2Btn = FindByName<Button>(betweenScreen, "TrainModeStatsStartFight2Button");
            ctx.Assert(startFight2Btn != null && startFight2Btn.FocusMode == Control.FocusModeEnum.All, "Fight 2 button missing or unfocusable");
            ctx.ClickButton(startFight2Btn!, "TrainModeStatsStartFight2Button");

            // Wait for Fight 2 (Fresh seed B)
            bool fight2Started = await ctx.WaitUntilAsync(
                () => Ready() &&
                      (rm.DebugOnlyGetState()?.CurrentRoom as CombatRoom)?.CombatState?.Enemies.Any(e => e.IsAlive) == true,
                15000,
                "Stats Mode Fight 2 start");
            if (!ctx.Assert(fight2Started, "Stats Mode Fight 2 did not start"))
                return;

            RunState fight2State = rm.DebugOnlyGetState()!;
            string fight2Seed = fight2State.Rng.StringSeed;
            Player fight2Me = LocalContext.GetMe(fight2State)!;
            LogOpening(fight2Me);
            ctx.Assert(fight2Seed != originalSeed && fight2Seed != fight1Seed,
                $"Fight 2 seed must be distinct from original and Fight 1 ({fight2Seed} vs {fight1Seed} / {originalSeed})");
            ctx.Assert(fight2Me.Creature.CurrentHp == startHp,
                $"Fight 2 must restore identical start HP ({fight2Me.Creature.CurrentHp} vs {startHp})");

            ctx.Assert((string)pending.GetType().GetProperty("FreshSeed2")!.GetValue(pending)! == fight2Seed,
                "Fight 2 did not use the persisted seed");
            ctx.Assert(fight2Me.Potions.Count() == potionCount && fight2Me.Gold == initialMe.Gold,
                "Fight 2 did not restore original inventory");
            if (!hard)
                fight2Me.RemoveUsedPotionInternal(fight2Me.Potions.First());

            // Win Fight 2 at full startHp (strictly better than Fight 1's startHp - 10)
            List<Creature> enemies2 = ((CombatRoom)fight2State.CurrentRoom!).CombatState.Enemies.Where(e => e.IsAlive).ToList();
            await CreatureCmd.Kill(enemies2, force: true);
            await CombatManager.Instance.CheckWinCondition();

            // Wait for final resolution overlay
            bool finalShown = await ctx.WaitUntilAsync(
                () => !isSandbox() && activeResProp.GetValue(null) is Control c && GodotObject.IsInstanceValid(c),
                15000,
                "Stats Mode final resolution overlay");
            if (!ctx.Assert(finalShown, "Final resolution overlay did not appear after Fight 2"))
                return;

            var finalScreen = (Control)activeResProp.GetValue(null)!;
            var continueBtn = FindByName<Button>(finalScreen, "TrainModeStatsContinueButton");
            ctx.Assert(continueBtn != null && continueBtn.FocusMode == Control.FocusModeEnum.All, "Resolution continue button missing or unfocusable");
            bool inspected = false;
            inspectCommit = save =>
            {
                var after = JsonNode.Parse(SaveManager.ToJson(save))!;
                foreach (string field in new[] { "acts", "rng", "shared_relic_grab_bag" })
                    ctx.Assert(before[field] != null && JsonNode.DeepEquals(before[field], after[field]), $"Stats commit changed {field}");
                foreach (string field in new[] { "rng", "relic_grab_bag" })
                    ctx.Assert(before["players"]![0]![field] != null &&
                        JsonNode.DeepEquals(before["players"]![0]![field], after["players"]![0]![field]), $"Stats commit changed player {field}");
                inspected = true;
            };
            ctx.ClickButton(continueBtn!, "TrainModeStatsContinueButton");

            // Wait for victory commitment to finish
            bool committed = await ctx.WaitUntilAsync(
                () => enterTask.IsCompleted && !(bool)runningProp.GetValue(null)! && !isSandbox() && NRun.Instance != null,
                15000,
                "Stats Mode outcome commit");
            if (!committed) return;
            await enterTask;
            inspectCommit = null;
            ctx.Assert(inspected, "Stats commit did not install the chosen snapshot");
            if (!await ctx.WaitUntilAsync(() => hard ? NOverlayStack.Instance?.Peek() is NGameOverScreen :
                    NOverlayStack.Instance?.Peek() is NRewardsScreen, 10000, hard ? "Stats Game Over" : "Stats rewards")) return;
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);

            RunState committedState = rm.DebugOnlyGetState()!;
            Player committedMe = LocalContext.GetMe(committedState)!;
            ctx.Assert(committedState.Rng.StringSeed == originalSeed,
                $"Committed run must preserve original seed ({committedState.Rng.StringSeed} vs {originalSeed})");
            if (hard)
                ctx.Assert(rm.HasRunEnded && committedMe.Creature.CurrentHp == 0 && committedMe.Gold == initialMe.Gold + 7,
                    "Hard mode did not commit the losing player's state");
            else
                ctx.Assert(committedMe.Creature.CurrentHp == startHp && committedMe.Potions.Count() == potionCount - 1,
                    $"Best of 2 should keep Fight 2 higher HP ({committedMe.Creature.CurrentHp} vs expected {startHp})");

            object? rec = activeRecordProp.GetValue(null);
            int resolved = (int)(rec?.GetType().GetProperty("FightsResolved")?.GetValue(rec) ?? 0);
            int kept2 = (int)(rec?.GetType().GetProperty("KeptAttempt2")?.GetValue(rec) ?? 0);
            object? pendingAfter = rec?.GetType().GetProperty("PendingCombat")?.GetValue(rec);
            ctx.Assert(resolved == 1 && kept2 == (hard ? 0 : 1) && pendingAfter == null,
                $"Stats Mode tally unexpected after commit (resolved={resolved}, kept2={kept2}, pendingNull={pendingAfter == null})");

            // Reset to Standard config for remaining LiveVerify checks
            applyConfigMethod.Invoke(null, new[] { committedState, defaultCfg });
            if (ctx.Failures.Count == failuresBefore)
                ctx.LogInfo($"Stats Mode live check PASSED: {fight1Seed}, {fight2Seed}, original {originalSeed}, kept {(hard ? "first defeat" : "second victory")}.");
        }
        finally
        {
            inspectCommit = null;
            statsEnabledField.SetValue(null, prevStats);
            stagingEnabledField.SetValue(null, prevStaging);
        }
    }

    private static T? FindByName<T>(Node root, string name) where T : Node
    {
        if (root is T hit && root.Name == name)
            return hit;
        foreach (Node child in root.GetChildren())
        {
            T? found = FindByName<T>(child, name);
            if (found != null)
                return found;
        }
        return null;
    }
}

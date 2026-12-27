using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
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

internal static class TrainStatsModeChecks
{
    internal static async Task RunAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        Assembly trainModeAsm,
        Func<bool> isSandbox)
    {
        ctx.LogInfo("TrainingMode Stats Mode live verification starting...");
        RunState? initialState = rm.DebugOnlyGetState();
        if (!ctx.Assert(initialState != null && initialState.Players.Count == 1,
                "StatsMode live check requires an active singleplayer run"))
            return;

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

            ctx.ClickButton(best2Btn!, "TrainModeStatsRule_BestOf2");
            ctx.ClickButton(weight15Btn!, "TrainModeStatsWeight_1_5");
            await LiveVerifyContext.AwaitFrames(setupScreen, 2);
            ctx.ClickButton(confirmBtn!, "TrainModeStatsConfirmButton");

            await ctx.WaitUntilAsync(() => activeSetupProp.GetValue(null) == null, 5000, "StatsMode setup screen close");
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 2);

            Control? hudBadge = FindByName<Control>(NRun.Instance!.GlobalUi, "TrainModeStatsModeBadge");
            ctx.Assert(hudBadge != null && hudBadge.Visible, "Stats Mode HUD badge not visible after setup");

            // 2. Enter a real Monster combat -> intercepted by Stats Mode Best of 2 (two fresh seeds).
            EncounterModel? enc = initialState.Act.AllEncounters.FirstOrDefault(e => e.RoomType == RoomType.Monster);
            if (!ctx.Assert(enc != null, "No Monster encounter found in act"))
                return;

            var realRoom = new CombatRoom(enc!.ToMutable(), initialState);
            Task enterTask = rm.EnterRoom(realRoom);

            // Wait for Fight 1 (Fresh seed A)
            bool fight1Started = await ctx.WaitUntilAsync(
                () => isSandbox() && CombatManager.Instance.IsInProgress &&
                      (rm.DebugOnlyGetState()?.CurrentRoom as CombatRoom)?.CombatState?.Enemies.Any(e => e.IsAlive) == true,
                15000,
                "Stats Mode Fight 1 start");
            if (!ctx.Assert(fight1Started, "Stats Mode Fight 1 did not start"))
                return;

            RunState fight1State = rm.DebugOnlyGetState()!;
            string fight1Seed = fight1State.Rng.StringSeed;
            Player fight1Me = LocalContext.GetMe(fight1State)!;
            ctx.Assert(fight1Seed != originalSeed, $"Fight 1 should use a fresh seed distinct from original ({fight1Seed} vs {originalSeed})");
            ctx.Assert(fight1Me.Creature.CurrentHp == startHp, $"Fight 1 start HP mismatch ({fight1Me.Creature.CurrentHp} vs {startHp})");

            // Take 10 HP damage in Fight 1 so Fight 2 (0 damage) wins Best of 2.
            int fight1TargetHp = Math.Max(1, startHp - 10);
            fight1Me.Creature.SetCurrentHpInternal(fight1TargetHp);
            List<Creature> enemies1 = ((CombatRoom)fight1State.CurrentRoom!).CombatState.Enemies.Where(e => e.IsAlive).ToList();
            await CreatureCmd.Kill(enemies1, force: true);

            // Wait for between-fights resolution overlay
            bool betweenShown = await ctx.WaitUntilAsync(
                () => !isSandbox() && activeResProp.GetValue(null) is Control c && GodotObject.IsInstanceValid(c),
                15000,
                "Stats Mode between-fights overlay");
            if (!ctx.Assert(betweenShown, "Between-fights overlay did not appear after Fight 1"))
                return;

            var betweenScreen = (Control)activeResProp.GetValue(null)!;
            var startFight2Btn = FindByName<Button>(betweenScreen, "TrainModeStatsStartFight2Button");
            ctx.Assert(startFight2Btn != null && startFight2Btn.FocusMode == Control.FocusModeEnum.All, "Fight 2 button missing or unfocusable");
            ctx.ClickButton(startFight2Btn!, "TrainModeStatsStartFight2Button");

            // Wait for Fight 2 (Fresh seed B)
            bool fight2Started = await ctx.WaitUntilAsync(
                () => isSandbox() && CombatManager.Instance.IsInProgress &&
                      (rm.DebugOnlyGetState()?.CurrentRoom as CombatRoom)?.CombatState?.Enemies.Any(e => e.IsAlive) == true,
                15000,
                "Stats Mode Fight 2 start");
            if (!ctx.Assert(fight2Started, "Stats Mode Fight 2 did not start"))
                return;

            RunState fight2State = rm.DebugOnlyGetState()!;
            string fight2Seed = fight2State.Rng.StringSeed;
            Player fight2Me = LocalContext.GetMe(fight2State)!;
            ctx.Assert(fight2Seed != originalSeed && fight2Seed != fight1Seed,
                $"Fight 2 seed must be distinct from original and Fight 1 ({fight2Seed} vs {fight1Seed} / {originalSeed})");
            ctx.Assert(fight2Me.Creature.CurrentHp == startHp,
                $"Fight 2 must restore identical start HP ({fight2Me.Creature.CurrentHp} vs {startHp})");

            // Win Fight 2 at full startHp (strictly better than Fight 1's startHp - 10)
            List<Creature> enemies2 = ((CombatRoom)fight2State.CurrentRoom!).CombatState.Enemies.Where(e => e.IsAlive).ToList();
            await CreatureCmd.Kill(enemies2, force: true);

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
            ctx.ClickButton(continueBtn!, "TrainModeStatsContinueButton");

            // Wait for victory commitment to finish
            bool committed = await ctx.WaitUntilAsync(
                () => enterTask.IsCompleted && !(bool)runningProp.GetValue(null)! && !isSandbox() && NRun.Instance != null,
                15000,
                "Stats Mode victory commit");
            ctx.Assert(committed, "Stats Mode victory commit did not complete");
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);

            RunState committedState = rm.DebugOnlyGetState()!;
            Player committedMe = LocalContext.GetMe(committedState)!;
            ctx.Assert(committedState.Rng.StringSeed == originalSeed,
                $"Committed run must preserve original seed ({committedState.Rng.StringSeed} vs {originalSeed})");
            ctx.Assert(committedMe.Creature.CurrentHp == startHp,
                $"Best of 2 should keep Fight 2 higher HP ({committedMe.Creature.CurrentHp} vs expected {startHp})");

            object? rec = activeRecordProp.GetValue(null);
            int resolved = (int)(rec?.GetType().GetProperty("FightsResolved")?.GetValue(rec) ?? 0);
            int kept2 = (int)(rec?.GetType().GetProperty("KeptAttempt2")?.GetValue(rec) ?? 0);
            object? pendingAfter = rec?.GetType().GetProperty("PendingCombat")?.GetValue(rec);
            ctx.Assert(resolved == 1 && kept2 == 1 && pendingAfter == null,
                $"Stats Mode tally unexpected after commit (resolved={resolved}, kept2={kept2}, pendingNull={pendingAfter == null})");

            // Reset to Standard config for remaining LiveVerify checks
            applyConfigMethod.Invoke(null, new[] { committedState, defaultCfg });
            ctx.LogInfo($"Stats Mode live check PASSED: Fight1({fight1Seed})={fight1TargetHp}HP vs Fight2({fight2Seed})={startHp}HP -> kept Fight 2, original seed {originalSeed} preserved.");
        }
        finally
        {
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

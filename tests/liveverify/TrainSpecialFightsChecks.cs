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
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace LiveVerify;

/// <summary>
/// Live in-game verification for Training Mode special fights:
///   1. NWhatIfPanel exposes all act elites, multi-elite pairs, all-3 multi-elite, and 1x/1.5x/2x/3x/5x HP selector.
///   2. Single-elite 3x HP scaling matches exact rounded HP and banner text.
///   3. Overgrowth All-3 multi-elite (1.5x HP) spawns all 3 cleanly + killing PhrogParasite summons 4 scaled Wrigglers.
///   4. Hive All-3 multi-elite (2x HP) scales Decimillipede segments without AfterAddedToRoom reset + killing all 3
///      segments preserves surviving Entomancer and InfestedPrism nodes and removes dead segments.
///   5. Underdocks All-3 (6 enemies) and Glory All-3 (5 enemies) spawn cleanly with zero slot/asset errors.
/// </summary>
internal static class TrainSpecialFightsChecks
{
    private const BindingFlags AllStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    internal static async Task RunAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        RunState state,
        Assembly trainModeAsm,
        Func<bool> isSandbox)
    {
        if (rm.ShouldSave || isSandbox() || state.Players.Count != 1)
            throw new InvalidOperationException("Special fight checks require the disposable single-player test run.");

        string baseline = LiveVerifyContext.SnapshotGameStateJson(rm);

        await VerifyWhatIfUiAsync(ctx, state, trainModeAsm, isSandbox);
        await VerifyScaledSingleEliteAsync(ctx, rm, trainModeAsm, isSandbox);
        await VerifyScaledBossesAsync(ctx, rm, trainModeAsm, isSandbox);
        await VerifyActAll3SpawnAsync(
            ctx, rm, trainModeAsm, isSandbox,
            label: "Overgrowth Pair (No Scene)",
            seed: "SPECNOSCENE2",
            encounters: new EncounterModel[]
            {
                ModelDb.Encounter<BygoneEffigyElite>(),
                ModelDb.Encounter<ByrdonisElite>(),
            },
            expectedInitialCount: 2,
            screenshotName: "special_overgrowth_pair");
        await VerifyOvergrowthAll3AndWrigglersAsync(ctx, rm, trainModeAsm, isSandbox);
        await VerifyHiveAll3AndDecimillipedeDeathAsync(ctx, rm, trainModeAsm, isSandbox);
        await VerifyActAll3SpawnAsync(
            ctx, rm, trainModeAsm, isSandbox,
            label: "Underdocks All-3",
            seed: "SPECUNDER3",
            encounters: new EncounterModel[]
            {
                ModelDb.Encounter<PhantasmalGardenersElite>(),
                ModelDb.Encounter<SkulkingColonyElite>(),
                ModelDb.Encounter<TerrorEelElite>(),
            },
            expectedInitialCount: 6,
            screenshotName: "special_underdocks_all3");
        await VerifyActAll3SpawnAsync(
            ctx, rm, trainModeAsm, isSandbox,
            label: "Glory All-3",
            seed: "SPECGLORY3",
            encounters: new EncounterModel[]
            {
                ModelDb.Encounter<KnightsElite>(),
                ModelDb.Encounter<MechaKnightElite>(),
                ModelDb.Encounter<SoulNexusElite>(),
            },
            expectedInitialCount: 5,
            screenshotName: "special_glory_all3");

        AssertCleared(ctx, trainModeAsm, "Special fights checks");
        ctx.AssertGameStateUnchanged(rm, baseline, "Special fights checks");
    }

    internal static void AssertCleared(LiveVerifyContext ctx, Assembly mod, string phase)
    {
        Type session = mod.GetType("TrainMode.Sandbox.SpecialFightSession", true)!;
        object? Read(string key) => session.GetProperty(key, AllStatic)!.GetValue(null);
        ctx.Assert(Read("ActiveEncounter") == null && Read("ScaledCombat") == null &&
            Read("ActiveEnemyHpMultiplier") is 1m && Read("LayoutScale") is 1f &&
            Read("SlotNames") is IReadOnlyList<string> { Count: 0 } &&
            Read("ActiveMultiEncounterGroups") is System.Collections.IEnumerable groups && !groups.Cast<object>().Any(),
            $"{phase} left special fight modifiers active");
    }

    internal static void SelectHp(LiveVerifyContext ctx, Control screen, string name, int index)
    {
        var select = LiveVerifyContext.FindControlByName(screen, name) as OptionButton;
        if (select == null)
        {
            ctx.Fail($"Missing {name}");
            return;
        }
        select.Select(index);
        select.EmitSignal(OptionButton.SignalName.ItemSelected, (long)index);
    }

    private static async Task VerifyWhatIfUiAsync(LiveVerifyContext ctx, RunState state, Assembly trainModeAsm, Func<bool> isSandbox)
    {
        ctx.LogInfo("SpecialFights 1/5: NWhatIfPanel special target dropdown & HP multiplier selector");
        Type altSeedType = trainModeAsm.GetType("TrainMode.Core.AltSeedSession", true)!;
        Type candidateType = trainModeAsm.GetType("TrainMode.WhatIf.WhatIfCandidate", true)!;
        Type mutType = trainModeAsm.GetType("TrainMode.Sandbox.HypotheticalMutation", true)!;
        Type sessionType = trainModeAsm.GetType("TrainMode.WhatIf.WhatIfDecisionSession", true)!;
        Type panelType = trainModeAsm.GetType("TrainMode.WhatIf.NWhatIfPanel", true)!;

        object altSeeds = Activator.CreateInstance(altSeedType, new object[] { state.Rng.StringSeed })!;
        Array emptyMuts = Array.CreateInstance(mutType, 0);
        object cand = Activator.CreateInstance(candidateType, new object?[] { "Current Deck", emptyMuts, "Baseline", null })!;
        Array cands = Array.CreateInstance(candidateType, 1);
        cands.SetValue(cand, 0);
        int hp = LocalContext.GetMe(state)!.Creature.CurrentHp;
        object session = Activator.CreateInstance(sessionType, new object?[] { "Special Fights Check", altSeeds, cands, hp, null, null, null })!;

        panelType.GetMethod("OpenForSession", AllStatic)!.Invoke(null, new object[] { session, state });
        Control? panel = null;
        bool opened = await ctx.WaitUntilAsync(() =>
        {
            panel = NOverlayStack.Instance?.Peek() as Control;
            return panel != null && panel.Name == "TrainModeWhatIfPanel";
        }, 4000, "NWhatIfPanel (special fights check) to open");
        if (!opened || panel == null)
            return;

        try
        {
            await LiveVerifyContext.AwaitFrames(panel, 2);
            ctx.AssertActiveScreen(s => ReferenceEquals(s, panel), "Special fight picker");
            var targetSelect = LiveVerifyContext.FindControlByName(panel, "TrainModeWhatIfTargetSelect") as Button;
            var hpSelect = LiveVerifyContext.FindControlByName(panel, "TrainModeWhatIfEnemyHpSelect") as OptionButton;

            ctx.Assert(targetSelect != null && targetSelect.Visible, "NWhatIfPanel missing visible TrainModeWhatIfTargetSelect");
            ctx.Assert(hpSelect != null && hpSelect.Visible && hpSelect.ItemCount == 5,
                $"NWhatIfPanel TrainModeWhatIfEnemyHpSelect expected 5 options (1x/1.5x/2x/3x/5x), got {hpSelect?.ItemCount ?? -1}");

            if (hpSelect != null && hpSelect.ItemCount == 5)
            {
                string[] labels = Enumerable.Range(0, 5).Select(i => hpSelect.GetItemText(i)).ToArray();
                ctx.Assert(labels[0].StartsWith("1", StringComparison.Ordinal) &&
                           labels[1].StartsWith("1.5", StringComparison.Ordinal) &&
                           labels[2].StartsWith("2", StringComparison.Ordinal) &&
                           labels[3].StartsWith("3", StringComparison.Ordinal) &&
                           labels[4].StartsWith("5", StringComparison.Ordinal),
                    $"Unexpected Enemy HP options: {string.Join(", ", labels)}");
                hpSelect.Select(2);
                hpSelect.EmitSignal(OptionButton.SignalName.ItemSelected, 2L);
            }

            if (targetSelect != null)
            {
                var rows = TrainSimulatorChecks.OpenTargets(ctx, panel);
                await LiveVerifyContext.AwaitFrames(panel, 5);
                int loaded = panel.FindChildren("TrainModeTargetImage_*", "Panel", true, false)
                    .Count(frame => frame.GetChildCount() > 0);
                ctx.Assert(loaded > 0 && loaded < rows.Length, "Picker did not limit portraits to visible rows");
                var items = rows.Select(b => b.Text).ToList();
                int bossIdx = items.FindIndex(t => t.StartsWith("Act Boss: ", StringComparison.Ordinal));
                int eliteCount = items.Count(t => t.StartsWith("Elite: ", StringComparison.Ordinal));
                int pairCount = items.Count(t => t.StartsWith("Multi-Elite (2): ", StringComparison.Ordinal));
                int all3Idx = items.FindIndex(t => t.StartsWith("Multi-Elite (All 3): ", StringComparison.Ordinal));

                ctx.Assert(bossIdx >= 0, "Missing 'Act Boss: ...' target in What-If dropdown");
                ctx.Assert(items.Count(t => t.StartsWith("2nd Boss: ", StringComparison.Ordinal)) ==
                    (state.Act.SecondBossEncounter == null ? 0 : 1), "Second boss picker mismatch");
                ctx.Assert(eliteCount == 12, $"Expected 12 single elites in What-If dropdown, got {eliteCount}");
                ctx.Assert(pairCount == 12, $"Expected 12 multi-elite pairs across four acts, got {pairCount}");
                ctx.Assert(items.Count(t => t.StartsWith("Multi-Elite (All 3): ", StringComparison.Ordinal)) == 4, "Missing 'Multi-Elite (All 3): ...' target in What-If dropdown");

                if (bossIdx >= 0 && hpSelect != null && hpSelect.ItemCount == 5)
                {
                    ctx.ClickButton(rows[bossIdx], "Act boss");
                    hpSelect.Select(4); // 5x HP
                    hpSelect.EmitSignal(OptionButton.SignalName.ItemSelected, 4L);
                    await LiveVerifyContext.AwaitFrames(panel, 2);
                    Control? bossPortrait = LiveVerifyContext.FindControlByName(panel, "TrainModeWhatIfTargetPortrait");
                    ctx.Assert(bossPortrait != null && bossPortrait.Visible,
                        "Act Boss target at 5x HP should display visible portrait frame");
                    if (bossPortrait != null) TrainSimulatorChecks.CheckPortrait(ctx, bossPortrait);
                }

                var kin = ModelDb.Encounter<TheKinBoss>();
                var kinChoice = rows.Single(b => b.Text.EndsWith(kin.Title.GetFormattedText(), StringComparison.Ordinal));
                TrainSimulatorChecks.OpenTargets(ctx, panel);
                ctx.ClickButton(kinChoice, "The Kin portrait");
                await LiveVerifyContext.AwaitFrames(panel, 3);
                var kinFrame = LiveVerifyContext.FindControlByName(panel, "TrainModeWhatIfTargetPortrait")!;
                TrainSimulatorChecks.CheckPortrait(ctx, kinFrame);
                ctx.Assert(kinFrame.FindChildren("*", "Node2D", true, false).OfType<NCreatureVisuals>().Count() ==
                    kin.AllPossibleMonsters.Count(), "The Kin portrait lost a monster");

                if (all3Idx >= 0)
                {
                    rows = TrainSimulatorChecks.OpenTargets(ctx, panel);
                    ctx.ClickButton(rows[all3Idx], "All current elites");
                    await LiveVerifyContext.AwaitFrames(panel, 2);
                    Control? portrait = LiveVerifyContext.FindControlByName(panel, "TrainModeWhatIfTargetPortrait");
                    ctx.Assert(portrait != null && portrait.Visible,
                        "Multi-Elite All-3 target should display visible portrait frame");
                    Button? simBtn = LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeWhatIfSimFresh");
                    ctx.Assert(simBtn != null && simBtn.GetGlobalRect().End.X <= panel.GetGlobalRect().End.X + 1f,
                        $"Long Multi-Elite All-3 label pushed TrainModeWhatIfSimFresh outside panel ({simBtn?.GetGlobalRect().End.X:F1} > {panel.GetGlobalRect().End.X:F1})");
                    ctx.Assert(portrait?.GetChildCount() == 1 && portrait.GetChild(0).GetChildCount() == 3 &&
                        portrait.GetChild(0).GetChildren().All(slot => slot.GetChildCount() == 1),
                        "Expected exactly one portrait per component after multiple target changes");
                    if (portrait != null)
                    {
                        portrait.EmitSignal(Control.SignalName.MouseEntered);
                        await LiveVerifyContext.AwaitFrames(panel, 2);
                        var graph = LiveVerifyContext.FindControlByName(panel, "TrainModeMonsterBehaviorGraph");
                        ctx.Assert(graph?.Visible == true && graph.GetViewportRect().Encloses(graph.GetGlobalRect()),
                            "All-3 portrait graph missing or clipped");
                        portrait.EmitSignal(Control.SignalName.GuiInput,
                            new InputEventKey { Keycode = Key.Right, Pressed = true });
                        await LiveVerifyContext.AwaitFrames(panel, 1);
                        ctx.Assert(graph?.FindChildren("*", "Label", true, false).OfType<Label>()
                            .Any(l => l.Text.StartsWith("2/", StringComparison.Ordinal)) == true,
                            "Next monster guide unavailable on a multi-elite portrait");
                        portrait.EmitSignal(Control.SignalName.MouseExited);
                    }
                    if (simBtn != null)
                        await VerifyPickerReplayAsync(ctx, panel, simBtn, trainModeAsm, isSandbox);
                }
            }

            ctx.SaveDebugScreenshot(panel, "special_whatif_panel");
        }
        finally
        {
            Button? closeBtn = LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeWhatIfClose");
            ctx.ClickButton(closeBtn, "TrainModeWhatIfClose (special fights check)");
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
        }
    }

    private static async Task VerifyPickerReplayAsync(
        LiveVerifyContext ctx, Control panel, Button fresh, Assembly mod, Func<bool> isSandbox)
    {
        string before = LiveVerifyContext.SnapshotGameStateJson(RunManager.Instance);
        string? practiceSeed = null;
        int[]? rolls = null;
        foreach (bool replay in new[] { false, true })
        {
            if (replay)
                SelectHp(ctx, panel, "TrainModeWhatIfEnemyHpSelect", 1);
            Button? button = replay ? LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeWhatIfSimReplay") : fresh;
            if (!ctx.ClickButton(button, replay ? "Reuse last seed at 1.5x" : "Fresh triple at 5x"))
                return;
            if (!await ctx.WaitUntilAsync(() => isSandbox() && CombatManager.Instance.IsInProgress,
                    14000, "multi-elite picker combat"))
                return;
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
            var state = RunManager.Instance.DebugOnlyGetState()!;
            var cs = ((CombatRoom)state.CurrentRoom!).CombatState;
            VerifyEnemyNodesOnScreen(ctx, cs, "Picker triple");
            var baseHp = cs.Enemies.Select(e => e.MonsterMaxHpBeforeModification!.Value).ToArray();
            if (replay)
                ctx.Assert(practiceSeed == state.Rng.StringSeed && rolls!.SequenceEqual(baseHp),
                    "Reusing a seed across HP settings changed the base monster rolls");
            practiceSeed = state.Rng.StringSeed;
            rolls = baseHp;
            decimal mult = replay ? 1.5m : 5m;
            ctx.Assert(cs.Enemies.All(e => e.Monster is DecimillipedeSegment ||
                e.MaxHp == Math.Round(e.MonsterMaxHpBeforeModification!.Value * mult, MidpointRounding.AwayFromZero)),
                "Picker multiplier was not applied exactly once");
            string stop = replay ? "TrainModeCancelSandboxButton" : "TrainModeEndSandboxButton";
            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, stop), stop);
            if (!await ctx.WaitUntilAsync(() => !isSandbox() && panel.IsVisibleInTree() && !fresh.Disabled,
                    10000, "return to special fight picker"))
                return;
            await LiveVerifyContext.AwaitFrames(panel, 2);
            ctx.AssertActiveScreen(s => ReferenceEquals(s, panel), "Restored special fight picker");
            ctx.AssertGameStateUnchanged(RunManager.Instance, before, stop);
            AssertCleared(ctx, mod, stop);
        }
        ctx.Assert(LiveVerifyContext.FindControlByName(panel, "TrainModeTargetSection_1") != null,
            "Fresh and reused seed across HP settings must occupy separate target sections");
    }

    private static async Task VerifyScaledSingleEliteAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        Assembly trainModeAsm,
        Func<bool> isSandbox)
    {
        ctx.LogInfo("SpecialFights 2/5: 3x HP single elite (Bygone Effigy)");
        EncounterModel effigyEnc = ModelDb.Encounter<BygoneEffigyElite>().CanonicalInstance;
        MonsterModel baseMonster = ModelDb.Monster<BygoneEffigy>().CanonicalInstance;
        int expectedHp = baseMonster.MinInitialHp * 3;

        object scenario = BuildScenario(
            trainModeAsm,
            new[] { effigyEnc },
            hpMultiplier: 3m,
            altSeed: "SPEC3XEFFIGY",
            expectedKey: "BYGONE_EFFIGY_ELITE@HP_3X",
            targetName: "Bygone Effigy (3× HP)");

        Task task = LaunchScenario(trainModeAsm, scenario);
        if (!await ctx.WaitUntilAsync(() => task.IsCompleted || (isSandbox() && CombatManager.Instance.IsInProgress),
                12000, "3x HP Bygone Effigy sandbox to start"))
            return;

        if (!task.IsCompleted)
        {
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
            CombatState? cs = (rm.DebugOnlyGetState()?.CurrentRoom as CombatRoom)?.CombatState;
            Creature? enemy = cs?.Enemies.FirstOrDefault();
            ctx.Assert(enemy != null && enemy.MaxHp == expectedHp && enemy.CurrentHp == expectedHp,
                $"3x HP Bygone Effigy expected {expectedHp}/{expectedHp}, got {enemy?.CurrentHp ?? -1}/{enemy?.MaxHp ?? -1}");

            Label? banner = LiveVerifyContext.FindControlByName(NRun.Instance!.GlobalUi, "TrainModeSandboxBannerLabel") as Label;
            ctx.Assert(banner != null && banner.Text.Contains("3× HP", StringComparison.Ordinal),
                $"Expected banner to mention '3× HP', got '{banner?.Text ?? "<null>"}'");

            ctx.SaveDebugScreenshot(NRun.Instance!, "special_3x_elite");
            await CreatureCmd.Kill(enemy!, force: true);
            await CombatManager.Instance.CheckWinCondition();
        }
        else
        {
            ctx.Fail("3x HP elite sandbox exited before combat started");
        }

        if (await ctx.WaitUntilAsync(() => task.IsCompleted, 10000, "3x HP elite sandbox teardown"))
            await AssertOutcomeAsync(ctx, trainModeAsm, task, "Victory");
    }

    private static async Task VerifyScaledBossesAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        Assembly trainModeAsm,
        Func<bool> isSandbox)
    {
        ctx.LogInfo("SpecialFights Boss A: 5x HP Act Boss (Vantom)");
        EncounterModel vantomEnc = ModelDb.Encounter<VantomBoss>().CanonicalInstance;
        int expectedVantom5x = ModelDb.Monster<Vantom>().CanonicalInstance.MinInitialHp * 5;

        object vantomScenario = BuildScenario(
            trainModeAsm,
            new[] { vantomEnc },
            hpMultiplier: 5m,
            altSeed: "SPEC5XVANTOM",
            expectedKey: "VANTOM_BOSS@HP_5X",
            targetName: "Vantom (5× HP)");

        Task vantomTask = LaunchScenario(trainModeAsm, vantomScenario);
        if (await ctx.WaitUntilAsync(() => vantomTask.IsCompleted || (isSandbox() && CombatManager.Instance.IsInProgress),
                12000, "5x HP Vantom Boss sandbox to start"))
        {
            if (!vantomTask.IsCompleted)
            {
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                CombatState? cs = (rm.DebugOnlyGetState()?.CurrentRoom as CombatRoom)?.CombatState;
                Creature? boss = cs?.Enemies.FirstOrDefault();
                ctx.Assert(boss != null && boss.MaxHp == expectedVantom5x && boss.CurrentHp == expectedVantom5x,
                    $"5x HP Vantom expected {expectedVantom5x}/{expectedVantom5x}, got {boss?.CurrentHp ?? -1}/{boss?.MaxHp ?? -1}");

                Label? banner = LiveVerifyContext.FindControlByName(NRun.Instance!.GlobalUi, "TrainModeSandboxBannerLabel") as Label;
                ctx.Assert(banner != null && banner.Text.Contains("5× HP", StringComparison.Ordinal),
                    $"Expected Boss banner to mention '5× HP', got '{banner?.Text ?? "<null>"}'");

                ctx.SaveDebugScreenshot(NRun.Instance!, "special_5x_boss");
                await CreatureCmd.Kill(cs!.PlayerCreatures.Single(), force: true);
            }
            else
            {
                ctx.Fail("5x HP Vantom boss sandbox exited before combat started");
            }

            if (await ctx.WaitUntilAsync(() => vantomTask.IsCompleted, 10000, "5x HP Vantom boss teardown"))
                await AssertOutcomeAsync(ctx, trainModeAsm, vantomTask, "Defeat");
        }

        ctx.LogInfo("SpecialFights Boss B: 2x HP multi-phase Boss (Test Subject phases 1, 2 and 3)");
        EncounterModel tsEnc = ModelDb.Encounter<TestSubjectBoss>().CanonicalInstance;
        TestSubject canonicalTs = (TestSubject)ModelDb.Monster<TestSubject>().CanonicalInstance;
        int expectedPhase1 = canonicalTs.FirstFormHp * 2;
        int expectedPhase2 = canonicalTs.SecondFormHp * 2;

        object tsScenario = BuildScenario(
            trainModeAsm,
            new[] { tsEnc },
            hpMultiplier: 2m,
            altSeed: "SPEC2XTESTSUBJ",
            expectedKey: "TEST_SUBJECT_BOSS@HP_2X",
            targetName: "Test Subject (2× HP)");

        Task tsTask = LaunchScenario(trainModeAsm, tsScenario);
        if (await ctx.WaitUntilAsync(() => tsTask.IsCompleted || (isSandbox() && CombatManager.Instance.IsInProgress),
                12000, "2x HP Test Subject Boss sandbox to start"))
        {
            if (!tsTask.IsCompleted)
            {
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                CombatState? cs = (rm.DebugOnlyGetState()?.CurrentRoom as CombatRoom)?.CombatState;
                Creature? ts = cs?.Enemies.FirstOrDefault(e => e.Monster is TestSubject);
                ctx.Assert(ts != null && ts.MaxHp == expectedPhase1 && ts.CurrentHp == expectedPhase1,
                    $"2x HP Test Subject Phase 1 expected {expectedPhase1}/{expectedPhase1}, got {ts?.CurrentHp ?? -1}/{ts?.MaxHp ?? -1}");

                if (ts?.Monster is TestSubject liveTs && cs != null)
                {
                    foreach (int expected in new[] { expectedPhase2, canonicalTs.ThirdFormHp * 2 })
                    {
                        await CreatureCmd.Kill(ts);
                        await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                        if (liveTs.NextMove != null)
                            await liveTs.NextMove.PerformMove(cs.PlayerCreatures);
                        await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                        ctx.Assert(ts.IsAlive && ts.MaxHp == expected && ts.CurrentHp == expected,
                            $"2x Test Subject revive expected {expected}, got {ts.CurrentHp}/{ts.MaxHp}");
                    }
                }

                ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"),
                    "TrainModeEndSandboxButton (2x Test Subject boss)");
            }
            else
            {
                ctx.Fail("2x HP Test Subject boss sandbox exited before combat started");
            }

            if (await ctx.WaitUntilAsync(() => tsTask.IsCompleted, 10000, "2x HP Test Subject boss teardown"))
                await tsTask;
        }
    }

    private static async Task VerifyOvergrowthAll3AndWrigglersAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        Assembly trainModeAsm,
        Func<bool> isSandbox)
    {
        ctx.LogInfo("SpecialFights 3/5: Overgrowth All-3 multi-elite (1.5x HP) + PhrogParasite wriggler summon");
        var encs = new EncounterModel[]
        {
            ModelDb.Encounter<BygoneEffigyElite>(),
            ModelDb.Encounter<ByrdonisElite>(),
            ModelDb.Encounter<PhrogParasiteElite>(),
        };

        object scenario = BuildScenario(
            trainModeAsm,
            encs,
            hpMultiplier: 1.5m,
            altSeed: "SPECOVER3",
            expectedKey: "MULTI_ELITE:BYGONE_EFFIGY_ELITE+BYRDONIS_ELITE+PHROG_PARASITE_ELITE@HP_1_5X",
            targetName: "Bygone Effigy + Byrdonis + Phrog Parasite (1.5× HP)");

        Task task = LaunchScenario(trainModeAsm, scenario);
        if (!await ctx.WaitUntilAsync(() => task.IsCompleted || (isSandbox() && CombatManager.Instance.IsInProgress),
                14000, "Overgrowth All-3 sandbox to start"))
            return;

        if (!task.IsCompleted)
        {
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 4);
            CombatState? cs = (rm.DebugOnlyGetState()?.CurrentRoom as CombatRoom)?.CombatState;
            ctx.Assert(cs != null && cs.Enemies.Count == 3,
                $"Overgrowth All-3 expected 3 initial enemies, got {cs?.Enemies.Count ?? -1}");

            if (cs != null)
            {
                VerifyEnemyNodesOnScreen(ctx, cs, "Overgrowth All-3");
                Creature? phrog = cs.Enemies.FirstOrDefault(e => e.Monster is PhrogParasite);
                Creature? effigy = cs.Enemies.FirstOrDefault(e => e.Monster is BygoneEffigy);
                Creature? byrdonis = cs.Enemies.FirstOrDefault(e => e.Monster is Byrdonis);
                ctx.Assert(phrog != null && effigy != null && byrdonis != null,
                    "Overgrowth All-3 missing one of BygoneEffigy, Byrdonis, PhrogParasite");

                if (effigy != null)
                {
                    int expectedEffigy = (int)Math.Round(effigy.Monster!.MinInitialHp * 1.5m, MidpointRounding.AwayFromZero);
                    ctx.Assert(effigy.MaxHp == expectedEffigy,
                        $"Overgrowth All-3 1.5x BygoneEffigy expected {expectedEffigy} HP, got {effigy.MaxHp}");
                }

                ctx.SaveDebugScreenshot(NRun.Instance!, "special_overgrowth_all3");

                // Kill PhrogParasite and verify 4 scaled Wrigglers spawn cleanly without crashing or disturbing neighbors.
                if (phrog != null)
                {
                    await CreatureCmd.Kill(phrog);
                    bool wrigglersReady = await ctx.WaitUntilAsync(
                        () => cs.Enemies.Count(e => e.Monster is Wriggler && e.IsAlive &&
                            NCombatRoom.Instance?.GetCreatureNode(e)?.IsVisibleInTree() == true) == 4,
                        6000,
                        "PhrogParasite death to summon 4 Wrigglers in multi-elite fight");
                    if (wrigglersReady)
                    {
                        await LiveVerifyContext.AwaitFrames(NRun.Instance!, 4);
                        var wrigglers = cs.Enemies.Where(e => e.Monster is Wriggler && e.IsAlive).ToList();
                        VerifyEnemyNodesOnScreen(ctx, cs, "Wriggler reveal");
                        ctx.Assert(wrigglers.Select(w => w.MaxHp).Distinct().Count() == 4 &&
                            wrigglers.All(w => w.MaxHp == Math.Round(w.MonsterMaxHpBeforeModification!.Value * 1.5m,
                                MidpointRounding.AwayFromZero)), "Wrigglers lost distinct base rolls or 1.5x scaling");
                        ctx.Assert(effigy != null && effigy.IsAlive && byrdonis != null && byrdonis.IsAlive,
                            "BygoneEffigy and Byrdonis should remain alive after PhrogParasite summons Wrigglers");
                        ctx.Assert(wrigglers.All(w => NCombatRoom.Instance?.GetCreatureNode(w) != null),
                            "Every summoned Wriggler must have a live NCreature node");
                        ctx.SaveDebugScreenshot(NRun.Instance!, "special_overgrowth_wrigglers");
                    }
                }
            }

            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"),
                "TrainModeEndSandboxButton (Overgrowth All-3)");
        }
        else
        {
            ctx.Fail("Overgrowth All-3 sandbox exited before combat started");
        }

        if (await ctx.WaitUntilAsync(() => task.IsCompleted, 10000, "Overgrowth All-3 sandbox teardown"))
            await task;
    }

    private static async Task VerifyHiveAll3AndDecimillipedeDeathAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        Assembly trainModeAsm,
        Func<bool> isSandbox)
    {
        ctx.LogInfo("SpecialFights 4/5: Hive All-3 multi-elite (2x HP) + Decimillipede death isolation");
        var encs = new EncounterModel[]
        {
            ModelDb.Encounter<DecimillipedeElite>(),
            ModelDb.Encounter<EntomancerElite>(),
            ModelDb.Encounter<InfestedPrismsElite>(),
        };

        object scenario = BuildScenario(
            trainModeAsm,
            encs,
            hpMultiplier: 2m,
            altSeed: "SPECHIVE3",
            expectedKey: "MULTI_ELITE:DECIMILLIPEDE_ELITE+ENTOMANCER_ELITE+INFESTED_PRISMS_ELITE@HP_2X",
            targetName: "Decimillipede + Entomancer + Infested Prism (2× HP)");

        Task task = LaunchScenario(trainModeAsm, scenario);
        if (!await ctx.WaitUntilAsync(() => task.IsCompleted || (isSandbox() && CombatManager.Instance.IsInProgress),
                14000, "Hive All-3 sandbox to start"))
            return;

        if (!task.IsCompleted)
        {
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 4);
            CombatState? cs = (rm.DebugOnlyGetState()?.CurrentRoom as CombatRoom)?.CombatState;
            ctx.Assert(cs != null && cs.Enemies.Count == 5,
                $"Hive All-3 expected 5 initial enemies (3 segments + Entomancer + InfestedPrism), got {cs?.Enemies.Count ?? -1}");

            if (cs != null)
            {
                VerifyEnemyNodesOnScreen(ctx, cs, "Hive All-3");
                var segments = cs.Enemies.Where(e => e.Monster is DecimillipedeSegment).ToList();
                Creature? entomancer = cs.Enemies.FirstOrDefault(e => e.Monster is Entomancer);
                Creature? prism = cs.Enemies.FirstOrDefault(e => e.Monster is InfestedPrism);

                ctx.Assert(segments.Count == 3 && entomancer != null && prism != null,
                    "Hive All-3 missing Decimillipede segments, Entomancer, or InfestedPrism");

                int minSeg2x = ModelDb.Monster<DecimillipedeSegmentFront>().MinInitialHp * 2;
                ctx.Assert(segments.Select(s => s.MaxHp).Distinct().Count() == 3 && segments.All(s =>
                    s.MaxHp % 4 == 0 && s.GetPower<ReattachPower>()?.Amount == 50),
                    "2x segments must retain distinct normalized HP and a 50 HP reattach");
                ctx.Assert(segments.All(s => s.MaxHp >= minSeg2x),
                    $"2x Decimillipede segments should stay >= {minSeg2x} HP after AfterAddedToRoom (got {string.Join(", ", segments.Select(s => s.MaxHp))})");
                if (entomancer != null)
                    ctx.Assert(entomancer.MaxHp == entomancer.Monster!.MinInitialHp * 2,
                        $"2x Entomancer expected {entomancer.Monster.MinInitialHp * 2} HP, got {entomancer.MaxHp}");

                ctx.SaveDebugScreenshot(NRun.Instance!, "special_hive_all3");

                // Kill all 3 Decimillipede segments and verify Entomancer & InfestedPrism survive with live nodes!
                foreach (Creature seg in segments)
                    await CreatureCmd.Kill(seg);
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 8);

                ctx.Assert(CombatManager.Instance.IsInProgress,
                    "Combat must remain in progress after Decimillipede dies while Entomancer & InfestedPrism live");
                ctx.Assert(entomancer != null && entomancer.IsAlive && cs.ContainsCreature(entomancer) &&
                           NCombatRoom.Instance?.GetCreatureNode(entomancer) != null,
                    "Entomancer creature and NCreature node must survive Decimillipede DoFadeOutOnAllSegments");
                ctx.Assert(prism != null && prism.IsAlive && cs.ContainsCreature(prism) &&
                           NCombatRoom.Instance?.GetCreatureNode(prism) != null,
                    "InfestedPrism creature and NCreature node must survive Decimillipede DoFadeOutOnAllSegments");
                ctx.Assert(cs.Enemies.All(e => e.Monster is not DecimillipedeSegment),
                    "Dead Decimillipede segments should be removed from CombatState.Enemies once all segments die");
            }

            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"),
                "TrainModeEndSandboxButton (Hive All-3)");
        }
        else
        {
            ctx.Fail("Hive All-3 sandbox exited before combat started");
        }

        if (await ctx.WaitUntilAsync(() => task.IsCompleted, 10000, "Hive All-3 sandbox teardown"))
            await task;
    }

    private static async Task VerifyActAll3SpawnAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        Assembly trainModeAsm,
        Func<bool> isSandbox,
        string label,
        string seed,
        EncounterModel[] encounters,
        int expectedInitialCount,
        string screenshotName)
    {
        ctx.LogInfo($"SpecialFights 5/5: {label} spawn & layout check");
        object scenario = BuildScenario(
            trainModeAsm,
            encounters,
            hpMultiplier: 1m,
            altSeed: seed,
            expectedKey: "MULTI_ELITE:" + string.Join("+", encounters.Select(e => e.CanonicalInstance.Id.Entry).OrderBy(x => x, StringComparer.Ordinal)),
            targetName: label);

        Task task = LaunchScenario(trainModeAsm, scenario);
        if (!await ctx.WaitUntilAsync(() => task.IsCompleted || (isSandbox() && CombatManager.Instance.IsInProgress),
                14000, $"{label} sandbox to start"))
            return;

        if (!task.IsCompleted)
        {
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 4);
            CombatState? cs = (rm.DebugOnlyGetState()?.CurrentRoom as CombatRoom)?.CombatState;
            ctx.Assert(cs != null && cs.Enemies.Count == expectedInitialCount,
                $"{label} expected {expectedInitialCount} initial enemies, got {cs?.Enemies.Count ?? -1}");
            if (cs != null)
                VerifyEnemyNodesOnScreen(ctx, cs, label);

            ctx.SaveDebugScreenshot(NRun.Instance!, screenshotName);
            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"),
                $"TrainModeEndSandboxButton ({label})");
        }
        else
        {
            ctx.Fail($"{label} sandbox exited before combat started");
        }

        if (await ctx.WaitUntilAsync(() => task.IsCompleted, 10000, $"{label} sandbox teardown"))
            await task;
    }

    private static void VerifyEnemyNodesOnScreen(LiveVerifyContext ctx, CombatState cs, string label)
    {
        Vector2 vp = NRun.Instance!.GetViewportRect().Size;
        ctx.AssertActiveScreen(s => ReferenceEquals(s, NCombatRoom.Instance), label);
        ctx.AssertNotOccludedAt(vp * 0.5f, NRun.Instance!, label);
        var slots = cs.Encounter!.Slots;
        ctx.Assert(slots.Distinct().Count() == slots.Count &&
            slots.Where(slot => cs.Enemies.Any(e => e.SlotName == slot)).SequenceEqual(cs.Enemies.Select(e => e.SlotName)),
            $"{label}: combined slot order differs from enemy order");
        Control? root = LiveVerifyContext.FindControlByName(NCombatRoom.Instance, "TrainModeMultiEliteSlots");
        ctx.Assert(root != null && root.GetChildCount() == slots.Count, $"{label}: missing slot markers");
        ctx.Assert(root != null && slots.All(name => root.GetNodeOrNull<Marker2D>(name) is { } marker &&
            NRun.Instance!.GetViewportRect().HasPoint(marker.GlobalPosition)), $"{label}: off-screen spawn marker");
        ctx.Assert(NCombatRoom.Instance!.SceneContainer.Scale.X > 0 &&
            NCombatRoom.Instance.SceneContainer.Scale.X <= 1f, $"{label}: invalid scene scale");
        var positions = new List<(string Name, Vector2 Pos)>();
        foreach (Creature enemy in cs.Enemies)
        {
            NCreature? node = NCombatRoom.Instance?.GetCreatureNode(enemy);
            ctx.Assert(node != null && GodotObject.IsInstanceValid(node),
                $"{label}: missing NCreature node for {enemy.Name}");
            if (node == null) continue;
            Vector2 gp = node.GlobalPosition;
            Marker2D? marker = root?.GetNodeOrNull<Marker2D>(enemy.SlotName!);
            ctx.Assert(marker != null && marker.GlobalPosition.DistanceTo(gp) < 1f,
                $"{label}: {enemy.Name} lost its slot position");
            Rect2 hitbox = node.Hitbox.GetGlobalRect();
            ctx.Assert(hitbox.Size.X > 0 && hitbox.Position.X >= 0 && hitbox.End.X <= vp.X + 1f &&
                hitbox.Position.Y >= 0 && hitbox.End.Y <= vp.Y + 1f, $"{label}: {enemy.Name} hitbox outside viewport");
            ctx.Assert(gp.X > 0 && gp.X < vp.X && gp.Y > 0 && gp.Y < vp.Y,
                $"{label}: {enemy.Name} GlobalPosition {gp} outside viewport {vp}");
            positions.Add((enemy.Name, gp));
        }
        for (int i = 0; i < positions.Count; i++)
        {
            for (int j = i + 1; j < positions.Count; j++)
            {
                float dist = positions[i].Pos.DistanceTo(positions[j].Pos);
                ctx.Assert(dist > 20f,
                    $"{label}: {positions[i].Name} and {positions[j].Name} stacked at identical position ({positions[i].Pos} vs {positions[j].Pos})");
            }
        }
    }

    private static object BuildScenario(
        Assembly trainModeAsm,
        EncounterModel[] encounters,
        decimal hpMultiplier,
        string altSeed,
        string expectedKey,
        string targetName)
    {
        Type scenarioType = trainModeAsm.GetType("TrainMode.Sandbox.SandboxScenario", true)!;
        object scenario = Activator.CreateInstance(scenarioType)!;
        void Set(string prop, object? value) => scenarioType.GetProperty(prop)!.SetValue(scenario, value);
        Set("CanonicalEncounter", encounters[0].CanonicalInstance);
        Set("AdditionalCanonicalEncounters", encounters.Skip(1).Select(e => e.CanonicalInstance).ToArray());
        Set("EnemyHpMultiplier", hpMultiplier);
        string? computedKey = (string?)scenarioType.GetProperty("EffectiveEncounterId")!.GetValue(scenario);
        if (computedKey != expectedKey)
            throw new InvalidOperationException($"Expected {expectedKey}, got {computedKey}");
        Set("AltSeed", altSeed);
        Set("IsWhatIf", true);
        Set("CandidateLabel", "Current Deck");
        Set("TargetName", targetName);
        return scenario;
    }

    private static async Task AssertOutcomeAsync(LiveVerifyContext ctx, Assembly mod, Task task, string outcome)
    {
        await task;
        object result = task.GetType().GetProperty("Result")!.GetValue(task)!;
        ctx.Assert(result.GetType().GetProperty("Outcome")!.GetValue(result)?.ToString() == outcome,
            $"Expected {outcome} on special fight teardown");
        AssertCleared(ctx, mod, outcome);
    }

    private static Task LaunchScenario(Assembly trainModeAsm, object scenario)
    {
        Type runnerType = trainModeAsm.GetType("TrainMode.Sandbox.DetachedSandboxRunner", true)!;
        MethodInfo run = runnerType.GetMethod("RunAsync", AllStatic)!;
        return (Task)run.Invoke(null, new[] { scenario })!;
    }
}

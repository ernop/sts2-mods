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

        await VerifyWhatIfUiAsync(ctx, state, trainModeAsm);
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

        ctx.AssertGameStateUnchanged(rm, baseline, "Special fights checks");
    }

    private static async Task VerifyWhatIfUiAsync(LiveVerifyContext ctx, RunState state, Assembly trainModeAsm)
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
            var targetSelect = LiveVerifyContext.FindControlByName(panel, "TrainModeWhatIfTargetSelect") as OptionButton;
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
                List<string> items = Enumerable.Range(0, targetSelect.ItemCount)
                    .Select(i => targetSelect.GetItemText(i))
                    .ToList();
                int bossIdx = items.FindIndex(t => t.StartsWith("Act Boss: ", StringComparison.Ordinal));
                int eliteCount = items.Count(t => t.StartsWith("Elite: ", StringComparison.Ordinal));
                int pairCount = items.Count(t => t.StartsWith("Multi-Elite (2): ", StringComparison.Ordinal));
                int all3Idx = items.FindIndex(t => t.StartsWith("Multi-Elite (All 3): ", StringComparison.Ordinal));

                ctx.Assert(bossIdx >= 0, "Missing 'Act Boss: ...' target in What-If dropdown");
                ctx.Assert(eliteCount >= 3, $"Expected >=3 single elites in What-If dropdown, got {eliteCount}");
                ctx.Assert(pairCount == 3, $"Expected 3 multi-elite pairs for 3-elite act, got {pairCount}");
                ctx.Assert(all3Idx >= 0, "Missing 'Multi-Elite (All 3): ...' target in What-If dropdown");

                if (bossIdx >= 0 && hpSelect != null && hpSelect.ItemCount == 5)
                {
                    targetSelect.Select(bossIdx);
                    targetSelect.EmitSignal(OptionButton.SignalName.ItemSelected, (long)bossIdx);
                    hpSelect.Select(4); // 5x HP
                    hpSelect.EmitSignal(OptionButton.SignalName.ItemSelected, 4L);
                    await LiveVerifyContext.AwaitFrames(panel, 2);
                    Control? bossPortrait = LiveVerifyContext.FindControlByName(panel, "TrainModeWhatIfTargetPortrait");
                    ctx.Assert(bossPortrait != null && bossPortrait.Visible,
                        "Act Boss target at 5x HP should display visible portrait frame");
                }

                if (all3Idx >= 0)
                {
                    targetSelect.Select(all3Idx);
                    targetSelect.EmitSignal(OptionButton.SignalName.ItemSelected, (long)all3Idx);
                    await LiveVerifyContext.AwaitFrames(panel, 2);
                    Control? portrait = LiveVerifyContext.FindControlByName(panel, "TrainModeWhatIfTargetPortrait");
                    ctx.Assert(portrait != null && portrait.Visible,
                        "Multi-Elite All-3 target should display visible portrait frame");
                    Button? simBtn = LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeWhatIfSimFresh");
                    ctx.Assert(simBtn != null && simBtn.GetGlobalRect().End.X <= panel.GetGlobalRect().End.X + 1f,
                        $"Long Multi-Elite All-3 label pushed TrainModeWhatIfSimFresh outside panel ({simBtn?.GetGlobalRect().End.X:F1} > {panel.GetGlobalRect().End.X:F1})");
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
            encounterIdOverride: "BYGONE_EFFIGY_ELITE@HP_3X",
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
            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"),
                "TrainModeEndSandboxButton (3x elite)");
        }
        else
        {
            ctx.Fail("3x HP elite sandbox exited before combat started");
        }

        if (await ctx.WaitUntilAsync(() => task.IsCompleted, 10000, "3x HP elite sandbox teardown"))
            await task;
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
            encounterIdOverride: "VANTOM_BOSS@HP_5X",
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
                ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"),
                    "TrainModeEndSandboxButton (5x Vantom boss)");
            }
            else
            {
                ctx.Fail("5x HP Vantom boss sandbox exited before combat started");
            }

            if (await ctx.WaitUntilAsync(() => vantomTask.IsCompleted, 10000, "5x HP Vantom boss teardown"))
                await vantomTask;
        }

        ctx.LogInfo("SpecialFights Boss B: 2x HP multi-phase Boss (Test Subject Phase 1 -> Phase 2 revive)");
        EncounterModel tsEnc = ModelDb.Encounter<TestSubjectBoss>().CanonicalInstance;
        TestSubject canonicalTs = (TestSubject)ModelDb.Monster<TestSubject>().CanonicalInstance;
        int expectedPhase1 = canonicalTs.FirstFormHp * 2;
        int expectedPhase2 = canonicalTs.SecondFormHp * 2;

        object tsScenario = BuildScenario(
            trainModeAsm,
            new[] { tsEnc },
            hpMultiplier: 2m,
            altSeed: "SPEC2XTESTSUBJ",
            encounterIdOverride: "TEST_SUBJECT_BOSS@HP_2X",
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
                    await CreatureCmd.Kill(ts);
                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                    if (liveTs.NextMove != null)
                        await liveTs.NextMove.PerformMove(cs.PlayerCreatures);
                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                    ctx.Assert(ts.IsAlive && ts.MaxHp == expectedPhase2 && ts.CurrentHp == expectedPhase2,
                        $"2x HP Test Subject Phase 2 revive expected {expectedPhase2}/{expectedPhase2}, got {ts.CurrentHp}/{ts.MaxHp} (alive={ts.IsAlive})");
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
            encounterIdOverride: "MULTI_ELITE:BYGONE_EFFIGY_ELITE+BYRDONIS_ELITE+PHROG_PARASITE_ELITE@HP_1_5X",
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
                        () => cs.Enemies.Count(e => e.Monster is Wriggler && e.IsAlive) == 4,
                        6000,
                        "PhrogParasite death to summon 4 Wrigglers in multi-elite fight");
                    if (wrigglersReady)
                    {
                        await LiveVerifyContext.AwaitFrames(NRun.Instance!, 4);
                        var wrigglers = cs.Enemies.Where(e => e.Monster is Wriggler && e.IsAlive).ToList();
                        int minWrigglerScaled = (int)Math.Round(ModelDb.Monster<Wriggler>().MinInitialHp * 1.5m, MidpointRounding.AwayFromZero);
                        ctx.Assert(wrigglers.All(w => w.MaxHp >= minWrigglerScaled),
                            $"Summoned Wrigglers in 1.5x fight should have >= {minWrigglerScaled} HP (got {string.Join(", ", wrigglers.Select(w => w.MaxHp))})");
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
            encounterIdOverride: "MULTI_ELITE:DECIMILLIPEDE_ELITE+ENTOMANCER_ELITE+INFESTED_PRISMS_ELITE@HP_2X",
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
            encounterIdOverride: "MULTI_ELITE:" + string.Join("+", encounters.Select(e => e.CanonicalInstance.Id.Entry).OrderBy(x => x, StringComparer.Ordinal)),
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
        var positions = new List<(string Name, Vector2 Pos)>();
        foreach (Creature enemy in cs.Enemies)
        {
            NCreature? node = NCombatRoom.Instance?.GetCreatureNode(enemy);
            ctx.Assert(node != null && GodotObject.IsInstanceValid(node),
                $"{label}: missing NCreature node for {enemy.Name}");
            if (node == null) continue;
            Vector2 gp = node.GlobalPosition;
            ctx.Assert(gp.X > 100f && gp.X < vp.X + 40f && gp.Y > 80f && gp.Y < vp.Y + 40f,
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
        string encounterIdOverride,
        string targetName)
    {
        Type scenarioType = trainModeAsm.GetType("TrainMode.Sandbox.SandboxScenario", true)!;
        object scenario = Activator.CreateInstance(scenarioType)!;
        void Set(string prop, object? value) => scenarioType.GetProperty(prop)!.SetValue(scenario, value);
        Set("CanonicalEncounter", encounters[0].CanonicalInstance);
        Set("AdditionalCanonicalEncounters", encounters.Skip(1).Select(e => e.CanonicalInstance).ToArray());
        Set("EnemyHpMultiplier", hpMultiplier);
        Set("EncounterIdOverride", encounterIdOverride);
        Set("AltSeed", altSeed);
        Set("IsWhatIf", true);
        Set("CandidateLabel", "Current Deck");
        Set("TargetName", targetName);
        return scenario;
    }

    private static Task LaunchScenario(Assembly trainModeAsm, object scenario)
    {
        Type runnerType = trainModeAsm.GetType("TrainMode.Sandbox.DetachedSandboxRunner", true)!;
        MethodInfo run = runnerType.GetMethod("RunAsync", AllStatic)!;
        return (Task)run.Invoke(null, new[] { scenario })!;
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace LiveVerify;

/// <summary>
/// Full UI-driven live verification suite for Training Mode:
///   1. Runtime check
///   2. Map Hover Predictor UI positioning, MouseFilter, & probability normalization
///   3. Native What-If IOverlayScreen + unoccluded sandbox combat + real RelicCmd (Strawberry) + save invariance
///   4. Real Staging IOverlayScreen -> Practice Fight -> Unoccluded Sandbox -> End Test -> Enter Real
/// </summary>
internal static class TrainModeLiveScenario
{
    private const BindingFlags AllStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags AllInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static async Task RunAsync(LiveVerifyContext ctx, NMapScreen mapScreen, Assembly trainModeAsm)
    {
        ctx.LogInfo("TrainingMode 1/4: Runtime enabled check");
        Type modRuntimeType = trainModeAsm.GetType("TrainMode.ModRuntime")
            ?? throw new MissingMemberException("TrainMode.ModRuntime");
        if (!ctx.Assert((bool)modRuntimeType.GetProperty("Enabled", AllStatic)!.GetValue(null)!, "TrainMode.ModRuntime.Enabled is false"))
            return;

        RunManager? rm = RunManager.Instance;
        RunState? state = rm?.DebugOnlyGetState();
        Player? me = state != null ? LocalContext.GetMe(state) : null;
        if (rm == null || state == null || me == null)
        {
            ctx.Fail("RunManager/RunState/Player unavailable during TrainingMode checks");
            return;
        }

        string baselineJson = LiveVerifyContext.SnapshotGameStateJson(rm);
        int baselineDeckCount = PileType.Deck.GetPile(me).Cards.Count;
        int baselineMaxHp = me.Creature.MaxHp;

        Type sessionType = trainModeAsm.GetType("TrainMode.Sandbox.SandboxSession")!;
        PropertyInfo isInSandboxProp = sessionType.GetProperty("IsInSandbox", AllStatic)!;
        bool IsSandbox() => (bool)isInSandboxProp.GetValue(null)!;

        // Verify non-saving LiveVerify runs never auto-persist to user://trainmode_store
        Type recorderType = trainModeAsm.GetType("TrainMode.Core.RunStateRecorder")
            ?? throw new MissingMemberException("TrainMode.Core.RunStateRecorder");
        MethodInfo shouldPersistMethod = recorderType.GetMethod("ShouldPersist", AllStatic)
            ?? throw new MissingMemberException("RunStateRecorder.ShouldPersist");
        MethodInfo setOverrideDirMethod = recorderType.GetMethod("SetOverrideDirectoryForTest", AllStatic)
            ?? throw new MissingMemberException("RunStateRecorder.SetOverrideDirectoryForTest");

        bool wouldPersistDefault = (bool)shouldPersistMethod.Invoke(null, new object?[] { rm, null })!;
        ctx.Assert(!wouldPersistDefault, "RunStateRecorder.ShouldPersist should be false for non-saving LiveVerify run");

        string tempStoreDir = Path.Combine(Path.GetTempPath(), $"trainmode_live_store_{Guid.NewGuid():N}");
        setOverrideDirMethod.Invoke(null, new object?[] { tempStoreDir });
        try
        {
            // 2. Map Hover Predictor UI + Distribution check
            await VerifyMapPredictorUiAsync(ctx, rm, state, mapScreen, trainModeAsm, baselineJson);

            // 3. What-If UI Overlay + Multi-Target + Occlusion + Strawberry RelicCmd check
            await VerifyWhatIfUiAndRelicCmdAsync(
                ctx, rm, state, me, mapScreen, trainModeAsm,
                IsSandbox, baselineDeckCount, baselineMaxHp, baselineJson);

            // 4. Staging UI -> Practice Fight -> Occlusion -> End Test -> Enter Real
            await VerifyStagingUiFlowAsync(
                ctx, rm, state, mapScreen, IsSandbox, baselineJson, recorderType, tempStoreDir);
        }
        finally
        {
            setOverrideDirMethod.Invoke(null, new object?[] { null });
            if (Directory.Exists(tempStoreDir))
                Directory.Delete(tempStoreDir, recursive: true);
        }

        ctx.LogInfo("TrainingMode checks passed");
    }

    private static async Task VerifyMapPredictorUiAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        RunState state,
        NMapScreen mapScreen,
        Assembly trainModeAsm,
        string baselineJson)
    {
        ctx.LogInfo("TrainingMode 2/4: Map hover predictor UI & ex-seed distributions");
        if (!mapScreen.IsOpen)
            mapScreen.Open(isOpenedFromTopBar: true);
        await LiveVerifyContext.AwaitFrames(mapScreen, 6);

        var pointDictField = AccessTools.Field(typeof(NMapScreen), "_mapPointDictionary")!;
        var dict = (Dictionary<MapCoord, NMapPoint>)pointDictField.GetValue(mapScreen)!;

        NMapPoint? monsterPt = dict.Values.FirstOrDefault(p => GodotObject.IsInstanceValid(p) && p.Point.PointType == MapPointType.Monster && p.Point.coord.row >= 0);
        NMapPoint? elitePt = dict.Values.FirstOrDefault(p => GodotObject.IsInstanceValid(p) && p.Point.PointType == MapPointType.Elite);
        NMapPoint? unknownPt = dict.Values.FirstOrDefault(p => GodotObject.IsInstanceValid(p) && p.Point.PointType == MapPointType.Unknown);

        Control? panel = mapScreen.GetNodeOrNull<Control>("TrainModeMapPredictorPanel");
        if (ctx.Assert(panel != null, "TrainModeMapPredictorPanel missing on NMapScreen"))
        {
            ctx.Assert(panel!.MouseFilter == Control.MouseFilterEnum.Ignore,
                $"Predictor panel MouseFilter expected Ignore, got {panel.MouseFilter}");

            Type predictorType = trainModeAsm.GetType("TrainMode.MapPredictor.MapNodePredictor")!;
            MethodInfo predictMethod = predictorType.GetMethod("Predict", AllStatic)!;
            Vector2 vpSize = mapScreen.GetViewportRect().Size;

            foreach (NMapPoint? pt in new[] { monsterPt, elitePt, unknownPt })
            {
                if (pt == null) continue;
                pt.EmitSignal(Control.SignalName.MouseEntered);
                await LiveVerifyContext.AwaitFrames(mapScreen, 3);

                if (ctx.Assert(panel.Visible, $"Predictor panel did not appear on hover ({pt.Point.PointType})"))
                {
                    Rect2 r = panel.GetGlobalRect();
                    ctx.Assert(r.Position.Y >= 88f && r.End.Y <= vpSize.Y - 80f,
                        $"Predictor panel Y bounds [{r.Position.Y:F1}, {r.End.Y:F1}] intrude on TopBar or bottom controls (vpY={vpSize.Y:F1})");
                    if (pt.Point.PointType is MapPointType.Monster or MapPointType.Elite)
                    {
                        int visualCount = CountDescendantCreatureVisuals(panel);
                        ctx.Assert(visualCount > 0,
                            $"Predictor panel rendered {visualCount} NCreatureVisuals for {pt.Point.PointType} (expected >= 1)");
                    }
                    if (pt == monsterPt)
                        ctx.SaveDebugScreenshot(mapScreen, "map_predictor");
                }

                object pred = predictMethod.Invoke(null, new object[] { state, pt.Point })!;
                ValidatePredictionDistribution(ctx, pt.Point.PointType, pred);

                pt.EmitSignal(Control.SignalName.MouseExited);
                await LiveVerifyContext.AwaitFrames(mapScreen, 2);
                ctx.Assert(!panel.Visible, $"Predictor panel remained visible after MouseExited ({pt.Point.PointType})");
            }
        }

        mapScreen.Close();
        await LiveVerifyContext.AwaitFrames(mapScreen, 6);
        if (panel != null && GodotObject.IsInstanceValid(panel))
            ctx.Assert(!panel.Visible, "Predictor panel still visible after NMapScreen.Close");

        ctx.AssertGameStateUnchanged(rm, baselineJson, "MapNodePredictor UI hover");
    }

    private static int CountDescendantCreatureVisuals(Node root)
    {
        int count = 0;
        foreach (Node child in root.GetChildren())
        {
            if (child is MegaCrit.Sts2.Core.Nodes.Combat.NCreatureVisuals)
                count++;
            count += CountDescendantCreatureVisuals(child);
        }
        return count;
    }

    private static void ValidatePredictionDistribution(LiveVerifyContext ctx, MapPointType ptType, object pred)
    {
        string formatted = (string)(pred.GetType().GetProperty("FormattedText", AllInst)!.GetValue(pred) ?? "");
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(formatted, @"(\d+(?:\.\d+)?)%"))
        {
            if (double.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out double pct))
                ctx.Assert(pct <= 100.0 + 1e-6, $"Invalid percentage >100% in predictor FormattedText: {m.Value}");
        }
        static double SumProb(object list)
        {
            double sum = 0.0;
            PropertyInfo? prop = null;
            foreach (object item in (IEnumerable)list)
            {
                prop ??= item.GetType().GetProperty("Probability", AllInst)!;
                sum += (double)prop.GetValue(item)!;
            }
            return sum;
        }

        if (ptType == MapPointType.Monster)
        {
            object list = pred.GetType().GetProperty("MonsterDistribution", AllInst)!.GetValue(pred)!;
            int cnt = ((ICollection)list).Count;
            double sum = SumProb(list);
            ctx.Assert(cnt > 0 && Math.Abs(sum - 1.0) <= 1e-3, $"MonsterDistribution invalid (count={cnt}, sum={sum:F5})");
        }
        else if (ptType == MapPointType.Elite)
        {
            object list = pred.GetType().GetProperty("EliteDistribution", AllInst)!.GetValue(pred)!;
            int cnt = ((ICollection)list).Count;
            double sum = SumProb(list);
            ctx.Assert(cnt > 0 && Math.Abs(sum - 1.0) <= 1e-3, $"EliteDistribution invalid (count={cnt}, sum={sum:F5})");
        }
        else if (ptType == MapPointType.Unknown)
        {
            object? uo = pred.GetType().GetProperty("UnknownRoomOdds", AllInst)!.GetValue(pred);
            if (ctx.Assert(uo != null, "UnknownRoomOdds was null for Unknown map node"))
            {
                double sum =
                    (double)uo!.GetType().GetProperty("Event", AllInst)!.GetValue(uo)! +
                    (double)uo.GetType().GetProperty("Monster", AllInst)!.GetValue(uo)! +
                    (double)uo.GetType().GetProperty("Shop", AllInst)!.GetValue(uo)! +
                    (double)uo.GetType().GetProperty("Treasure", AllInst)!.GetValue(uo)! +
                    (double)uo.GetType().GetProperty("Elite", AllInst)!.GetValue(uo)!;
                ctx.Assert(Math.Abs(sum - 1.0) <= 1e-3, $"UnknownRoomOdds sum={sum:F5} != 1.0");
            }
        }
    }

    private static async Task VerifyWhatIfUiAndRelicCmdAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        RunState state,
        Player me,
        NMapScreen mapScreen,
        Assembly trainModeAsm,
        Func<bool> isSandbox,
        int baselineDeckCount,
        int baselineMaxHp,
        string baselineJson)
    {
        ctx.LogInfo("TrainingMode 3/4: Native What-If IOverlayScreen, occlusion, and Strawberry RelicCmd");

        // Part A: Real NCardRewardSelectionScreen -> TrainModeWhatIfButton -> NWhatIfPanel -> Simulate -> Sandbox Combat -> End -> Close
        CardModel optCard = ModelDb.AllCards.First(c => c.CanonicalInstance.Rarity == CardRarity.Common).CanonicalInstance.ToMutable();
        optCard.Owner = me;
        NCardRewardSelectionScreen? rewardScreen = NCardRewardSelectionScreen.ShowScreen(
            new[] { new CardCreationResult(optCard) },
            Array.Empty<CardRewardAlternative>());

        if (!ctx.Assert(rewardScreen != null, "NCardRewardSelectionScreen.ShowScreen returned null"))
            return;

        await LiveVerifyContext.AwaitFrames(rewardScreen!, 3);
        NRun? realNRun = NRun.Instance;
        Button? whatIfBtn = LiveVerifyContext.FindVisibleButtonByName(realNRun?.GlobalUi, "TrainModeWhatIfButton");
        if (ctx.Assert(whatIfBtn != null, "WhatIfHost did not display TrainModeWhatIfButton on NCardRewardSelectionScreen"))
        {
            ctx.ClickButton(whatIfBtn, "TrainModeWhatIfButton");
            await LiveVerifyContext.AwaitFrames(realNRun!, 3);

            Control? panel = null;
            bool opened = await ctx.WaitUntilAsync(() =>
            {
                panel = NOverlayStack.Instance?.Peek() as Control;
                return panel != null && panel.Name == "TrainModeWhatIfPanel";
            }, 3000, "NWhatIfPanel to become top of NOverlayStack");

            if (opened && panel != null)
            {
                ctx.AssertActiveScreen(s => s == (IScreenContext)panel, "NWhatIfPanel overlay");
                ctx.SaveDebugScreenshot(panel, "whatif_panel");

                Button? simBtn = LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeWhatIfSimFresh");
                ctx.ClickButton(simBtn, "TrainModeWhatIfSimFresh");

                bool enteredCombat = await ctx.WaitUntilAsync(
                    () => isSandbox() && CombatManager.Instance.IsInProgress,
                    12000,
                    "What-If sandbox combat to begin");

                string? whatIfAltSeed = null;
                if (enteredCombat)
                {
                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                    Vector2 vpSize = NRun.Instance!.GetViewportRect().Size;
                    Vector2 vpCenter = vpSize * 0.5f;
                    ctx.AssertNotOccludedAt(vpCenter, NRun.Instance!, "What-If sandbox combat");
                    ctx.SaveDebugScreenshot(NRun.Instance!, "whatif_sandbox_combat");

                    RunState? sbState = rm.DebugOnlyGetState();
                    Player? sbMe = sbState != null ? LocalContext.GetMe(sbState) : null;
                    whatIfAltSeed = sbState?.Rng.StringSeed;
                    ctx.Assert(sbState != null && sbState.Rng.StringSeed != state.Rng.StringSeed,
                        $"Sandbox RNG seed matched real seed ({sbState?.Rng.StringSeed})");
                    ctx.Assert(sbMe != null && PileType.Deck.GetPile(sbMe).Cards.Count == baselineDeckCount + 1,
                        $"What-If +Card deck count expected {baselineDeckCount + 1}, got {(sbMe != null ? PileType.Deck.GetPile(sbMe).Cards.Count : -1)}");

                    VerifySandboxBanner(
                        ctx,
                        NRun.Instance!.GlobalUi,
                        vpSize,
                        expectedExactText: null,
                        expectedPrefix: "Sim vs",
                        forbiddenSeed: whatIfAltSeed,
                        contextLabel: "What-If sandbox");

                    Button? endBtn = LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton");
                    ctx.ClickButton(endBtn, "TrainModeEndSandboxButton");
                }

                bool restoredToPanel = await ctx.WaitUntilAsync(
                    () => !isSandbox() && GodotObject.IsInstanceValid(panel) && NOverlayStack.Instance?.Peek() == (IOverlayScreen)panel && panel.Visible,
                    10000,
                    "What-If sandbox to restore back to visible NWhatIfPanel");

                if (restoredToPanel)
                {
                    await LiveVerifyContext.AwaitFrames(panel, 2);
                    Control? sectionsBox = LiveVerifyContext.FindControlByName(panel, "TrainModeWhatIfTargetSections");
                    ctx.Assert(sectionsBox != null && sectionsBox.GetChildCount() == 1,
                        $"NWhatIfPanel expected 1 target section after 1st sim, got {sectionsBox?.GetChildCount() ?? -1}");

                    // Simulate against a 2nd target and verify strictly separated per-target sections
                    Button? target1Btn = LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeWhatIfTargetBtn_1");
                    ctx.Assert(target1Btn != null, "NWhatIfPanel missing TrainModeWhatIfTargetBtn_1");
                    ctx.ClickButton(target1Btn, "TrainModeWhatIfTargetBtn_1");
                    await LiveVerifyContext.AwaitFrames(panel, 2);

                    Button? simBtn2 = LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeWhatIfSimFresh");
                    ctx.ClickButton(simBtn2, "TrainModeWhatIfSimFresh (Target 2)");

                    bool enteredCombat2 = await ctx.WaitUntilAsync(
                        () => isSandbox() && CombatManager.Instance.IsInProgress,
                        12000,
                        "What-If 2nd target sandbox combat to begin");

                    string? whatIfAltSeed2 = null;
                    if (enteredCombat2)
                    {
                        await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                        whatIfAltSeed2 = rm.DebugOnlyGetState()?.Rng.StringSeed;
                        Button? endBtn2 = LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton");
                        ctx.ClickButton(endBtn2, "TrainModeEndSandboxButton (Target 2)");
                    }

                    bool restoredToPanel2 = await ctx.WaitUntilAsync(
                        () => !isSandbox() && GodotObject.IsInstanceValid(panel) && NOverlayStack.Instance?.Peek() == (IOverlayScreen)panel && panel.Visible,
                        10000,
                        "What-If 2nd target sandbox to restore back to visible NWhatIfPanel");

                    if (restoredToPanel2)
                    {
                        await LiveVerifyContext.AwaitFrames(panel, 2);
                        sectionsBox = LiveVerifyContext.FindControlByName(panel, "TrainModeWhatIfTargetSections");
                        ctx.Assert(sectionsBox != null && sectionsBox.GetChildCount() == 2,
                            $"NWhatIfPanel expected 2 per-target sections, got {sectionsBox?.GetChildCount() ?? -1}");

                        Control? sec0 = LiveVerifyContext.FindControlByName(panel, "TrainModeTargetSection_0");
                        Control? sec1 = LiveVerifyContext.FindControlByName(panel, "TrainModeTargetSection_1");
                        ctx.Assert(sec0 != null && sec0.Visible && sec1 != null && sec1.Visible,
                            "NWhatIfPanel missing visible TrainModeTargetSection_0 or TrainModeTargetSection_1");

                        Label? title0 = LiveVerifyContext.FindControlByName(sec0, "TrainModeTargetSectionTitle") as Label;
                        Label? title1 = LiveVerifyContext.FindControlByName(sec1, "TrainModeTargetSectionTitle") as Label;
                        ctx.Assert(title0 != null && title1 != null &&
                                   !string.IsNullOrWhiteSpace(title0.Text) &&
                                   !string.IsNullOrWhiteSpace(title1.Text) &&
                                   !string.Equals(title0.Text, title1.Text, StringComparison.Ordinal),
                            $"NWhatIfPanel target sections should have distinct titles ('{title0?.Text}' vs '{title1?.Text}')");

                        foreach ((int secIdx, Control? sec) in new[] { (0, sec0), (1, sec1) })
                        {
                            Control? compTable = LiveVerifyContext.FindControlByName(sec, "TrainModeWhatIfComparisonTable");
                            Control? rangeStrip = LiveVerifyContext.FindControlByName(sec, "TrainModeOutcomeRangeStrip");
                            Control? trialTable = LiveVerifyContext.FindControlByName(sec, "TrainModeTrialHistoryTable");
                            ctx.Assert(compTable != null && compTable.Visible, $"Section {secIdx} missing TrainModeWhatIfComparisonTable");
                            ctx.Assert(rangeStrip != null && rangeStrip.Visible, $"Section {secIdx} missing TrainModeOutcomeRangeStrip");
                            ctx.Assert(trialTable != null && trialTable.Visible, $"Section {secIdx} missing TrainModeTrialHistoryTable");

                            Node? secRows = LiveVerifyContext.FindControlByName(trialTable, "TrialRows");
                            ctx.Assert(secRows != null && secRows.GetChildCount() == 1,
                                $"Section {secIdx} expected exactly 1 isolated row (no cross-target mixing), got {secRows?.GetChildCount() ?? -1}");

                            List<string> labels = CollectVisibleLabelTexts(compTable);
                            labels.AddRange(CollectVisibleLabelTexts(rangeStrip));
                            labels.AddRange(CollectVisibleLabelTexts(trialTable));
                            ctx.Assert(labels.Any(t => string.Equals(t, "1x", StringComparison.Ordinal)),
                                $"Section {secIdx} comparison table missing '1x' trial count (saw: {string.Join(" | ", labels)})");
                            foreach (string? forbidden in new[] { whatIfAltSeed, whatIfAltSeed2 })
                            {
                                if (!string.IsNullOrEmpty(forbidden))
                                {
                                    ctx.Assert(labels.All(t => !t.Contains(forbidden, StringComparison.Ordinal)),
                                        $"Section {secIdx} leaked raw alt seed '{forbidden}'");
                                }
                            }
                        }

                        Control? scopeBar = LiveVerifyContext.FindControlByName(panel, "TrainModeMatchScopeBar");
                        ctx.Assert(scopeBar != null && scopeBar.Visible, "NWhatIfPanel missing visible TrainModeMatchScopeBar");
                        Button? exactBtn = LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeScopeExact");
                        ctx.ClickButton(exactBtn, "TrainModeScopeExact (WhatIf)");
                        await LiveVerifyContext.AwaitFrames(panel, 2);

                        sectionsBox = LiveVerifyContext.FindControlByName(panel, "TrainModeWhatIfTargetSections");
                        ctx.Assert(sectionsBox != null && sectionsBox.GetChildCount() == 2,
                            $"Exact scope should keep 2 per-target sections, got {sectionsBox?.GetChildCount() ?? -1}");
                        Control? sec0Scoped = LiveVerifyContext.FindControlByName(panel, "TrainModeTargetSection_0");
                        Control? tbl0Scoped = LiveVerifyContext.FindControlByName(sec0Scoped, "TrainModeTrialHistoryTable");
                        List<string> scopedTexts = CollectVisibleHeaderAndLabelTexts(tbl0Scoped);
                        ctx.Assert(scopedTexts.Any(t => t.StartsWith("Src", StringComparison.Ordinal)) &&
                                   scopedTexts.Any(t => string.Equals(t, "Sim", StringComparison.Ordinal)),
                            $"WhatIf Exact scope should display 'Src' header and 'Sim' badge (saw: {string.Join(" | ", scopedTexts)})");

                        ctx.SaveDebugScreenshot(panel, "whatif_multi_target");
                    }

                    Button? closeBtn = LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeWhatIfClose");
                    ctx.ClickButton(closeBtn, "TrainModeWhatIfClose");
                    await LiveVerifyContext.AwaitFrames(realNRun!, 4);
                }
            }
        }

        if (GodotObject.IsInstanceValid(rewardScreen))
            NOverlayStack.Instance?.Remove(rewardScreen!);
        await LiveVerifyContext.AwaitFrames(mapScreen, 3);
        ctx.AssertGameStateUnchanged(rm, baselineJson, "What-If CardReward UI simulation");

        // Part B: Verify real RelicCmd.Obtain (Strawberry +7 Max HP) executes inside sandbox without leaking to real run
        Type scenarioType = trainModeAsm.GetType("TrainMode.Sandbox.SandboxScenario")!;
        Type roomKindEnum = trainModeAsm.GetType("TrainMode.Sandbox.SandboxRoomKind")!;
        Type mutKindEnum = trainModeAsm.GetType("TrainMode.Sandbox.HypotheticalMutationKind")!;
        Type mutType = trainModeAsm.GetType("TrainMode.Sandbox.HypotheticalMutation")!;
        Type runnerType = trainModeAsm.GetType("TrainMode.Sandbox.DetachedSandboxRunner")!;
        MethodInfo runSandboxAsync = runnerType.GetMethod("RunAsync", AllStatic)!;

        RelicModel strawberry = ModelDb.AllRelics.First(r => string.Equals(r.Id.Entry, "STRAWBERRY", StringComparison.Ordinal)).CanonicalInstance;
        object relicMut = Activator.CreateInstance(
            mutType,
            new object?[] { Enum.Parse(mutKindEnum, "ObtainRelic"), "Strawberry", null, false, -1, strawberry, null, 0 })!;
        Array mutArray = Array.CreateInstance(mutType, 1);
        mutArray.SetValue(relicMut, 0);

        EncounterModel firstWeak = state.Act.CanonicalInstance.AllWeakEncounters.First().CanonicalInstance;
        object scenario = Activator.CreateInstance(scenarioType)!;
        scenarioType.GetProperty("RoomKind")!.SetValue(scenario, Enum.Parse(roomKindEnum, "Combat"));
        scenarioType.GetProperty("CanonicalEncounter")!.SetValue(scenario, firstWeak);
        scenarioType.GetProperty("AltSeed")!.SetValue(scenario, "LIVERELIC1");
        scenarioType.GetProperty("CandidateLabel")!.SetValue(scenario, "+Strawberry");
        scenarioType.GetProperty("TargetName")!.SetValue(scenario, "Relic Cmd Test");
        scenarioType.GetProperty("Mutations")!.SetValue(scenario, mutArray);

        var runTask = (Task)runSandboxAsync.Invoke(null, new[] { scenario })!;
        bool enteredRelicCombat = await ctx.WaitUntilAsync(
            () => isSandbox() && CombatManager.Instance.IsInProgress,
            12000,
            "Strawberry sandbox combat to begin");

        if (enteredRelicCombat)
        {
            RunState? sbState = rm.DebugOnlyGetState();
            Player? sbMe = sbState != null ? LocalContext.GetMe(sbState) : null;
            ctx.Assert(sbMe != null && sbMe.Creature.MaxHp == baselineMaxHp + 7,
                $"Strawberry RelicCmd.Obtain expected sandbox MaxHp={baselineMaxHp + 7}, got {sbMe?.Creature.MaxHp}");

            Button? endBtn = LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton");
            ctx.ClickButton(endBtn, "TrainModeEndSandboxButton (Strawberry)");
        }

        await ctx.WaitUntilAsync(() => runTask.IsCompleted, 10000, "Strawberry sandbox task to complete");
        if (runTask.IsCompleted)
            await runTask;

        ctx.Assert(me.Creature.MaxHp == baselineMaxHp, $"Real player MaxHp mutated after Strawberry sandbox ({me.Creature.MaxHp} != {baselineMaxHp})");
        ctx.AssertGameStateUnchanged(rm, baselineJson, "Strawberry RelicCmd What-If sandbox");

        Control? postSandboxPredictor = mapScreen.GetNodeOrNull<Control>("TrainModeMapPredictorPanel");
        ctx.Assert(postSandboxPredictor != null && GodotObject.IsInstanceValid(postSandboxPredictor),
            "TrainModeMapPredictorPanel was freed or missing on real NMapScreen after sandbox exit");
    }

    private static async Task VerifyStagingUiFlowAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        RunState state,
        NMapScreen mapScreen,
        Func<bool> isSandbox,
        string baselineJson,
        Type recorderType,
        string tempStoreDir)
    {
        ctx.LogInfo("TrainingMode 4/4: Real Staging IOverlayScreen -> Practice Fight -> End Test -> Enter Real");
        EncounterModel firstWeak = state.Act.CanonicalInstance.AllWeakEncounters.First().CanonicalInstance;
        EncounterModel mutWeak = firstWeak.ToMutable();
        var combatRoom = new CombatRoom(mutWeak, state);

        Task enterTask = rm.EnterRoom(combatRoom);
        Control? stagingScreen = null;
        bool staged = await ctx.WaitUntilAsync(() =>
        {
            IOverlayScreen? top = NOverlayStack.Instance?.Peek();
            if (top is Control c && c.Name == "TrainModeStagingScreen")
            {
                stagingScreen = c;
                return true;
            }
            return false;
        }, 10000, "NStagingScreen to open on NOverlayStack");

        if (!staged || stagingScreen == null)
            return;

        await LiveVerifyContext.AwaitFrames(stagingScreen, 2);
        ctx.AssertActiveScreen(s => s == (IScreenContext)stagingScreen, "NStagingScreen overlay");
        ctx.Assert(!mutWeak.HaveMonstersBeenGenerated, "Monsters generated BEFORE clicking Enter Real!");
        ctx.AssertGameStateUnchanged(rm, baselineJson, "Parked on NStagingScreen");
        Control? stagingHeader = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeStagingHeader");
        ctx.Assert(stagingHeader != null && stagingHeader.GetGlobalRect().Position.Y >= 150f,
            $"TrainModeStagingHeader Y={stagingHeader?.GetGlobalRect().Position.Y ?? -1f:F1} overlaps top-left relic bar");
        ctx.SaveDebugScreenshot(stagingScreen, "staging_screen");
        ctx.LogInfo("4/4: Staging screen opened & validated");

        // Click Practice Fight button on NStagingScreen -> unoccluded sandbox -> click End Test & Return
        Button? practiceBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingPracticeBtn");
        ctx.ClickButton(practiceBtn, "TrainModeStagingPracticeBtn");

        bool practiceStarted = await ctx.WaitUntilAsync(
            () => isSandbox() && CombatManager.Instance.IsInProgress,
            12000,
            "Staging practice alt-seed combat to begin");

        string? stagingAltSeed = null;
        if (practiceStarted)
        {
            ctx.LogInfo("4/4: Practice combat started");
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
            Vector2 vpSize = NRun.Instance!.GetViewportRect().Size;
            Vector2 vpCenter = vpSize * 0.5f;
            ctx.AssertNotOccludedAt(vpCenter, NRun.Instance!, "Staging practice combat");
            ctx.SaveDebugScreenshot(NRun.Instance!, "staging_practice_combat");

            RunState? sbState = rm.DebugOnlyGetState();
            stagingAltSeed = sbState?.Rng.StringSeed;
            ctx.Assert(sbState != null && sbState.Rng.StringSeed != state.Rng.StringSeed,
                $"Staging practice seed matched real seed ({sbState?.Rng.StringSeed})");

            VerifySandboxBanner(
                ctx,
                NRun.Instance!.GlobalUi,
                vpSize,
                expectedExactText: "Training: alt seed",
                expectedPrefix: null,
                forbiddenSeed: stagingAltSeed,
                contextLabel: "Staging practice");

            Button? endBtn = LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton");
            ctx.LogInfo("4/4: Practice combat unoccluded, clicking End Test & Return");
            ctx.ClickButton(endBtn, "TrainModeEndSandboxButton (Staging)");
        }

        bool restoredStaging = await ctx.WaitUntilAsync(
            () => !isSandbox() && GodotObject.IsInstanceValid(stagingScreen) && NOverlayStack.Instance?.Peek() == (IOverlayScreen)stagingScreen && stagingScreen.Visible,
            10000,
            "Staging screen to restore cleanly after practice fight");

        if (restoredStaging)
        {
            await LiveVerifyContext.AwaitFrames(stagingScreen, 2);
            ctx.Assert(!mutWeak.HaveMonstersBeenGenerated, "Monsters generated during alt-seed staging practice!");
            ctx.AssertGameStateUnchanged(rm, baselineJson, "Staging returned after alt-seed practice");

            Control? scopeBar = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeMatchScopeBar");
            ctx.Assert(scopeBar != null && scopeBar.Visible, "NStagingScreen missing visible TrainModeMatchScopeBar");

            Control? rangeStrip = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeOutcomeRangeStrip");
            Control? trialTable = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeTrialHistoryTable");
            ctx.Assert(rangeStrip != null && rangeStrip.Visible, "NStagingScreen missing visible TrainModeOutcomeRangeStrip after trial");
            ctx.Assert(trialTable != null && trialTable.Visible, "NStagingScreen missing visible TrainModeTrialHistoryTable after trial");
            if (rangeStrip != null)
            {
                List<string> stripLabels = CollectVisibleLabelTexts(rangeStrip);
                ctx.Assert(stripLabels.Any(t => t.StartsWith("Turns:", StringComparison.Ordinal)) &&
                           stripLabels.Any(t => t.StartsWith("Pot:", StringComparison.Ordinal)),
                    $"TrainModeOutcomeRangeStrip KPI labels missing/clipped (saw: {string.Join(" | ", stripLabels)})");
            }

            if (trialTable != null)
            {
                List<string> headerAndBtnTexts = CollectVisibleHeaderAndLabelTexts(trialTable);
                foreach (string col in new[] { "#", "Result", "HP Lost", "End HP", "Turns", "Potions", "Changes" })
                {
                    ctx.Assert(headerAndBtnTexts.Any(t => t.StartsWith(col, StringComparison.Ordinal)),
                        $"Staging trial datatable missing header '{col}' (saw: {string.Join(" | ", headerAndBtnTexts)})");
                }
                Node? rowsNode = LiveVerifyContext.FindControlByName(trialTable, "TrialRows");
                ctx.Assert(rowsNode != null && rowsNode.GetChildCount() == 1,
                    $"Staging TrialRows expected 1 row, got {rowsNode?.GetChildCount() ?? -1}");
                if (!string.IsNullOrEmpty(stagingAltSeed))
                {
                    ctx.Assert(headerAndBtnTexts.All(t => !t.Contains(stagingAltSeed, StringComparison.Ordinal)),
                        $"Staging trial datatable leaked raw alt seed '{stagingAltSeed}'");
                }

                // Exact State scope must deduplicate TrialId with persisted store (1 row, with Src='Sim')
                Button? exactBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeScopeExact");
                ctx.ClickButton(exactBtn, "TrainModeScopeExact (Staging)");
                await LiveVerifyContext.AwaitFrames(stagingScreen, 2);
                Node? exactRows = LiveVerifyContext.FindControlByName(trialTable, "TrialRows");
                ctx.Assert(exactRows != null && exactRows.GetChildCount() == 1,
                    $"Staging Exact scope TrialId dedup expected 1 row, got {exactRows?.GetChildCount() ?? -1}");
                List<string> exactTexts = CollectVisibleHeaderAndLabelTexts(trialTable);
                ctx.Assert(exactTexts.Any(t => t.StartsWith("Src", StringComparison.Ordinal)) &&
                           exactTexts.Any(t => string.Equals(t, "Sim", StringComparison.Ordinal)),
                    $"Staging Exact scope should display 'Src' header and 'Sim' badge (saw: {string.Join(" | ", exactTexts)})");
                Button? sessionBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeScopeSession");
                ctx.ClickButton(sessionBtn, "TrainModeScopeSession (Staging)");
                await LiveVerifyContext.AwaitFrames(stagingScreen, 1);
            }

            string trialsJsonlPath = Path.Combine(tempStoreDir, "trials.jsonl");
            ctx.Assert(File.Exists(trialsJsonlPath), $"Expected persisted trials.jsonl at '{trialsJsonlPath}'");
            if (File.Exists(trialsJsonlPath))
            {
                string trialsContent = File.ReadAllText(trialsJsonlPath);
                ctx.Assert(trialsContent.Contains("StagingPractice", StringComparison.Ordinal),
                    "trials.jsonl missing StagingPractice record");
                ctx.Assert(trialsContent.Contains("\"isReal\":false", StringComparison.Ordinal),
                    "trials.jsonl missing isReal:false provenance flag");
                ctx.Assert(trialsContent.Contains("WhatIfSim", StringComparison.Ordinal),
                    "trials.jsonl missing WhatIfSim record");
            }
            ctx.SaveDebugScreenshot(stagingScreen, "staging_after_trial");

            Button? enterRealBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingEnterRealBtn");
            ctx.LogInfo("4/4: Restored to NStagingScreen, clicking Enter Real");
            ctx.ClickButton(enterRealBtn, "TrainModeStagingEnterRealBtn");
        }

        await ctx.WaitUntilAsync(() => enterTask.IsCompleted, 12000, "EnterRoom to complete after confirming Enter Real");
        if (enterTask.IsCompleted)
        {
            await enterTask;
            ctx.Assert(mutWeak.HaveMonstersBeenGenerated, "Monsters were not generated after clicking Enter Real");
            string statesJsonlPath = Path.Combine(tempStoreDir, "states.jsonl");
            ctx.Assert(File.Exists(statesJsonlPath) && File.ReadAllLines(statesJsonlPath).Any(l => !string.IsNullOrWhiteSpace(l)),
                $"Expected non-empty states.jsonl after CombatSetUp at '{statesJsonlPath}'");
            object storeObj = recorderType.GetProperty("Store", AllStatic)!.GetValue(null)!;
            int stateCount = (int)storeObj.GetType().GetProperty("StateCount")!.GetValue(storeObj)!;
            ctx.Assert(stateCount >= 1, $"Expected RunStateRecorder.Store.StateCount >= 1 after Enter Real, got {stateCount}");
            ctx.LogInfo("4/4: Enter Real completed, monsters generated, and CombatSetUp state recorded");
        }
    }

    private static void VerifySandboxBanner(
        LiveVerifyContext ctx,
        MegaCrit.Sts2.Core.Nodes.CommonUi.NGlobalUi? globalUi,
        Vector2 vpSize,
        string? expectedExactText,
        string? expectedPrefix,
        string? forbiddenSeed,
        string contextLabel)
    {
        Control? banner = LiveVerifyContext.FindControlByName(globalUi, "TrainModeSandboxBanner");
        if (!ctx.Assert(banner != null && banner.Visible, $"{contextLabel}: TrainModeSandboxBanner missing or hidden"))
            return;

        Rect2 br = banner!.GetGlobalRect();
        if (globalUi?.TopBar != null && GodotObject.IsInstanceValid(globalUi.TopBar))
        {
            float stripBottomY = 0f;
            foreach (Control? part in new Control?[] { globalUi.TopBar.LeftContainer, globalUi.TopBar.RightContainer })
            {
                if (part == null || !GodotObject.IsInstanceValid(part))
                    continue;
                Rect2 pr = part.GetGlobalRect();
                if (pr.Size.Y > 4f && pr.End.Y < vpSize.Y * 0.4f)
                    stripBottomY = Math.Max(stripBottomY, pr.End.Y);
            }
            ctx.Assert(stripBottomY > 10f && br.Position.Y >= stripBottomY - 1f,
                $"{contextLabel}: Banner Y={br.Position.Y:F1} overlaps TopBar strip End.Y={stripBottomY:F1}");
        }
        ctx.Assert(br.End.X <= vpSize.X - 180f,
            $"{contextLabel}: Banner End.X={br.End.X:F1} intrudes on upper-right DebugInfo area (vpX={vpSize.X:F1})");

        Label? lbl = LiveVerifyContext.FindControlByName(banner, "TrainModeSandboxBannerLabel") as Label;
        ctx.Assert(lbl != null, $"{contextLabel}: TrainModeSandboxBannerLabel missing");
        if (lbl != null)
        {
            if (expectedExactText != null)
                ctx.Assert(string.Equals(lbl.Text, expectedExactText, StringComparison.Ordinal),
                    $"{contextLabel}: Banner expected '{expectedExactText}', got '{lbl.Text}'");
            if (expectedPrefix != null)
                ctx.Assert(lbl.Text.StartsWith(expectedPrefix, StringComparison.Ordinal),
                    $"{contextLabel}: Banner expected prefix '{expectedPrefix}', got '{lbl.Text}'");
            if (!string.IsNullOrEmpty(forbiddenSeed))
                ctx.Assert(!lbl.Text.Contains(forbiddenSeed, StringComparison.Ordinal),
                    $"{contextLabel}: Banner leaked raw alt seed '{forbiddenSeed}' in '{lbl.Text}'");
        }

        Button? endBtn = LiveVerifyContext.FindVisibleButtonByName(globalUi, "TrainModeEndSandboxButton");
        ctx.Assert(endBtn != null && string.Equals(endBtn.Text, "End Test", StringComparison.Ordinal),
            $"{contextLabel}: End button expected 'End Test', got '{endBtn?.Text}'");
    }

    private static List<string> CollectVisibleLabelTexts(Node? root)
    {
        var list = new List<string>();
        if (root == null || !GodotObject.IsInstanceValid(root))
            return list;
        void Walk(Node n)
        {
            if (n is Control c && !c.Visible) return;
            if (n is Label l && !string.IsNullOrWhiteSpace(l.Text))
                list.Add(l.Text);
            foreach (Node ch in n.GetChildren())
                Walk(ch);
        }
        Walk(root);
        return list;
    }

    private static List<string> CollectVisibleHeaderAndLabelTexts(Node? root)
    {
        var list = new List<string>();
        if (root == null || !GodotObject.IsInstanceValid(root))
            return list;
        void Walk(Node n)
        {
            if (n is Control c && !c.Visible) return;
            if (n is Label l && !string.IsNullOrWhiteSpace(l.Text))
                list.Add(l.Text);
            else if (n is Button b && !string.IsNullOrWhiteSpace(b.Text))
                list.Add(b.Text);
            foreach (Node ch in n.GetChildren())
                Walk(ch);
        }
        Walk(root);
        return list;
    }
}

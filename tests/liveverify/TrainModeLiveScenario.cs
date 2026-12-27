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
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Pooling;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Vfx.Cards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;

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
        Type invalidRegType = trainModeAsm.GetType("TrainMode.Refight.InvalidatedRunRegistry")
            ?? throw new MissingMemberException("TrainMode.Refight.InvalidatedRunRegistry");
        MethodInfo setInvalidDirMethod = invalidRegType.GetMethod("SetStoreDirectoryForTesting", AllStatic)
            ?? throw new MissingMemberException("InvalidatedRunRegistry.SetStoreDirectoryForTesting");
        setInvalidDirMethod.Invoke(null, new object?[] { tempStoreDir });
        try
        {
            // Exhaustive in-run guide sweep (every Event, Ancient incl. Tezcatara, & Encounter while IsInProgress == true)
            VerifyGuideResolverExhaustive(ctx, state, trainModeAsm);

            // 1b. Event room What-If host (exercises EventSynchronizer.Events on active Floor 1 Neow NEventRoom)
            NEventRoom? eventRoom = NRun.Instance?.EventRoom;
            if (ctx.Assert(eventRoom != null && GodotObject.IsInstanceValid(eventRoom), "NRun.Instance.EventRoom missing on Floor 1 Neow room"))
            {
                Type whatIfHostType = trainModeAsm.GetType("TrainMode.WhatIf.WhatIfHost")
                    ?? throw new MissingMemberException("TrainMode.WhatIf.WhatIfHost");
                MethodInfo buildForEvent = whatIfHostType.GetMethod("BuildForEventRoom", AllStatic)
                    ?? throw new MissingMemberException("WhatIfHost.BuildForEventRoom");
                object? eventSession = buildForEvent.Invoke(null, new object?[] { eventRoom });
                string? evTitle = eventSession?.GetType().GetProperty("ScreenTitle", AllInst)?.GetValue(eventSession) as string;
                ctx.Assert(eventSession != null && !string.IsNullOrEmpty(evTitle) && evTitle.EndsWith("current deck only", StringComparison.Ordinal),
                    $"WhatIfHost.BuildForEventRoom returned invalid session title '{evTitle ?? "null"}'");
            }

            // 2. Map Hover Predictor UI + Distribution check
            await VerifyMapPredictorUiAsync(ctx, rm, state, mapScreen, trainModeAsm, baselineJson);

            // 3. What-If UI Overlay + Multi-Target + Occlusion + Strawberry RelicCmd check
            await VerifyWhatIfUiAndRelicCmdAsync(
                ctx, rm, state, me, mapScreen, trainModeAsm,
                IsSandbox, baselineDeckCount, baselineMaxHp, baselineJson);

            await TrainChoiceParityChecks.RunAsync(ctx, rm, state, trainModeAsm, IsSandbox);
            await TrainSpecialFightsChecks.RunAsync(ctx, rm, state, trainModeAsm, IsSandbox);

            // 4. Staging UI -> Practice Fight -> Occlusion -> End Test -> Enter Real
            await VerifyStagingUiFlowAsync(
                ctx, rm, state, mapScreen, IsSandbox, baselineJson, recorderType, tempStoreDir);

            // 4b. Direct Shop & Rest Site entry (no intermediate staging) + UR Simulate button placement
            await VerifyDirectUtilityRoomEntryAsync(ctx, rm, state, trainModeAsm);

            // 5. Continue (NTransition.FadeOut -> Staging -> Enter Real -> NTransition.FadeIn) & RoomFadeOut unoccluded checks
            await VerifyContinueTransitionUnoccludedAsync(ctx, rm, state, trainModeAsm);
            await TrainStatsModeChecks.RunAsync(ctx, rm, trainModeAsm, IsSandbox);
            await TrainSimulatorChecks.VerifyGameOverAsync(ctx);
            NOverlayStack.Instance?.Clear();
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 2);
            await TrainStatsModeChecks.RunAsync(ctx, rm, trainModeAsm, IsSandbox, hard: true);

            // 6. ReturnToMainMenu while inside active sandbox (must run last since it exits the ephemeral run)
            await VerifyReturnToMainMenuFromSandboxAsync(ctx, rm, rm.DebugOnlyGetState()!, IsSandbox);
            TrainSpecialFightsChecks.AssertCleared(ctx, trainModeAsm, "Main menu abort");
        }
        finally
        {
            setOverrideDirMethod.Invoke(null, new object?[] { null });
            if (Directory.Exists(tempStoreDir))
                Directory.Delete(tempStoreDir, recursive: true);
        }

        ctx.LogInfo("TrainingMode checks passed");
    }

    private static void VerifyGuideResolverExhaustive(
        LiveVerifyContext ctx,
        RunState state,
        Assembly trainModeAsm)
    {
        Type guideResolverType = trainModeAsm.GetType("TrainMode.Guides.GuideResolver")
            ?? throw new MissingMemberException("TrainMode.Guides.GuideResolver");
        MethodInfo buildEvent = guideResolverType.GetMethod("BuildEventGuide", AllStatic)
            ?? throw new MissingMemberException("GuideResolver.BuildEventGuide");
        MethodInfo buildCombat = guideResolverType.GetMethod("BuildCombatGuide", AllStatic)
            ?? throw new MissingMemberException("GuideResolver.BuildCombatGuide");

        int eventCount = 0;
        bool sawTezcatara = false;
        bool sawWuppy = false;
        foreach (EventModel ev in ModelDb.AllEvents.Concat(ModelDb.AllAncients).GroupBy(e => e.Id.Entry).Select(g => g.First()))
        {
            object? guide = buildEvent.Invoke(null, new object?[] { ev.CanonicalInstance, state });
            string? text = guide?.GetType().GetMethod("FormatRichSummary", AllInst)?.Invoke(guide, null) as string;
            ctx.Assert(!string.IsNullOrWhiteSpace(text), $"BuildEventGuide returned empty summary for {ev.Id.Entry}");
            eventCount++;
            if (string.Equals(ev.Id.Entry, "TEZCATARA", StringComparison.Ordinal))
                sawTezcatara = true;
            if (string.Equals(ev.Id.Entry, "WUPPY_IN_TROUBLE", StringComparison.Ordinal))
                sawWuppy = true;
        }
        ctx.Assert(sawTezcatara, "Exhaustive guide sweep missed TEZCATARA");
        ctx.Assert(sawWuppy, "Exhaustive guide sweep missed WUPPY_IN_TROUBLE");

        int encounterCount = 0;
        foreach (EncounterModel enc in ModelDb.AllEncounters)
        {
            object? guide = buildCombat.Invoke(null, new object?[] { enc.CanonicalInstance, state, 1m });
            string? text = guide?.GetType().GetMethod("FormatRichSummary", AllInst)?.Invoke(guide, null) as string;
            ctx.Assert(!string.IsNullOrWhiteSpace(text), $"BuildCombatGuide returned empty summary for {enc.Id.Entry}");
            encounterCount++;
        }

        ctx.LogInfo($"TrainingMode: Verified guides cleanly across {eventCount} events/ancients and {encounterCount} encounters while RunManager.IsInProgress=true");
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

        Type predictorType = trainModeAsm.GetType("TrainMode.MapPredictor.MapNodePredictor")!;
        MethodInfo predictMethod = predictorType.GetMethod("Predict", AllStatic)!;
        var targets = new Dictionary<MapPointType, NMapPoint>();
        foreach (NMapPoint point in dict.Values.Where(GodotObject.IsInstanceValid))
        {
            if (point.Point.PointType is not (MapPointType.Monster or MapPointType.Elite or MapPointType.Unknown))
                continue;
            object prediction = predictMethod.Invoke(null, new object[] { state, point.Point })!;
            object? Get(string key) => prediction.GetType().GetProperty(key, AllInst)!.GetValue(prediction);
            bool visited = state.VisitedMapCoords.Contains(point.Point.coord);
            ctx.Assert(Equals(Get("Coord"), point.Point.coord) && (bool)Get("IsVisited")! == visited,
                "Predictor treated a different column on this floor as visited");
            if (visited) continue;
            if (!(bool)Get("ReachableFromCurrent")!)
            {
                ctx.Assert(Get("UnknownRoomOdds") == null &&
                    !((IEnumerable)Get("MonsterDistribution")!).Cast<object>().Any() &&
                    !((IEnumerable)Get("EliteDistribution")!).Cast<object>().Any(),
                    "An unreachable room received encounter predictions");
                continue;
            }
            targets.TryAdd(point.Point.PointType, point);
        }
        ctx.Assert(targets.Count != 0, "Map test found no eligible rooms");
        Control? panel = mapScreen.GetNodeOrNull<Control>("TrainModeMapPredictorPanel");
        if (ctx.Assert(panel != null, "TrainModeMapPredictorPanel missing on NMapScreen"))
        {
            ctx.Assert(panel!.MouseFilter == Control.MouseFilterEnum.Ignore,
                $"Predictor panel MouseFilter expected Ignore, got {panel.MouseFilter}");

            Vector2 vpSize = mapScreen.GetViewportRect().Size;

            foreach (NMapPoint pt in targets.Values)
            {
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
                    if (pt.Point.PointType == MapPointType.Monster)
                        ctx.SaveDebugScreenshot(mapScreen, "map_predictor");
                }

                object pred = predictMethod.Invoke(null, new object[] { state, pt.Point })!;
                ValidatePredictionDistribution(ctx, pt.Point.PointType, pred);

                pt.EmitSignal(Control.SignalName.MouseExited);
                await LiveVerifyContext.AwaitFrames(mapScreen, 2);
                ctx.Assert(!panel.Visible, $"Predictor panel remained visible after MouseExited ({pt.Point.PointType})");
            }
        }

        await TrainSimulatorChecks.VerifyMapAsync(ctx, mapScreen);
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
        var offers = ModelDb.AllCards.Where(c => c.CanonicalInstance.Rarity == CardRarity.Common)
            .Take(3).Select(c => c.CanonicalInstance.ToMutable()).ToArray();
        foreach (var card in offers) card.Owner = me;
        NCardRewardSelectionScreen? rewardScreen = NCardRewardSelectionScreen.ShowScreen(
            offers.Select(card => new CardCreationResult(card)).ToArray(),
            Array.Empty<CardRewardAlternative>());

        if (!ctx.Assert(rewardScreen != null, "NCardRewardSelectionScreen.ShowScreen returned null"))
            return;

        await LiveVerifyContext.AwaitFrames(rewardScreen!, 3);
        // Vanilla marks the offered card as seen when its NCard appears.
        // Include that discovery in the baseline before opening the simulator.
        baselineJson = LiveVerifyContext.SnapshotGameStateJson(rm);
        NRun? realNRun = NRun.Instance;
        Button? whatIfBtn = LiveVerifyContext.FindVisibleButtonByName(realNRun?.GlobalUi, "TrainModeWhatIfButton");
        if (ctx.Assert(whatIfBtn != null, "WhatIfHost did not display TrainModeWhatIfButton on NCardRewardSelectionScreen"))
        {
            VerifyWhatIfButtonPlacement(ctx, realNRun!.GlobalUi, realNRun.GetViewportRect().Size,
                "Compare Choices by simulating fights", "Card Reward");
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
                var verifyReturnedCards = TrainSimulatorChecks.VerifyReward(ctx, panel, offers);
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

                    await PlayFastCombatEntryChecks.VerifyEnemyHpVisibleQuicklyAsync(ctx);

                    // Exercise PlayFast DoTurnEndCards WaitRule + turn-end card stagger with two Burn cards in hand
                    bool turnReady = await ctx.WaitUntilAsync(
                        () => NCombatRoom.Instance?.Ui?.EndTurnButton?.IsEnabled == true,
                        8000,
                        "Sandbox combat player turn ready before DoTurnEndCards Burn check");
                    if (turnReady && sbMe?.Creature.CombatState != null)
                    {
                        CardModel burn1 = sbMe.Creature.CombatState.CreateCard(ModelDb.Card<Burn>(), sbMe);
                        CardModel burn2 = sbMe.Creature.CombatState.CreateCard(ModelDb.Card<Burn>(), sbMe);
                        await CardPileCmd.AddGeneratedCardToCombat(burn1, PileType.Hand, sbMe);
                        await CardPileCmd.AddGeneratedCardToCombat(burn2, PileType.Hand, sbMe);
                        PlayerCmd.EndTurn(sbMe, canBackOut: false);

                        bool reachedRound2 = await ctx.WaitUntilAsync(
                            () => CombatManager.Instance.IsInProgress
                                && !CombatManager.Instance.IsEnemyTurnStarted
                                && (sbMe.Creature.CombatState?.RoundNumber ?? 0) >= 2
                                && NCombatRoom.Instance?.Ui?.EndTurnButton?.IsEnabled == true,
                            8000,
                            "DoTurnEndCards Burn end-turn to advance to Round 2");
                        if (reachedRound2)
                        {
                            IReadOnlyList<CardModel> round2Hand = PileType.Hand.GetPile(sbMe).Cards;
                            ctx.Assert(!round2Hand.Contains(burn1) && !round2Hand.Contains(burn2),
                                "Burn cards stayed in hand after DoTurnEndCards end-turn");
                        }

                        Assembly? playFastAsm = AppDomain.CurrentDomain
                            .GetAssemblies()
                            .FirstOrDefault(a => string.Equals(a.GetName().Name, "playfast", StringComparison.OrdinalIgnoreCase));
                        if (playFastAsm != null)
                        {
                            bool pfEnabled = (bool)(playFastAsm.GetType("PlayFast.ModRuntime")?.GetProperty("Enabled", AllStatic)?.GetValue(null) ?? false);
                            ctx.Assert(pfEnabled, "PlayFast.ModRuntime.Enabled became false after DoTurnEndCards");
                        }
                    }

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

                    var rows = TrainSimulatorChecks.OpenTargets(ctx, panel);
                    ctx.ClickButton(rows.First(b => b.Text.StartsWith("Act Boss: ", StringComparison.Ordinal)), "Act Boss");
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
                            ctx.Assert(labels.Contains("Wins / finished") && labels.Contains("Stopped") &&
                                labels.Any(t => t.Contains("1 stopped", StringComparison.Ordinal)) &&
                                !labels.Any(t => t.Contains(" / 1", StringComparison.Ordinal)),
                                $"Section {secIdx} counted a stopped fight as a completed sample ({string.Join(" | ", labels)})");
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
                                   scopedTexts.Any(t => string.Equals(t, "Practice", StringComparison.Ordinal)),
                            $"WhatIf Exact scope should display 'Src' header and 'Practice' badge (saw: {string.Join(" | ", scopedTexts)})");

                        await TrainSimulatorChecks.VerifyResultsJumpAsync(ctx, panel);
                        ctx.SaveDebugScreenshot(panel, "whatif_multi_target");
                    }

                    Button? closeBtn = LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeWhatIfClose");
                    ctx.ClickButton(closeBtn, "TrainModeWhatIfClose");
                    verifyReturnedCards();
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

        scenarioType.GetProperty("EnemyHpMultiplier")!.SetValue(scenario, 3m);
        await TrainModeIsolationChecks.VerifyAsync(ctx, trainModeAsm, scenario);
        scenarioType.GetProperty("EnemyHpMultiplier")!.SetValue(scenario, 1m);
        var runTask = (Task)runSandboxAsync.Invoke(null, new[] { scenario })!;
        bool enteredRelicCombat = await ctx.WaitUntilAsync(
            () => isSandbox() && CombatManager.Instance.IsInProgress,
            12000,
            "Strawberry sandbox combat to begin");

        PrefsSave vfxPrefs = SaveManager.Instance.PrefsSave;
        FastModeType prevFastMode = vfxPrefs.FastMode;
        if (vfxPrefs.FastMode == FastModeType.Instant)
            vfxPrefs.FastMode = FastModeType.Fast;

        try
        {
            if (enteredRelicCombat)
            {
                RunState? sbState = rm.DebugOnlyGetState();
                Player? sbMe = sbState != null ? LocalContext.GetMe(sbState) : null;
                ctx.Assert(sbState != null && !ReferenceEquals(sbState.Map, state.Map) &&
                    !ReferenceEquals(sbState.Map.StartingMapPoint, state.Map.StartingMapPoint),
                    "Practice retained a reference to the live map");
                var oddsRng = AccessTools.Field(typeof(MegaCrit.Sts2.Core.Odds.AbstractOdds), "_rng");
                ctx.Assert(sbState?.Rng.StringSeed == "LIVERELIC1" && sbMe != null &&
                    ReferenceEquals(oddsRng.GetValue(sbState.Odds.UnknownMapPoint), sbState.Rng.UnknownMapPoint) &&
                    ReferenceEquals(oddsRng.GetValue(sbMe.PlayerOdds.PotionReward), sbMe.PlayerRng.Rewards),
                    "Practice odds did not bind to the practice RNG streams");
                ctx.Assert(sbMe != null && sbMe.Creature.MaxHp == baselineMaxHp + 7,
                    $"Strawberry RelicCmd.Obtain expected sandbox MaxHp={baselineMaxHp + 7}, got {sbMe?.Creature.MaxHp}");

                // Spawn active NCardExhaustVfx (2s DelayedFree) and NCardExhaustQuickVfx (0.4s anticipation + _ExitTree)
                // inside sandbox combat to verify teardown neutralizes both without double-freeing or stealing pooled NCards.
                CardModel? sampleCard = sbMe != null
                    ? PileType.Draw.GetPile(sbMe).Cards.FirstOrDefault() ?? PileType.Hand.GetPile(sbMe).Cards.FirstOrDefault()
                    : null;
                NCombatRoom? combatRoomUi = NCombatRoom.Instance;
                if (sampleCard != null && combatRoomUi != null)
                {
                    NCard? exhaustCard = NCard.Create(sampleCard);
                    NCard? quickCard = NCard.Create(sampleCard);
                    if (exhaustCard != null)
                    {
                        combatRoomUi.Ui.AddChildSafely(exhaustCard);
                        NCardExhaustVfx? exhaustVfx = NCardExhaustVfx.Create(exhaustCard);
                        if (exhaustVfx != null)
                        {
                            combatRoomUi.Ui.AddChildSafely(exhaustVfx);
                            _ = TaskHelper.RunSafely(exhaustVfx.PlayAnimation());
                            await Task.Delay(500);
                            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 2);
                        }
                    }
                    if (quickCard != null)
                    {
                        combatRoomUi.Ui.AddChildSafely(quickCard);
                        NCardExhaustQuickVfx? quickVfx = NCardExhaustQuickVfx.Create(quickCard);
                        if (quickVfx != null)
                        {
                            _ = TaskHelper.RunSafely(quickVfx.PlayAnimation());
                            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 2);
                        }
                    }
                }

                Button? endBtn = LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton");
                ctx.ClickButton(endBtn, "TrainModeEndSandboxButton (Strawberry)");
            }

            await ctx.WaitUntilAsync(() => runTask.IsCompleted, 10000, "Strawberry sandbox task to complete");
            if (runTask.IsCompleted)
                await runTask;

            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 2);
            var tempPoolHost = new Control { Name = "LiveVerifyPoolHost" };
            NRun.Instance!.AddChildSafely(tempPoolHost);
            var borrowedCards = new List<NCard>();
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    NCard borrowed = NodePool.Get<NCard>();
                    tempPoolHost.AddChildSafely(borrowed);
                    borrowedCards.Add(borrowed);
                }

                await Task.Delay(2300);
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);

                for (int i = 0; i < borrowedCards.Count; i++)
                {
                    NCard bc = borrowedCards[i];
                    ctx.Assert(GodotObject.IsInstanceValid(bc) && !bc.IsQueuedForDeletion() && bc.IsInsideTree(),
                        $"Pooled NCard #{i} was double-freed or stolen after sandbox Exhaust VFX teardown");
                    if (GodotObject.IsInstanceValid(bc) && GodotObject.IsInstanceValid(bc.CardVfxContainer))
                    {
                        ctx.Assert(bc.CardVfxContainer.GetChildCount() == 0,
                            $"Pooled NCard #{i} retained {bc.CardVfxContainer.GetChildCount()} VFX child(ren) in CardVfxContainer");
                    }
                }
            }
            finally
            {
                foreach (NCard bc in borrowedCards)
                {
                    if (GodotObject.IsInstanceValid(bc))
                    {
                        bc.GetParent()?.RemoveChildSafely(bc);
                        bc.QueueFreeSafely();
                    }
                }
                if (GodotObject.IsInstanceValid(tempPoolHost))
                    tempPoolHost.QueueFreeSafely();
            }
        }
        finally
        {
            vfxPrefs.FastMode = prevFastMode;
        }

        ctx.Assert(me.Creature.MaxHp == baselineMaxHp, $"Real player MaxHp mutated after Strawberry sandbox ({me.Creature.MaxHp} != {baselineMaxHp})");
        ctx.AssertGameStateUnchanged(rm, baselineJson, "Strawberry RelicCmd What-If sandbox");

        Control? postSandboxPredictor = mapScreen.GetNodeOrNull<Control>("TrainModeMapPredictorPanel");
        ctx.Assert(postSandboxPredictor != null && GodotObject.IsInstanceValid(postSandboxPredictor),
            "TrainModeMapPredictorPanel was freed or missing on real NMapScreen after sandbox exit");

        // Part C: Visual Shop Package Simulator (cards, relics, potions, removal, real assets, & multi-mutation sandbox)
        await VerifyShopPackageSimAsync(ctx, rm, state, me, trainModeAsm, isSandbox, baselineDeckCount, baselineJson);
    }

    private static async Task VerifyShopPackageSimAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        RunState state,
        Player me,
        Assembly trainModeAsm,
        Func<bool> isSandbox,
        int baselineDeckCount,
        string baselineJson)
    {
        ctx.LogInfo("TrainingMode 3c: Visual Shop Package Simulator");
        int baselineGold = me.Gold;
        int baselineRelicCount = me.Relics.Count;

        Type altSeedsType = trainModeAsm.GetType("TrainMode.Core.AltSeedSession")!;
        Type shopCardType = trainModeAsm.GetType("TrainMode.WhatIf.ShopSimCardItem")!;
        Type shopRelicType = trainModeAsm.GetType("TrainMode.WhatIf.ShopSimRelicItem")!;
        Type shopPotionType = trainModeAsm.GetType("TrainMode.WhatIf.ShopSimPotionItem")!;
        Type shopCatalogType = trainModeAsm.GetType("TrainMode.WhatIf.ShopSimCatalog")!;
        Type whatIfCandType = trainModeAsm.GetType("TrainMode.WhatIf.WhatIfCandidate")!;
        Type whatIfSessionType = trainModeAsm.GetType("TrainMode.WhatIf.WhatIfDecisionSession")!;
        Type whatIfPanelType = trainModeAsm.GetType("TrainMode.WhatIf.NWhatIfPanel")!;

        IList AddTypedList(Type elemType, IEnumerable<object> items)
        {
            IList list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elemType))!;
            foreach (object it in items) list.Add(it);
            return list;
        }

        List<CardModel> cardPool = ModelDb.AllCards
            .Where(c => c.CanonicalInstance.Portrait != null)
            .Select(c => c.CanonicalInstance.ToMutable())
            .Take(4)
            .ToList();
        foreach (CardModel c in cardPool) c.Owner = me;
        IList cardItems = AddTypedList(shopCardType, cardPool.Select((c, i) =>
            Activator.CreateInstance(shopCardType, new object?[] { $"card_{i}", c, 20 + i * 5, i == 0, false })!));

        RelicModel vajra = ModelDb.AllRelics.First(r => string.Equals(r.Id.Entry, "VAJRA", StringComparison.Ordinal)).CanonicalInstance;
        RelicModel strawberry = ModelDb.AllRelics.First(r => string.Equals(r.Id.Entry, "STRAWBERRY", StringComparison.Ordinal)).CanonicalInstance;
        IList relicItems = AddTypedList(shopRelicType, new[]
        {
            Activator.CreateInstance(shopRelicType, new object?[] { "relic_0", vajra, 25 })!,
            Activator.CreateInstance(shopRelicType, new object?[] { "relic_1", strawberry, 45 })!,
        });

        List<PotionModel> potionPool = ModelDb.AllPotions
            .Where(p => p.CanonicalInstance.Image != null)
            .Select(p => p.CanonicalInstance)
            .Take(2)
            .ToList();
        IList potionItems = AddTypedList(shopPotionType, potionPool.Select((p, i) =>
            Activator.CreateInstance(shopPotionType, new object?[] { $"potion_{i}", p, 20 + i * 5 })!));

        object catalog = Activator.CreateInstance(shopCatalogType, new object?[]
        {
            me.Gold, me.Potions.Count(), me.MaxPotionCount, cardItems, relicItems, potionItems, (int?)35, false, null,
        })!;

        Type mutType = trainModeAsm.GetType("TrainMode.Sandbox.HypotheticalMutation")!;
        Array emptyMuts = Array.CreateInstance(mutType, 0);
        IList baseCands = AddTypedList(whatIfCandType, new[]
        {
            Activator.CreateInstance(whatIfCandType, new object?[] { "Buy Nothing", emptyMuts, $"{me.Gold}g", null })!,
        });
        object altSeeds = Activator.CreateInstance(altSeedsType, new object?[] { state.Rng.StringSeed })!;
        object session = Activator.CreateInstance(whatIfSessionType, new object?[]
        {
            "Merchant Shop Package", altSeeds, baseCands, me.Creature.CurrentHp, null, catalog, null,
        })!;

        whatIfPanelType.GetMethod("OpenForSession", AllStatic)!.Invoke(null, new object?[] { session, state });

        Control? panel = null;
        bool opened = await ctx.WaitUntilAsync(() =>
        {
            panel = NOverlayStack.Instance?.Peek() as Control;
            return panel != null && panel.Name == "TrainModeWhatIfPanel";
        }, 4000, "Shop Package NWhatIfPanel to open");

        if (!opened || panel == null)
            return;

        await LiveVerifyContext.AwaitFrames(panel, 2);
        Control? shopBuilder = LiveVerifyContext.FindControlByName(panel, "TrainModeShopPackageBuilder");
        ctx.Assert(shopBuilder != null && shopBuilder.Visible, "Shop Package panel missing visible TrainModeShopPackageBuilder");

        int nonNullTextures = 0;
        void CountTextures(Node n)
        {
            if (n is TextureRect tr && tr.Texture != null)
                nonNullTextures++;
            foreach (Node ch in n.GetChildren())
                CountTextures(ch);
        }
        if (shopBuilder != null) CountTextures(shopBuilder);
        ctx.Assert(nonNullTextures >= 4, $"Shop Package builder expected >= 4 item textures, got {nonNullTextures}");

        // Select Card 0 (20g) + Relic 0 (Vajra 25g) + Card Removal (35g) => 80g total <= 99g
        ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeShopCard_0"), "TrainModeShopCard_0");
        ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeShopRelic_0"), "TrainModeShopRelic_0");
        ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeShopRemovalToggle"), "TrainModeShopRemovalToggle");
        await LiveVerifyContext.AwaitFrames(panel, 1);

        Label? pkgSummary = LiveVerifyContext.FindControlByName(panel, "TrainModeShopPackageSummary") as Label;
        ctx.Assert(pkgSummary != null && pkgSummary.Text.Contains("Total 80g", StringComparison.Ordinal),
            $"Shop Package summary expected 'Total 80g', got '{pkgSummary?.Text}'");

        ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeWhatIfSimFresh"), "TrainModeWhatIfSimFresh (Shop)");
        bool enteredCombat = await ctx.WaitUntilAsync(
            () => isSandbox() && CombatManager.Instance.IsInProgress,
            12000,
            "Shop Package sandbox combat to begin");

        if (enteredCombat)
        {
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
            RunState? sbState = rm.DebugOnlyGetState();
            Player? sbMe = sbState != null ? LocalContext.GetMe(sbState) : null;
            ctx.Assert(sbMe != null && sbMe.Gold == baselineGold - 80,
                $"Shop sandbox expected Gold={baselineGold - 80}, got {sbMe?.Gold}");
            ctx.Assert(sbMe != null && PileType.Deck.GetPile(sbMe).Cards.Count == baselineDeckCount,
                $"Shop sandbox +1 card & -1 removal expected deck={baselineDeckCount}, got {(sbMe != null ? PileType.Deck.GetPile(sbMe).Cards.Count : -1)}");
            ctx.Assert(sbMe != null && sbMe.Relics.Count == baselineRelicCount + 1,
                $"Shop sandbox +1 relic expected relics={baselineRelicCount + 1}, got {sbMe?.Relics.Count}");

            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"), "TrainModeEndSandboxButton (Shop)");
        }

        bool restored = await ctx.WaitUntilAsync(
            () => !isSandbox() && GodotObject.IsInstanceValid(panel) && NOverlayStack.Instance?.Peek() == (IOverlayScreen)panel && panel.Visible,
            10000,
            "Shop sandbox to restore back to NWhatIfPanel");
        if (restored)
        {
            await LiveVerifyContext.AwaitFrames(panel, 2);
            ctx.SaveDebugScreenshot(panel, "shop_package_sim");
            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(panel, "TrainModeWhatIfClose"), "TrainModeWhatIfClose (Shop)");
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
        }

        ctx.AssertGameStateUnchanged(rm, baselineJson, "Shop Package What-If simulation");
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
        ctx.LogInfo("TrainingMode 4/4: Real Staging + Last Card Choice What-If + Enter Real + Post-Combat Debrief");
        Player? me = LocalContext.GetMe(state);
        if (me != null && state.MapPointHistory.Count > 0 && state.MapPointHistory[0].Count > 0)
        {
            PlayerMapPointHistoryEntry? floor1Stats = state.MapPointHistory[0][^1].PlayerStats.FirstOrDefault(p => p.PlayerId == me.NetId)
                ?? state.MapPointHistory[0][^1].PlayerStats.FirstOrDefault();
            if (floor1Stats != null && floor1Stats.CardChoices.Count == 0)
            {
                // The earlier What-If test displayed a different single-card offer on this floor.
                // Present the new offer before recording its skip so that its boundary is witnessed.
                CardCreationResult[] choices = ModelDb.AllCards
                    .Where(x => x.Rarity == CardRarity.Common && x.CanonicalInstance.Portrait != null)
                    .Take(3).Select(c =>
                    {
                        CardModel card = c.CanonicalInstance.ToMutable();
                        card.Owner = me;
                        return new CardCreationResult(card);
                    }).ToArray();
                var screen = NCardRewardSelectionScreen.ShowScreen(choices, Array.Empty<CardRewardAlternative>());
                await LiveVerifyContext.AwaitFrames(screen!, 3);
                foreach (var choice in choices)
                    floor1Stats.CardChoices.Add(new CardChoiceHistoryEntry(choice.Card, wasPicked: false));
                NOverlayStack.Instance!.Remove(screen!);
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
            }
        }
        string stagingBaselineJson = LiveVerifyContext.SnapshotGameStateJson(rm);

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
        ctx.AssertGameStateUnchanged(rm, stagingBaselineJson, "Parked on NStagingScreen");
        Control? stagingHeader = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeStagingHeader");
        ctx.Assert(stagingHeader != null && stagingHeader.GetGlobalRect().Position.Y >= 150f,
            $"TrainModeStagingHeader Y={stagingHeader?.GetGlobalRect().Position.Y ?? -1f:F1} overlaps top-left relic bar");
        Button? lastChoiceBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingLastChoiceBtn");
        ctx.Assert(lastChoiceBtn != null && lastChoiceBtn.Visible, "NStagingScreen missing TrainModeStagingLastChoiceBtn when prior card choice exists");
        Button? practiceBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingPracticeBtn");
        Button? enterRealStagingBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingEnterRealBtn");
        ctx.Assert(practiceBtn != null && practiceBtn.GetThemeFontSize("font_size") >= 18,
            $"Staging practice button font_size expected >= 18, got {practiceBtn?.GetThemeFontSize("font_size") ?? -1}");
        ctx.Assert(enterRealStagingBtn != null && enterRealStagingBtn.GetThemeFontSize("font_size") >= 18,
            $"Staging Enter Real button font_size expected >= 18, got {enterRealStagingBtn?.GetThemeFontSize("font_size") ?? -1}");

        Control? stagingHero = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeStagingHeroPortrait");
        if (ctx.Assert(stagingHero != null && stagingHero.Visible, "Staging missing TrainModeStagingHeroPortrait"))
        {
            stagingHero!.EmitSignal(Control.SignalName.MouseEntered);
            await LiveVerifyContext.AwaitFrames(stagingScreen, 2);
            Control? hoverGraph = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeMonsterBehaviorGraph");
            ctx.Assert(hoverGraph != null && hoverGraph.Visible, "Hovering Staging hero portrait did not show TrainModeMonsterBehaviorGraph");
            stagingHero.EmitSignal(Control.SignalName.MouseExited);
            await LiveVerifyContext.AwaitFrames(stagingScreen, 1);
            ctx.Assert(hoverGraph == null || !hoverGraph.Visible, "MouseExited on Staging hero portrait did not hide TrainModeMonsterBehaviorGraph");
        }
        // Exercise both directions of the shared HP setting and carry a scaled trial into Refight.
        const string stagingHp = "TrainModeStagingEnemyHpSelect";
        const string pickerHp = "TrainModeWhatIfEnemyHpSelect";
        TrainSpecialFightsChecks.SelectHp(ctx, stagingScreen, stagingHp, 1);
        ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingOtherFightsBtn"), "Other Fights");
        if (await ctx.WaitUntilAsync(() => NOverlayStack.Instance?.Peek() is Control c && c.Name == "TrainModeWhatIfPanel",
                4000, "Other Fights panel"))
        {
            var other = (Control)NOverlayStack.Instance!.Peek()!;
            await LiveVerifyContext.AwaitFrames(other, 2);
            ctx.AssertActiveScreen(s => ReferenceEquals(s, other), "Other Fights");
            ctx.Assert(LiveVerifyContext.FindControlByName(other, pickerHp) is OptionButton { Selected: 1 },
                "Other Fights lost the staging multiplier");
            var targets = LiveVerifyContext.FindVisibleButtonByName(other, "TrainModeWhatIfTargetSelect");
            ctx.Assert(targets?.Text.StartsWith("This Staged Fight:", StringComparison.Ordinal) == true,
                "Other Fights did not pin the staged opponent");
            TrainSpecialFightsChecks.SelectHp(ctx, other, pickerHp, 2);
            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(other, "TrainModeWhatIfSimFresh"), "2x staged target");
            if (await ctx.WaitUntilAsync(() => isSandbox() && CombatManager.Instance.IsInProgress,
                    12000, "2x staged target combat"))
            {
                ctx.Assert(CombatManager.Instance.DebugOnlyGetState()?.Encounter?.Id.Entry == firstWeak.Id.Entry,
                    "Pinned staged target changed on launch");
                ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"), "Stop 2x staged target");
                await ctx.WaitUntilAsync(() => !isSandbox() && other.IsVisibleInTree(), 10000, "Restored Other Fights");
                await LiveVerifyContext.AwaitFrames(other, 2);
            }
            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(other, "TrainModeWhatIfClose"), "Close Other Fights");
            await LiveVerifyContext.AwaitFrames(stagingScreen, 3);
            ctx.Assert(LiveVerifyContext.FindControlByName(stagingScreen, stagingHp) is OptionButton { Selected: 2 } &&
                LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingEnterRealBtn")?.Text == "Fight for Real (1×)",
                "Staging HP selector and Fight for Real (1×) label did not follow Other Fights");
            ctx.AssertGameStateUnchanged(rm, stagingBaselineJson, "Other Fights");
        }
        TrainSpecialFightsChecks.SelectHp(ctx, stagingScreen, stagingHp, 0);
        ctx.SaveDebugScreenshot(stagingScreen, "staging_screen");
        ctx.LogInfo("4/4: Staging screen opened & validated");

        // Click Practice Fight button on NStagingScreen -> unoccluded sandbox -> click End Test & Return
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
            ctx.AssertGameStateUnchanged(rm, stagingBaselineJson, "Staging returned after alt-seed practice");

            Control? scopeBar = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeMatchScopeBar");
            ctx.Assert(scopeBar != null && scopeBar.Visible, "NStagingScreen missing visible TrainModeMatchScopeBar");

            Control? rangeStrip = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeOutcomeRangeStrip");
            Control? trialTable = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeTrialHistoryTable");
            ctx.Assert(rangeStrip != null && rangeStrip.Visible, "NStagingScreen missing visible TrainModeOutcomeRangeStrip after trial");
            ctx.Assert(trialTable != null && trialTable.Visible, "NStagingScreen missing visible TrainModeTrialHistoryTable after trial");
            if (rangeStrip != null)
            {
                List<string> stripLabels = CollectVisibleLabelTexts(rangeStrip);
                ctx.Assert(stripLabels.Any(t => t.Contains("1 stopped", StringComparison.Ordinal)),
                    $"Range strip missing stop count ({string.Join(" | ", stripLabels)})");
            }

            if (trialTable != null)
            {
                List<string> headerAndBtnTexts = CollectVisibleHeaderAndLabelTexts(trialTable);
                foreach (string col in new[] { "#", "Result", "HP", "Enemy HP", "Turns", "Changes" })
                {
                    ctx.Assert(headerAndBtnTexts.Any(t => t.StartsWith(col, StringComparison.Ordinal)),
                        $"Staging trial datatable missing header '{col}' (saw: {string.Join(" | ", headerAndBtnTexts)})");
                }
                ctx.Assert(!headerAndBtnTexts.Any(t => string.Equals(t, "Potions", StringComparison.Ordinal)),
                    $"Staging trial datatable should merge Potions into Changes (saw: {string.Join(" | ", headerAndBtnTexts)})");
                Node? rowsNode = LiveVerifyContext.FindControlByName(trialTable, "TrialRows");
                ctx.Assert(rowsNode != null && rowsNode.GetChildCount() == 1,
                    $"Staging TrialRows expected 1 row, got {rowsNode?.GetChildCount() ?? -1}");
                if (!string.IsNullOrEmpty(stagingAltSeed))
                {
                    ctx.Assert(headerAndBtnTexts.All(t => !t.Contains(stagingAltSeed, StringComparison.Ordinal)),
                        $"Staging trial datatable leaked raw alt seed '{stagingAltSeed}'");
                }

                // Exact State scope must deduplicate TrialId with persisted store (1 row, with Src='Practice')
                Button? exactBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeScopeExact");
                ctx.ClickButton(exactBtn, "TrainModeScopeExact (Staging)");
                await LiveVerifyContext.AwaitFrames(stagingScreen, 2);
                Node? exactRows = LiveVerifyContext.FindControlByName(trialTable, "TrialRows");
                ctx.Assert(exactRows != null && exactRows.GetChildCount() == 1,
                    $"Staging Exact scope TrialId dedup expected 1 row, got {exactRows?.GetChildCount() ?? -1}");
                List<string> exactTexts = CollectVisibleHeaderAndLabelTexts(trialTable);
                ctx.Assert(exactTexts.Any(t => t.StartsWith("Src", StringComparison.Ordinal)) &&
                           exactTexts.Any(t => string.Equals(t, "Practice", StringComparison.Ordinal)),
                    $"Staging Exact scope should display 'Src' header and 'Practice' badge (saw: {string.Join(" | ", exactTexts)})");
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

            // Feature A live test: "What If Last Card Choice?" -> run counterfactual sim against THIS staged fight -> verify a different deck stays in Compare Last Pick
            Button? lcBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingLastChoiceBtn");
            ctx.ClickButton(lcBtn, "TrainModeStagingLastChoiceBtn");
            Control? lcPanel = null;
            bool lcOpened = await ctx.WaitUntilAsync(() =>
            {
                lcPanel = NOverlayStack.Instance?.Peek() as Control;
                return lcPanel != null && lcPanel.Name == "TrainModeWhatIfPanel";
            }, 4000, "Last Card Choice NWhatIfPanel to open");

            if (lcOpened && lcPanel != null)
            {
                await LiveVerifyContext.AwaitFrames(lcPanel, 2);
                var lcTargetSelect = LiveVerifyContext.FindVisibleButtonByName(lcPanel, "TrainModeWhatIfTargetSelect");
                ctx.Assert(lcTargetSelect?.Text.StartsWith("This Staged Fight:", StringComparison.Ordinal) == true,
                    $"Expected pinned staged target, got '{lcTargetSelect?.Text}'");
                TrainSimulatorChecks.PickCard(ctx, lcPanel, 1);
                await LiveVerifyContext.AwaitFrames(lcPanel, 1);

                ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(lcPanel, "TrainModeWhatIfSimFresh"), "TrainModeWhatIfSimFresh (LastCardChoice)");
                bool lcCombat = await ctx.WaitUntilAsync(
                    () => isSandbox() && CombatManager.Instance.IsInProgress,
                    12000,
                    "Last Card Choice sandbox combat to begin");
                if (lcCombat)
                {
                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                    ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"), "TrainModeEndSandboxButton (LastCardChoice)");
                }

                bool lcRestored = await ctx.WaitUntilAsync(
                    () => !isSandbox() && GodotObject.IsInstanceValid(lcPanel) && NOverlayStack.Instance?.Peek() == (IOverlayScreen)lcPanel && lcPanel.Visible,
                    10000,
                    "Last Card Choice sandbox to restore to NWhatIfPanel");
                if (lcRestored)
                {
                    await LiveVerifyContext.AwaitFrames(lcPanel, 2);
                    ctx.SaveDebugScreenshot(lcPanel, "staging_last_choice_whatif");
                    ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(lcPanel, "TrainModeWhatIfClose"), "TrainModeWhatIfClose (LastCardChoice)");
                }
            }

            bool backOnStaging = await ctx.WaitUntilAsync(
                () => GodotObject.IsInstanceValid(stagingScreen) && NOverlayStack.Instance?.Peek() == (IOverlayScreen)stagingScreen && stagingScreen.Visible,
                6000,
                "NStagingScreen to reappear after closing Last Card Choice What-If");
            if (backOnStaging)
            {
                await LiveVerifyContext.AwaitFrames(stagingScreen, 2);
                ctx.Assert(!mutWeak.HaveMonstersBeenGenerated, "Monsters generated during Last Card Choice What-If!");
                ctx.AssertGameStateUnchanged(rm, stagingBaselineJson, "Staging returned after Last Card Choice What-If");

                Control? stComp = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeWhatIfComparisonTable");
                ctx.Assert(stComp == null || !stComp.Visible, "A changed deck leaked into staging comparisons");
                Control? stTbl = LiveVerifyContext.FindControlByName(stagingScreen, "TrainModeTrialHistoryTable");
                Node? stRows = LiveVerifyContext.FindControlByName(stTbl, "TrialRows");
                ctx.Assert(stRows != null && stRows.GetChildCount() == 1,
                    $"NStagingScreen TrialRows expected 1 unchanged-deck row, got {stRows?.GetChildCount() ?? -1}");
            }

            // Leave 2× selected immediately before clicking Fight for Real to verify zero HP-scaling leakage into real combat.
            TrainSpecialFightsChecks.SelectHp(ctx, stagingScreen, stagingHp, 2);
            await LiveVerifyContext.AwaitFrames(stagingScreen, 1);
            Button? enterRealBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingEnterRealBtn");
            ctx.Assert(enterRealBtn?.Text == "Fight for Real (1×)",
                $"Expected 'Fight for Real (1×)' when 2× practice HP is selected, got '{enterRealBtn?.Text}'");
            ctx.LogInfo("4/4: Restored to NStagingScreen with 2x selected, clicking Enter Real");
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

            // Feature B live test: Complete real fight -> verify Post-Combat Debrief Card on NRewardsScreen & Full Debrief Overlay
            bool combatActive = await ctx.WaitUntilAsync(
                () => CombatManager.Instance.IsInProgress && (CombatManager.Instance.DebugOnlyGetState()?.Enemies.Any(e => e.IsAlive) == true),
                6000,
                "Real combat enemies to become active");
            if (combatActive)
            {
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                string[] OpeningCards() => PileType.Hand.GetPile(LocalContext.GetMe(rm.DebugOnlyGetState()!)!)
                    .Cards.Select(card => card.Id.Entry).ToArray();
                await ctx.WaitUntilAsync(() => OpeningCards().Length > 0 && rm.ActionQueueSynchronizer.CombatState == ActionSynchronizerCombatState.PlayPhase,
                    6000, "real opening hand");
                string[] realOpening = OpeningCards();
                int[] realEnemyHp = CombatManager.Instance.DebugOnlyGetState()!.Enemies.Select(e => e.MaxHp).ToArray();
                List<Creature> enemiesToKill = CombatManager.Instance.DebugOnlyGetState()!.Enemies.Where(e => e.IsAlive).ToList();
                Type? specialSessionType = recorderType.Assembly.GetType("TrainMode.Sandbox.SpecialFightSession");
                decimal activeRealMult = (decimal)(specialSessionType?.GetProperty("ActiveEnemyHpMultiplier", AllStatic)?.GetValue(null) ?? 1m);
                ctx.Assert(activeRealMult == 1m, $"SpecialFightSession multiplier leaked into real combat ({activeRealMult})");
                foreach (Creature enemy in enemiesToKill)
                {
                    if (enemy.Monster != null)
                    {
                        ctx.Assert(enemy.MaxHp >= enemy.Monster.MinInitialHp && enemy.MaxHp <= enemy.Monster.MaxInitialHp,
                            $"Real enemy {enemy.Monster.Id.Entry} HP {enemy.MaxHp} outside vanilla 1× range [{enemy.Monster.MinInitialHp}, {enemy.Monster.MaxInitialHp}] after 2× staging selection");
                    }
                }

                // Verify live-combat enemy hover monster behavior graph + auto-hide on card targeting & unfocus
                var enemyNode = NCombatRoom.Instance?.GetCreatureNode(enemiesToKill[0]);
                if (ctx.Assert(enemyNode != null, "NCombatRoom.GetCreatureNode returned null for live enemy"))
                {
                    MethodInfo? onFocusMethod = typeof(MegaCrit.Sts2.Core.Nodes.Combat.NCreature).GetMethod("OnFocus", AllInst);
                    MethodInfo? onUnfocusMethod = typeof(MegaCrit.Sts2.Core.Nodes.Combat.NCreature).GetMethod("OnUnfocus", AllInst);
                    MethodInfo? onTargetingMethod = typeof(MegaCrit.Sts2.Core.Nodes.Combat.NCreature).GetMethod("OnTargetingStarted", AllInst);

                    onFocusMethod?.Invoke(enemyNode, null);
                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                    Control? combatGraph = LiveVerifyContext.FindControlByName(NRun.Instance?.GlobalUi, "TrainModeMonsterBehaviorGraph");
                    ctx.Assert(combatGraph != null && combatGraph.Visible,
                        "Focusing live enemy NCreature did not display TrainModeMonsterBehaviorGraph");
                    if (combatGraph != null && combatGraph.Visible)
                    {
                        Control? edgeCanvas = LiveVerifyContext.FindControlByName(combatGraph, "TrainModeGraphEdgeCanvas");
                        Control? node0 = LiveVerifyContext.FindControlByName(combatGraph, "TrainModeGraphNode_0");
                        string sizeStr = edgeCanvas == null ? "null" : edgeCanvas.Size.ToString();
                        ctx.Assert(edgeCanvas != null && edgeCanvas.Visible && edgeCanvas.Size.X > 100f && edgeCanvas.Size.Y > 80f,
                            $"TrainModeGraphEdgeCanvas missing or collapsed ({sizeStr})");
                        ctx.Assert(node0 != null && node0.Visible,
                            "TrainModeGraphNode_0 missing or hidden in TrainModeMonsterBehaviorGraph");

                        Rect2 graphRect = combatGraph.GetGlobalRect();
                        if (enemyNode!.Hitbox != null && GodotObject.IsInstanceValid(enemyNode.Hitbox) && enemyNode.Hitbox.IsVisibleInTree())
                        {
                            Rect2 enemyRect = enemyNode.Hitbox.GetGlobalRect();
                            ctx.Assert(!graphRect.Intersects(enemyRect),
                                $"TrainModeMonsterBehaviorGraph {graphRect} overlaps hovered enemy Hitbox {enemyRect}");
                        }

                        Node? hoverContainer = NGame.Instance?.HoverTipsContainer;
                        if (hoverContainer != null && GodotObject.IsInstanceValid(hoverContainer))
                        {
                            Vector2 vp = NRun.Instance!.GetViewport().GetVisibleRect().Size;
                            foreach (Node tipSetNode in hoverContainer.GetChildren())
                            {
                                if (tipSetNode is not Control tipSet || !GodotObject.IsInstanceValid(tipSet) || !tipSet.IsVisibleInTree())
                                    continue;
                                if (tipSet.Size.X > 10f && tipSet.Size.Y > 10f && tipSet.Size.X < vp.X * 0.85f && tipSet.Size.Y < vp.Y * 0.85f)
                                {
                                    ctx.Assert(!graphRect.Intersects(tipSet.GetGlobalRect()),
                                        $"TrainModeMonsterBehaviorGraph {graphRect} overlaps HoverTipSet {tipSet.GetGlobalRect()}");
                                }
                                foreach (Node subNode in tipSet.GetChildren())
                                {
                                    if (subNode is Control sub && GodotObject.IsInstanceValid(sub) && sub.IsVisibleInTree() &&
                                        sub.Size.X > 10f && sub.Size.Y > 10f && sub.Size.X < vp.X * 0.85f && sub.Size.Y < vp.Y * 0.85f)
                                    {
                                        ctx.Assert(!graphRect.Intersects(sub.GetGlobalRect()),
                                            $"TrainModeMonsterBehaviorGraph {graphRect} overlaps hovertip container '{sub.Name}' {sub.GetGlobalRect()}");
                                    }
                                }
                            }
                        }
                    }
                    ctx.SaveDebugScreenshot(NRun.Instance!, "combat_monster_behavior_graph");

                    onTargetingMethod?.Invoke(enemyNode, null);
                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 1);
                    ctx.Assert(combatGraph == null || !combatGraph.Visible,
                        "NCreature.OnTargetingStarted did not hide TrainModeMonsterBehaviorGraph");

                    onFocusMethod?.Invoke(enemyNode, null);
                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 1);
                    onUnfocusMethod?.Invoke(enemyNode, null);
                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 1);
                    ctx.Assert(combatGraph == null || !combatGraph.Visible,
                        "NCreature.OnUnfocus did not hide TrainModeMonsterBehaviorGraph");

                    // Capture diverse monster graph archetypes (Random Pool, Conditional Branch, 8-move Boss Chain)
                    await CaptureArchetypeBehaviorGraphsAsync(ctx, state, recorderType.Assembly);
                }

                await CreatureCmd.Kill(enemiesToKill, force: true);
                await CombatManager.Instance.CheckWinCondition();

                Control? rewardsOverlay = null;
                bool gotRewards = await ctx.WaitUntilAsync(() =>
                {
                    rewardsOverlay = NOverlayStack.Instance?.Peek() as Control;
                    return rewardsOverlay is NRewardsScreen;
                }, 10000, "NRewardsScreen to open after winning real combat");

                if (gotRewards)
                {
                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 2);
                    // Only stopped practice ran before this real fight, so the post-combat Review popup must stay hidden.
                    Control? debriefCard = LiveVerifyContext.FindControlByName(NRun.Instance?.GlobalUi, "TrainModePostCombatDebriefCard");
                    ctx.Assert(debriefCard == null || !debriefCard.Visible,
                        "PostCombatDebriefCard must stay hidden when zero completed 1× practice fights exist");

                    // Verify updated UR placement & styling of "Simulate Fight..." and "Refight..." on NRewardsScreen
                    VerifyWhatIfButtonPlacement(
                        ctx,
                        NRun.Instance?.GlobalUi,
                        NRun.Instance!.GetViewportRect().Size,
                        "Simulate Fight...",
                        "NRewardsScreen");

                    Button? refightBtn = LiveVerifyContext.FindVisibleButtonByName(NRun.Instance?.GlobalUi, "TrainModeRefightButton");
                    Button? whatIfRewardsBtn = LiveVerifyContext.FindVisibleButtonByName(NRun.Instance?.GlobalUi, "TrainModeWhatIfButton");
                    if (ctx.Assert(refightBtn != null && refightBtn.Visible, "Post-combat TrainModeRefightButton missing on NRewardsScreen"))
                    {
                        if (whatIfRewardsBtn != null && whatIfRewardsBtn.Visible)
                        {
                            ctx.Assert(!refightBtn!.GetGlobalRect().Intersects(whatIfRewardsBtn.GetGlobalRect()),
                                "TrainModeRefightButton overlaps TrainModeWhatIfButton in upper-right GlobalUi");
                        }

                        ctx.ClickButton(refightBtn, "TrainModeRefightButton");
                        Control? refightOverlay = null;
                        bool rfOpened = await ctx.WaitUntilAsync(() =>
                        {
                            refightOverlay = NOverlayStack.Instance?.Peek() as Control;
                            return refightOverlay != null && refightOverlay.Name == "TrainModeRefightOverlay";
                        }, 4000, "NRefightOverlay to open");

                        if (rfOpened && refightOverlay != null)
                        {
                            await LiveVerifyContext.AwaitFrames(refightOverlay, 2);
                            Control? acceptBestBar = LiveVerifyContext.FindControlByName(refightOverlay, "TrainModeRefightAcceptBestBar");
                            ctx.Assert(acceptBestBar == null,
                                "Practice must not create a button to replace the real result");

                            Button? rfAltBtn = LiveVerifyContext.FindVisibleButtonByName(refightOverlay, "TrainModeRefightAltSeedBtn");
                            Button? rfSameBtn = LiveVerifyContext.FindVisibleButtonByName(refightOverlay, "TrainModeRefightSameSeedBtn");
                            Button? rfCloseBtnTop = LiveVerifyContext.FindVisibleButtonByName(refightOverlay, "TrainModeRefightCloseBtn");
                            Control? rfPortrait = LiveVerifyContext.FindControlByName(refightOverlay, "TrainModeRefightPortrait");
                            Label? rfRealSummary = LiveVerifyContext.FindControlByName(refightOverlay, "TrainModeRefightRealSummary") as Label;
                            OptionButton? rfHpOpt = LiveVerifyContext.FindControlByName(refightOverlay, "TrainModeRefightEnemyHpSelect") as OptionButton;
                            ctx.Assert(rfHpOpt != null && rfHpOpt.Selected == 0,
                                $"Refight should default to 1× HP even after 2× staging selection (got Selected={rfHpOpt?.Selected ?? -1})");
                            ctx.Assert(rfRealSummary != null &&
                                       rfRealSummary.Text.StartsWith("RESULT:", StringComparison.Ordinal) &&
                                       !rfRealSummary.Text.Contains("→", StringComparison.Ordinal),
                                $"Refight real summary unexpected: '{rfRealSummary?.Text}'");
                            ctx.Assert(rfAltBtn != null && rfAltBtn.Text == "Double or Nothing (fresh seed)" &&
                                       rfSameBtn != null && rfSameBtn.Text == "Replay (original seed)" &&
                                       rfAltBtn.GetThemeFontSize("font_size") >= 18,
                                $"Refight buttons unexpected: alt='{rfAltBtn?.Text}', same='{rfSameBtn?.Text}'");
                            if (rfPortrait != null && rfCloseBtnTop != null)
                            {
                                ctx.Assert(rfPortrait.GetGlobalRect().Position.Y >= 145f &&
                                           rfCloseBtnTop.GetGlobalRect().Position.Y >= 145f,
                                    $"Refight header overlaps relics/version area (portraitY={rfPortrait.GetGlobalRect().Position.Y:F1}, closeY={rfCloseBtnTop.GetGlobalRect().Position.Y:F1})");
                            }
                            ctx.SaveDebugScreenshot(refightOverlay, "refight_overlay");

                            string beforeRefight = LiveVerifyContext.SnapshotGameStateJson(rm);
                            ctx.ClickButton(rfAltBtn, "TrainModeRefightAltSeedBtn");
                            bool rfSandboxStarted = await ctx.WaitUntilAsync(
                                () => isSandbox() && CombatManager.Instance.IsInProgress,
                                12000,
                                "Refight alt-seed sandbox combat to begin");
                            if (rfSandboxStarted)
                            {
                                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                                VerifySandboxBanner(
                                    ctx,
                                    NRun.Instance!.GlobalUi,
                                    NRun.Instance!.GetViewportRect().Size,
                                    expectedExactText: "Refight (alt seed)",
                                    expectedPrefix: null,
                                    forbiddenSeed: rm.DebugOnlyGetState()?.Rng.StringSeed,
                                    contextLabel: "Post-fight Refight");
                                Button? rfEndBtn = LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton");
                                ctx.ClickButton(rfEndBtn, "TrainModeEndSandboxButton (Refight)");
                            }

                            bool rfRestored = await ctx.WaitUntilAsync(
                                () => !isSandbox() && GodotObject.IsInstanceValid(refightOverlay) && NOverlayStack.Instance?.Peek() == (IOverlayScreen)refightOverlay && refightOverlay.Visible,
                                10000,
                                "NRefightOverlay to restore cleanly after refight sandbox");
                            if (rfRestored)
                            {
                                await LiveVerifyContext.AwaitFrames(refightOverlay, 2);
                                Control? rfTbl = LiveVerifyContext.FindControlByName(refightOverlay, "TrainModeTrialHistoryTable");
                                Node? rfRows = LiveVerifyContext.FindControlByName(rfTbl, "TrialRows");
                                ctx.Assert(rfRows != null && rfRows.GetChildCount() == 3,
                                    $"NRefightOverlay TrialRows expected 3 rows (real, stopped staging and stopped refight), got {rfRows?.GetChildCount() ?? -1}");

                                ctx.AssertGameStateUnchanged(rm, beforeRefight, "Fresh refight");
                                const string refightHp = "TrainModeRefightEnemyHpSelect";
                                TrainSpecialFightsChecks.SelectHp(ctx, refightOverlay, refightHp, 2);
                                await LiveVerifyContext.AwaitFrames(refightOverlay, 2);
                                ctx.Assert(rfAltBtn?.Text == "Simulate (fresh seed)", "Wrong multiplier offered Double or Nothing");
                                ctx.Assert(rfRows?.GetChildCount() == 1,
                                    "2x refight should show only the stopped 2x staged fight");
                                var same = LiveVerifyContext.FindVisibleButtonByName(refightOverlay, "TrainModeRefightSameSeedBtn");
                                ctx.ClickButton(same, "TrainModeRefightSameSeedBtn");
                                if (await ctx.WaitUntilAsync(() => isSandbox() && CombatManager.Instance.IsInProgress &&
                                    rm.ActionQueueSynchronizer.CombatState == ActionSynchronizerCombatState.PlayPhase && OpeningCards().Length > 0, 12000, "original seed opening hand"))
                                {
                                    ctx.Assert(CombatManager.Instance.DebugOnlyGetState()!.Enemies.Select(e => e.MaxHp)
                                        .SequenceEqual(realEnemyHp.Select(hp => hp * 2)),
                                        "2x original seed did not reproduce the real monster rolls");
                                    ctx.Assert(rm.DebugOnlyGetState()?.Rng.StringSeed == state.Rng.StringSeed &&
                                        realOpening.Length != 0 && realOpening.SequenceEqual(OpeningCards()),
                                        $"Opening hand differed after replay (original {realOpening.Length}, replay {OpeningCards().Length})");
                                    ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"),
                                        "End original seed replay");
                                    await ctx.WaitUntilAsync(() => !isSandbox() && refightOverlay.Visible, 10000, "return from original seed");
                                    ctx.AssertGameStateUnchanged(rm, beforeRefight, "Original seed refight");
                                    await LiveVerifyContext.AwaitFrames(refightOverlay, 2);
                                    ctx.Assert(rfRows?.GetChildCount() == 2, "2x original seed missing from scaled history");
                                    TrainSpecialFightsChecks.SelectHp(ctx, refightOverlay, refightHp, 0);
                                    await LiveVerifyContext.AwaitFrames(refightOverlay, 2);
                                    ctx.Assert(rfRows?.GetChildCount() == 3, "Scaled original seed leaked into 1x history");
                                }

                                // Complete one 1x alt-seed refight with -14 HP combat damage (-8 HP net after Burning Blood +6)
                                // to verify the redesigned red-to-green HP distribution plot & summary
                                Button? rfWinAltBtn = LiveVerifyContext.FindVisibleButtonByName(refightOverlay, "TrainModeRefightAltSeedBtn");
                                ctx.ClickButton(rfWinAltBtn, "TrainModeRefightAltSeedBtn (completed victory)");
                                bool rfWinStarted = await ctx.WaitUntilAsync(
                                    () => isSandbox() && CombatManager.Instance.IsInProgress &&
                                          (CombatManager.Instance.DebugOnlyGetState()?.Enemies.Any(e => e.IsAlive) == true),
                                    12000,
                                    "Refight completed-victory sandbox combat");
                                if (rfWinStarted)
                                {
                                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                                    CombatState sbCs = CombatManager.Instance.DebugOnlyGetState()!;
                                    Creature sbPlayer = sbCs.PlayerCreatures.Single();
                                    sbPlayer.SetCurrentHpInternal(Math.Max(1, sbPlayer.CurrentHp - 14));
                                    await CreatureCmd.Kill(sbCs.Enemies.Where(e => e.IsAlive).ToList(), force: true);
                                    await CombatManager.Instance.CheckWinCondition();
                                    bool rfWinRestored = await ctx.WaitUntilAsync(
                                        () => !isSandbox() && GodotObject.IsInstanceValid(refightOverlay) && refightOverlay.Visible,
                                        12000,
                                        "NRefightOverlay to restore after completed refight victory");
                                    if (rfWinRestored)
                                    {
                                        await LiveVerifyContext.AwaitFrames(refightOverlay, 2);
                                        var status = LiveVerifyContext.FindControlByName(refightOverlay, "TrainModeRefightDoubleOrNothingStatus") as Label;
                                        ctx.Assert(status != null && status.Text.Contains("Double or Nothing · Won") &&
                                            status.Text.Contains("Current streak: 1"), $"Unexpected fresh win status: {status?.Text}");
                                        List<string> rfPlotTexts = CollectVisibleLabelTexts(refightOverlay);
                                        ctx.Assert(rfPlotTexts.Any(t => t.Contains("Distribution of HP loss in this fight", StringComparison.Ordinal)),
                                            $"Refight plot missing title (saw: {string.Join(" | ", rfPlotTexts)})");
                                        ctx.Assert(rfPlotTexts.Any(t => t.Contains("average HP change: -8.0 HP", StringComparison.Ordinal)),
                                            $"Refight strip missing average HP change (saw: {string.Join(" | ", rfPlotTexts)})");
                                        ctx.Assert(rfPlotTexts.Any(t => string.Equals(t, "Refight", StringComparison.Ordinal)),
                                            $"Refight table missing 'Refight' source badge (saw: {string.Join(" | ", rfPlotTexts)})");
                                        ctx.SaveDebugScreenshot(refightOverlay, "refight_with_plot");

                                        ctx.ClickButton(rfWinAltBtn, "Fresh refight after qualifying win");
                                        if (await ctx.WaitUntilAsync(() => isSandbox() && CombatManager.Instance.IsInProgress &&
                                            rm.ActionQueueSynchronizer.CombatState == ActionSynchronizerCombatState.PlayPhase,
                                            12000, "Follow-up fresh refight"))
                                        {
                                            var player = LocalContext.GetMe(rm.DebugOnlyGetState()!)!;
                                            await CreatureCmd.Kill(new List<Creature> { player.Creature }, force: true);
                                            await CombatManager.Instance.CheckWinCondition();
                                            if (await ctx.WaitUntilAsync(() => !isSandbox() && refightOverlay.Visible,
                                                12000, "Return from lost refight"))
                                            {
                                                await LiveVerifyContext.AwaitFrames(refightOverlay, 2);
                                                ctx.Assert(status != null && status.Text.Contains("Double or Nothing · Won") &&
                                                    status.Text.Contains("Current streak: 0") && status.Text.Contains("Best streak: 1"),
                                                    $"Later loss changed the initial result or streak: {status?.Text}");
                                                ctx.AssertGameStateUnchanged(rm, beforeRefight, "Win then loss in fresh refights");
                                            }
                                        }
                                    }
                                }

                                Button? rfClose = LiveVerifyContext.FindVisibleButtonByName(refightOverlay, "TrainModeRefightCloseBtn");
                                ctx.ClickButton(rfClose, "TrainModeRefightCloseBtn");
                                await ctx.WaitUntilAsync(
                                    () => NOverlayStack.Instance?.Peek() is NRewardsScreen,
                                    5000,
                                    "NRewardsScreen to restore after closing NRefightOverlay");
                            }
                        }
                    }
                }
            }
        }
    }

    private static async Task VerifyDirectUtilityRoomEntryAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        RunState state,
        Assembly trainModeAsm)
    {
        ctx.LogInfo("TrainingMode 4b: Direct Shop & Rest Site entry (no staging) + UR Simulate button");
        Type stagingType = trainModeAsm.GetType("TrainMode.Staging.StagingController")
            ?? throw new MissingMemberException("TrainMode.Staging.StagingController");
        MethodInfo shouldStageMethod = stagingType.GetMethod("ShouldStage", AllStatic)
            ?? throw new MissingMemberException("StagingController.ShouldStage");
        MethodInfo getActiveScreen = stagingType.GetMethod("GetActiveScreenForTest", AllStatic)
            ?? throw new MissingMemberException("StagingController.GetActiveScreenForTest");

        // 1. Unit contract on ShouldStage: CombatRoom and regular ? EventRoom stage; Shop, RestSite, Treasure, Ancients & TheArchitect skip.
        EncounterModel sampleEnc = state.Act.CanonicalInstance.AllWeakEncounters.First().CanonicalInstance.ToMutable();
        EventModel sampleEv = ModelDb.AllEvents.First(e => e is not AncientEventModel and not TheArchitect).CanonicalInstance;
        ctx.Assert(!(bool)shouldStageMethod.Invoke(null, new object?[] { rm, new MerchantRoom(), false })!,
            "ShouldStage returned true for MerchantRoom (expected false)");
        ctx.Assert(!(bool)shouldStageMethod.Invoke(null, new object?[] { rm, new RestSiteRoom(), false })!,
            "ShouldStage returned true for RestSiteRoom (expected false)");
        ctx.Assert(!(bool)shouldStageMethod.Invoke(null, new object?[] { rm, new TreasureRoom(state.CurrentActIndex), false })!,
            "ShouldStage returned true for TreasureRoom (expected false)");
        foreach (EventModel ancientModel in ModelDb.AllAncients)
        {
            ctx.Assert(!(bool)shouldStageMethod.Invoke(null, new object?[] { rm, new EventRoom(ancientModel.CanonicalInstance), false })!,
                $"ShouldStage returned true for Ancient '{ancientModel.Id.Entry}' (expected false)");
        }
        ctx.Assert(!(bool)shouldStageMethod.Invoke(null, new object?[] { rm, new EventRoom(ModelDb.Event<TheArchitect>()), false })!,
            "ShouldStage returned true for TheArchitect (expected false)");
        ctx.Assert((bool)shouldStageMethod.Invoke(null, new object?[] { rm, new CombatRoom(sampleEnc, state), false })!,
            "ShouldStage returned false for CombatRoom (expected true)");

        // Change the test process only. Calling the public setter would write real preferences.
        Type cfgType = trainModeAsm.GetType("TrainMode.TrainModeConfig", true)!;
        bool loadedStageEvents = (bool)cfgType.GetProperty("StageEvents", AllStatic)!.GetValue(null)!;
        FieldInfo majorFights = cfgType.GetField("_majorFightsOnly", AllStatic)!;
        FieldInfo stageEvents = cfgType.GetField("_stageEvents", AllStatic)!;
        object? originalFilter = majorFights.GetValue(null);
        object? originalStageEvents = stageEvents.GetValue(null);
        try
        {
            bool Stages(AbstractRoom room) =>
                (bool)shouldStageMethod.Invoke(null, new object?[] { rm, room, false })!;

            if (!loadedStageEvents)
                ctx.Assert(!Stages(new EventRoom(sampleEv)),
                    "ShouldStage returned true for regular EventRoom by default (expected false)");

            stageEvents.SetValue(null, true);
            ctx.Assert(Stages(new EventRoom(sampleEv)),
                "ShouldStage returned false for regular EventRoom when StageEvents=true (expected true)");
            ctx.Assert(!Stages(new EventRoom(ModelDb.Event<TheArchitect>())),
                "ShouldStage returned true for TheArchitect when StageEvents=true (expected false)");
            stageEvents.SetValue(null, false);

            majorFights.SetValue(null, true);
            ctx.Assert(!Stages(new CombatRoom(sampleEnc, state)) && !Stages(new EventRoom(sampleEv)),
                "Elite and boss filter interrupted ordinary room entry");
            foreach (RoomType kind in new[] { RoomType.Elite, RoomType.Boss })
            {
                var encounter = ModelDb.AllEncounters.First(e => e.RoomType == kind).CanonicalInstance.ToMutable();
                ctx.Assert(Stages(new CombatRoom(encounter, state)), $"Elite and boss filter skipped {kind}");
            }
        }
        finally
        {
            majorFights.SetValue(null, originalFilter);
            stageEvents.SetValue(null, originalStageEvents);
        }

        // 2. Direct live entry into MerchantRoom -> OpenInventory -> Shop Package button at UR -> open builder
        NOverlayStack.Instance?.Clear();
        NCapstoneContainer.Instance?.Close();
        NMapScreen.Instance?.Close(animateOut: false);
        rm.ActionExecutor.Unpause();

        await rm.EnterRoom(new MerchantRoom());
        ctx.Assert(getActiveScreen.Invoke(null, null) == null, "MerchantRoom opened NStagingScreen instead of entering directly");

        bool merchantReady = await ctx.WaitUntilAsync(
            () => NMerchantRoom.Instance != null && GodotObject.IsInstanceValid(NMerchantRoom.Instance),
            6000,
            "NMerchantRoom to load directly");
        if (merchantReady && NMerchantRoom.Instance != null)
        {
            NMerchantRoom.Instance.OpenInventory();
            Button? whatIfBtn = null;
            bool invActive = await ctx.WaitUntilAsync(() =>
            {
                if (ActiveScreenContext.Instance.GetCurrentScreen() is not NMerchantInventory)
                    return false;
                whatIfBtn = LiveVerifyContext.FindVisibleButtonByName(NRun.Instance?.GlobalUi, "TrainModeWhatIfButton");
                return whatIfBtn != null;
            }, 6000, "NMerchantInventory & TrainModeWhatIfButton");

            if (invActive && whatIfBtn != null)
            {
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 8);
                Vector2 vpSize = NRun.Instance!.GetViewportRect().Size;
                VerifyWhatIfButtonPlacement(ctx, NRun.Instance.GlobalUi, vpSize, "Sim Shop Package...", "NMerchantInventory");
                ctx.SaveDebugScreenshot(NRun.Instance!, "shop_room_ur_button");

                ctx.ClickButton(whatIfBtn, "TrainModeWhatIfButton (NMerchantInventory)");
                Control? shopPanel = null;
                bool panelOpened = await ctx.WaitUntilAsync(() =>
                {
                    shopPanel = NOverlayStack.Instance?.Peek() as Control;
                    return shopPanel != null && shopPanel.Name == "TrainModeWhatIfPanel";
                }, 4000, "TrainModeWhatIfPanel from NMerchantInventory");

                if (panelOpened && shopPanel != null)
                {
                    await LiveVerifyContext.AwaitFrames(shopPanel, 2);
                    Control? builder = LiveVerifyContext.FindControlByName(shopPanel, "TrainModeShopPackageBuilder");
                    ctx.Assert(builder != null && builder.Visible,
                        "Opening 'Sim Shop Package...' from NMerchantInventory did not render TrainModeShopPackageBuilder");
                    Button? closeBtn = LiveVerifyContext.FindVisibleButtonByName(shopPanel, "TrainModeWhatIfClose");
                    ctx.ClickButton(closeBtn, "TrainModeWhatIfClose (NMerchantInventory)");
                    await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
                }
            }
        }

        // 3. Direct live entry into RestSiteRoom (Campfire) -> UR Simulate Fight button
        NOverlayStack.Instance?.Clear();
        NCapstoneContainer.Instance?.Close();
        NMapScreen.Instance?.Close(animateOut: false);

        await rm.EnterRoom(new RestSiteRoom());
        ctx.Assert(getActiveScreen.Invoke(null, null) == null, "RestSiteRoom opened NStagingScreen instead of entering directly");

        bool restReady = await ctx.WaitUntilAsync(() =>
            NRestSiteRoom.Instance != null &&
            ActiveScreenContext.Instance.GetCurrentScreen() is NRestSiteRoom &&
            LiveVerifyContext.FindVisibleButtonByName(NRun.Instance?.GlobalUi, "TrainModeWhatIfButton") != null,
            6000,
            "NRestSiteRoom & TrainModeWhatIfButton");
        if (restReady)
        {
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 5);
            VerifyWhatIfButtonPlacement(
                ctx,
                NRun.Instance?.GlobalUi,
                NRun.Instance!.GetViewportRect().Size,
                "Simulate Fight...",
                "NRestSiteRoom");
        }

        // 4. Direct live entry into Ancient EventRoom (no intermediate staging)
        NOverlayStack.Instance?.Clear();
        NCapstoneContainer.Instance?.Close();
        NMapScreen.Instance?.Close(animateOut: false);

        EventModel directAncient = state.Act.Ancient?.CanonicalInstance ?? ModelDb.AllAncients.First().CanonicalInstance;
        await rm.EnterRoom(new EventRoom(directAncient));
        ctx.Assert(getActiveScreen.Invoke(null, null) == null,
            $"Ancient EventRoom ({directAncient.Id.Entry}) opened NStagingScreen instead of entering directly");

        await ctx.WaitUntilAsync(() =>
            NEventRoom.Instance != null &&
            GodotObject.IsInstanceValid(NEventRoom.Instance) &&
            ActiveScreenContext.Instance.GetCurrentScreen() is NEventRoom,
            6000,
            $"Ancient NEventRoom ({directAncient.Id.Entry}) to load directly");
    }

    private static async Task VerifyContinueTransitionUnoccludedAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        RunState state,
        Assembly trainModeAsm)
    {
        ctx.LogInfo("TrainingMode 5: Continue shader FadeOut & RoomFadeOut unoccluded transition checks");
        NTransition? trans = NGame.Instance?.Transition;
        if (!ctx.Assert(trans != null && NRun.Instance != null, "NGame.Instance.Transition or NRun.Instance unavailable"))
            return;

        Type? cfgType = trainModeAsm.GetType("TrainMode.TrainModeConfig");
        PropertyInfo? stageEventsProp = cfgType?.GetProperty("StageEvents", AllStatic);
        FieldInfo? stageEventsField = cfgType?.GetField("_stageEvents", AllStatic);
        MethodInfo? getActiveScreen = trainModeAsm.GetType("TrainMode.Staging.StagingController")
            ?.GetMethod("GetActiveScreenForTest", AllStatic);
        if (!ctx.Assert(stageEventsProp != null && stageEventsField != null && getActiveScreen != null,
            "Could not reflect TrainModeConfig.StageEvents or StagingController.GetActiveScreenForTest"))
            return;

        // Read property first so TrainModeConfig.EnsureLoaded() runs, then mutate backing field
        // in memory to avoid creating/modifying trainmode.cfg during LiveVerify.
        bool prevStageEvents = (bool)stageEventsProp!.GetValue(null)!;

        PrefsSave prefs = SaveManager.Instance.PrefsSave;
        FastModeType prevFastMode = prefs.FastMode;
        if (prefs.FastMode == FastModeType.Instant)
            prefs.FastMode = FastModeType.Fast;

        try
        {
            List<EventModel> regularEvents = state.Act.AllEvents
                .Concat(ModelDb.AllEvents)
                .Where(e => e.IsAllowed(state) && e is not AncientEventModel and not TheArchitect)
                .GroupBy(e => e.Id.Entry)
                .Select(g => g.First().CanonicalInstance)
                .Take(2)
                .ToList();
            EventModel evA = regularEvents[0];
            EventModel evB = regularEvents.Count > 1 ? regularEvents[1] : regularEvents[0];

            // Default behavior: regular ? events must NOT be staged when StageEvents is off.
            if (!prevStageEvents)
            {
                NOverlayStack.Instance?.Clear();
                NCapstoneContainer.Instance?.Close();
                NMapScreen.Instance?.Close(animateOut: false);
                rm.ActionExecutor.Unpause();
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 1);
                await rm.EnterRoom(new EventRoom(evA));
                ctx.Assert(getActiveScreen!.Invoke(null, null) == null,
                    $"Regular EventRoom ({evA.Id.Entry}) opened NStagingScreen by default when StageEvents=false");
                await ctx.WaitUntilAsync(() =>
                    NEventRoom.Instance != null &&
                    GodotObject.IsInstanceValid(NEventRoom.Instance) &&
                    ActiveScreenContext.Instance.GetCurrentScreen() is NEventRoom,
                    6000,
                    $"Regular NEventRoom ({evA.Id.Entry}) to load directly when StageEvents=false");
            }

            // Temporarily opt into event staging in memory to verify staged EventRoom transitions.
            stageEventsField!.SetValue(null, true);

            // Sub-check A: Mirror NMainMenu.OnContinueButtonPressedAsync (Transition.FadeOut -> LoadRun staged EventRoom -> Enter Real -> Transition.FadeIn)
            await VerifyTransitionWrappedStagingAsync(
                ctx,
                rm,
                trans!,
                evA,
                async () =>
                {
                    await trans!.FadeOut(0.05f);
                    ctx.Assert(trans.InTransition, "Shader FadeOut did not set Transition.InTransition");
                    ctx.Assert(trans.MouseFilter == Control.MouseFilterEnum.Stop,
                        $"Shader FadeOut expected Transition.MouseFilter=Stop, got {trans.MouseFilter}");
                },
                () => trans!.FadeIn(0.05f),
                "Continue shader transition (EventRoom)");

            // Sub-check B: Normal map travel (RoomFadeOut -> regular EventRoom staging -> Enter Real -> RoomFadeIn)
            await VerifyTransitionWrappedStagingAsync(
                ctx,
                rm,
                trans!,
                evB,
                () => rm.FadeOut(),
                () => rm.FadeIn(showTransition: true),
                "Map RoomFadeOut transition (EventRoom)");

            // Sub-check C: Continue shader FadeOut -> un-staged Ancient EventRoom -> Transition.FadeIn
            NOverlayStack.Instance?.Clear();
            NCapstoneContainer.Instance?.Close();
            NMapScreen.Instance?.Close(animateOut: false);
            rm.ActionExecutor.Unpause();
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 1);

            await trans!.FadeOut(0.05f);
            EventModel ancient = state.Act.Ancient?.CanonicalInstance ?? ModelDb.AllAncients.First().CanonicalInstance;
            await rm.EnterRoom(new EventRoom(ancient));
            await trans.FadeIn(0.05f);
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 2);

            Vector2 vpCenter = NRun.Instance!.GetViewportRect().Size * 0.5f;
            ctx.Assert(!trans.InTransition, "Continue shader transition (un-staged Ancient EventRoom): Transition.InTransition remained true after FadeIn");
            ctx.Assert(trans.MouseFilter == Control.MouseFilterEnum.Ignore,
                $"Continue shader transition (un-staged Ancient EventRoom): Transition.MouseFilter={trans.MouseFilter} after FadeIn (expected Ignore)");
            ctx.AssertNotOccludedAt(vpCenter, NRun.Instance!, "Continue shader transition (un-staged Ancient EventRoom)");
            // Let Neow's delayed HP tween acquire its label before disposing the run.
            if (LiveVerifyContext.FindControlByName(NRun.Instance!.GlobalUi.TopBar, "HpLabel") is Label hp &&
                LocalContext.GetMe(state)?.Creature.CurrentHp > 0)
                await ctx.WaitUntilAsync(() => !hp.Text.StartsWith("0/", StringComparison.Ordinal),
                    3000, "Ancient HP animation to start");
        }
        finally
        {
            stageEventsField!.SetValue(null, prevStageEvents);
            prefs.FastMode = prevFastMode;
        }
    }

    private static async Task VerifyReturnToMainMenuFromSandboxAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        RunState state,
        Func<bool> isSandbox)
    {
        ctx.LogInfo("TrainingMode 6: ReturnToMainMenu from active Staging-launched Sandbox");
        if (NGame.Instance == null || NRun.Instance == null)
        {
            ctx.Fail("NGame.Instance or NRun.Instance unavailable before ReturnToMainMenu sandbox check");
            return;
        }

        NOverlayStack.Instance?.Clear();
        NCapstoneContainer.Instance?.Close();
        NMapScreen.Instance?.Close(animateOut: false);
        rm.ActionExecutor.Unpause();
        await LiveVerifyContext.AwaitFrames(NRun.Instance, 1);

        EncounterModel firstWeak = state.Act.CanonicalInstance.AllWeakEncounters.First().CanonicalInstance;
        Task enterTask = rm.EnterRoom(new CombatRoom(firstWeak.ToMutable(), state));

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
        }, 10000, "NStagingScreen to open before ReturnToMainMenu sandbox check");

        if (!staged || stagingScreen == null)
        {
            StagingControllerConfirmIfStuck(enterTask);
            return;
        }

        await LiveVerifyContext.AwaitFrames(stagingScreen, 2);
        Button? practiceBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingPracticeBtn");
        TrainSpecialFightsChecks.SelectHp(ctx, stagingScreen, "TrainModeStagingEnemyHpSelect", 4);
        if (!ctx.ClickButton(practiceBtn, "TrainModeStagingPracticeBtn (ReturnToMainMenu test)"))
        {
            StagingControllerConfirmIfStuck(enterTask);
            return;
        }

        bool enteredSandbox = await ctx.WaitUntilAsync(
            () => isSandbox() && CombatManager.Instance.IsInProgress,
            12000,
            "Practice sandbox combat to begin before ReturnToMainMenu");
        if (!enteredSandbox)
            return;

        await LiveVerifyContext.AwaitFrames(NRun.Instance!, 2);
        await NGame.Instance.ReturnToMainMenu();
        await LiveVerifyContext.AwaitFrames(NGame.Instance, 4);

        ctx.Assert(!isSandbox(), "SandboxSession.IsInSandbox remained true after NGame.ReturnToMainMenu()");
        ctx.Assert(NGame.Instance.MainMenu != null && GodotObject.IsInstanceValid(NGame.Instance.MainMenu),
            "NGame.Instance.MainMenu null or invalid after returning from sandbox");
        await ctx.WaitUntilAsync(
            () => enterTask.IsCompleted && !enterTask.IsFaulted,
            5000,
            "Staged EnterRoom task to cancel cleanly after ReturnToMainMenu from sandbox");

        try
        {
            ActiveScreenContext.Instance.Update();
        }
        catch (Exception ex)
        {
            ctx.Fail($"ActiveScreenContext.Instance.Update() threw after ReturnToMainMenu from sandbox: {ex}");
        }
    }

    private static async Task VerifyTransitionWrappedStagingAsync(
        LiveVerifyContext ctx,
        RunManager rm,
        NTransition trans,
        EventModel eventModel,
        Func<Task> beginFadeOutAsync,
        Func<Task> finishFadeInAsync,
        string label)
    {
        NOverlayStack.Instance?.Clear();
        NCapstoneContainer.Instance?.Close();
        NMapScreen.Instance?.Close(animateOut: false);
        rm.ActionExecutor.Unpause();
        await LiveVerifyContext.AwaitFrames(NRun.Instance!, 1);

        await beginFadeOutAsync();
        Task enterTask = rm.EnterRoom(new EventRoom(eventModel));

        Control? stagingScreen = null;
        bool staged = await ctx.WaitUntilAsync(() =>
        {
            IOverlayScreen? top = NOverlayStack.Instance?.Peek();
            if (top is Control c && c.Name == "TrainModeStagingScreen" && !trans.InTransition)
            {
                stagingScreen = c;
                return true;
            }
            return false;
        }, 10000, $"{label}: NStagingScreen open & transition finished");

        if (!staged || stagingScreen == null)
        {
            StagingControllerConfirmIfStuck(enterTask);
            return;
        }

        Vector2 vpCenter = NRun.Instance!.GetViewportRect().Size * 0.5f;
        await LiveVerifyContext.AwaitFrames(stagingScreen, 2);
        ctx.Assert(trans.MouseFilter == Control.MouseFilterEnum.Ignore,
            $"{label}: Transition.MouseFilter={trans.MouseFilter} on staging screen (expected Ignore)");
        ctx.AssertNotOccludedAt(vpCenter, NRun.Instance!, $"{label}: staging screen");

        Button? enterRealBtn = LiveVerifyContext.FindVisibleButtonByName(stagingScreen, "TrainModeStagingEnterRealBtn");
        ctx.ClickButton(enterRealBtn, $"TrainModeStagingEnterRealBtn ({label})");

        bool entered = await ctx.WaitUntilAsync(() => enterTask.IsCompleted, 12000, $"{label}: EnterRoom after Enter Real");
        if (entered)
            await enterTask;

        await finishFadeInAsync();
        await LiveVerifyContext.AwaitFrames(NRun.Instance!, 2);

        ctx.Assert(!trans.InTransition, $"{label}: Transition.InTransition remained true after FadeIn");
        ctx.Assert(trans.MouseFilter == Control.MouseFilterEnum.Ignore,
            $"{label}: Transition.MouseFilter={trans.MouseFilter} after FadeIn (expected Ignore — would swallow mouse input!)");
        ctx.AssertNotOccludedAt(vpCenter, NRun.Instance!, $"{label}: room after Enter Real + FadeIn");
    }

    private static void StagingControllerConfirmIfStuck(Task enterTask)
    {
        if (enterTask.IsCompleted)
            return;
        if (NOverlayStack.Instance?.Peek() is Control c && c.Name == "TrainModeStagingScreen")
            LiveVerifyContext.FindVisibleButtonByName(c, "TrainModeStagingEnterRealBtn")?.EmitSignal(BaseButton.SignalName.Pressed);
    }

    private static void VerifyWhatIfButtonPlacement(
        LiveVerifyContext ctx,
        NGlobalUi? globalUi,
        Vector2 vpSize,
        string expectedText,
        string contextLabel)
    {
        Button? btn = LiveVerifyContext.FindVisibleButtonByName(globalUi, "TrainModeWhatIfButton");
        if (!ctx.Assert(btn != null && btn.IsVisibleInTree(), $"{contextLabel}: TrainModeWhatIfButton missing or hidden"))
            return;

        ctx.Assert(string.Equals(btn!.Text, expectedText, StringComparison.Ordinal),
            $"{contextLabel}: TrainModeWhatIfButton expected '{expectedText}', got '{btn.Text}'");

        Rect2 br = btn.GetGlobalRect();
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
                $"{contextLabel}: TrainModeWhatIfButton Y={br.Position.Y:F1} overlaps TopBar strip End.Y={stripBottomY:F1}");
        }

        ctx.Assert(br.End.Y <= 140f,
            $"{contextLabel}: TrainModeWhatIfButton End.Y={br.End.Y:F1} hangs too low (expected <= 140 beside DebugInfo)");
        ctx.Assert(br.End.X <= vpSize.X - 180f,
            $"{contextLabel}: TrainModeWhatIfButton End.X={br.End.X:F1} intrudes on upper-right DebugInfo area (vpX={vpSize.X:F1})");
        ctx.Assert(btn.ZIndex >= 50,
            $"{contextLabel}: TrainModeWhatIfButton ZIndex={btn.ZIndex} expected >= 50");

        if (globalUi != null)
        {
            foreach (Node ch in globalUi.GetChildren())
            {
                if (ch == btn || ch is not Control sib || !sib.IsVisibleInTree())
                    continue;
                if (sib.MouseFilter != Control.MouseFilterEnum.Stop)
                    continue;
                bool sibAbove = sib.ZIndex > btn.ZIndex || (sib.ZIndex == btn.ZIndex && sib.GetIndex() > btn.GetIndex());
                if (sibAbove && sib.GetGlobalRect().Intersects(br))
                {
                    ctx.Fail($"{contextLabel}: GlobalUi sibling '{sib.Name}' covers TrainModeWhatIfButton");
                }
            }
        }

        if (NRun.Instance != null)
            ctx.AssertNotOccludedAt(br.GetCenter(), NRun.Instance, contextLabel);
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

    private static async Task CaptureArchetypeBehaviorGraphsAsync(
        LiveVerifyContext ctx,
        RunState state,
        Assembly trainModeAsm)
    {
        NGlobalUi? globalUi = NRun.Instance?.GlobalUi;
        if (globalUi == null || !GodotObject.IsInstanceValid(globalUi))
            return;

        Type? guideResolverType = trainModeAsm.GetType("TrainMode.Guides.GuideResolver");
        MethodInfo? buildSingleMethod = guideResolverType?.GetMethod("BuildSingleMonsterGuide", AllStatic);
        Type? hoverHostType = trainModeAsm.GetType("TrainMode.Guides.CombatMonsterHoverHost");
        MethodInfo? showOnOverlayMethod = hoverHostType?.GetMethod("ShowOnOverlay", AllStatic);
        MethodInfo? hideOverlayMethod = hoverHostType?.GetMethod("HideOverlayFor", AllStatic);
        FieldInfo? overlayGraphField = hoverHostType?.GetField("_overlayGraph", AllStatic);

        if (!ctx.Assert(buildSingleMethod != null && showOnOverlayMethod != null && hideOverlayMethod != null && overlayGraphField != null,
                "CombatMonsterHoverHost or GuideResolver reflection members missing for archetype screenshots"))
            return;

        var anchor = new Control
        {
            Name = "TrainModeArchetypeAnchor",
            Position = new Vector2(28f, 108f),
            CustomMinimumSize = new Vector2(1f, 1f),
            Size = new Vector2(1f, 1f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        globalUi.AddChild(anchor);
        try
        {
            var targets = new (string ClassName, string ShotName, bool RequirePool)[]
            {
                ("Mawler", "graph_archetype_random_pool", true),
                ("FrogKnight", "graph_archetype_conditional", false),
                ("WaterfallGiant", "graph_archetype_boss_chain", false),
            };

            List<MonsterModel> allMonsters = ModelDb.AllEncounters
                .SelectMany(e => e.CanonicalInstance.AllPossibleMonsters)
                .ToList();

            foreach (var (className, shotName, requirePool) in targets)
            {
                MonsterModel? monster = allMonsters.FirstOrDefault(m => string.Equals(m.GetType().Name, className, StringComparison.Ordinal));
                if (!ctx.Assert(monster != null, $"Archetype monster '{className}' not found in ModelDb.AllEncounters"))
                    continue;

                object? guideObj = buildSingleMethod!.Invoke(null, new object?[] { monster, state, null, null, null });
                if (!ctx.Assert(guideObj != null, $"BuildSingleMonsterGuide returned null for {className}"))
                    continue;

                showOnOverlayMethod!.Invoke(null, new object?[] { globalUi, anchor, guideObj, null, null, null });
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);

                Control? overlayGraph = overlayGraphField!.GetValue(null) as Control;
                ctx.Assert(overlayGraph != null && overlayGraph.Visible,
                    $"Archetype {className}: overlay behavior graph missing or hidden");
                if (overlayGraph != null && overlayGraph.Visible)
                {
                    Control? edgeCanvas = LiveVerifyContext.FindControlByName(overlayGraph, "TrainModeGraphEdgeCanvas");
                    Control? node0 = LiveVerifyContext.FindControlByName(overlayGraph, "TrainModeGraphNode_0");
                    ctx.Assert(edgeCanvas != null && edgeCanvas.Visible && edgeCanvas.Size.X > 100f && edgeCanvas.Size.Y > 80f,
                        $"Archetype {className}: TrainModeGraphEdgeCanvas missing or collapsed ({edgeCanvas?.Size})");
                    ctx.Assert(node0 != null && node0.Visible,
                        $"Archetype {className}: TrainModeGraphNode_0 missing or hidden");
                    if (requirePool)
                    {
                        Control? pool0 = LiveVerifyContext.FindControlByName(overlayGraph, "TrainModeGraphPool_0");
                        ctx.Assert(pool0 != null && pool0.Visible,
                            $"Archetype {className}: expected TrainModeGraphPool_0 collapsed pool container");
                    }
                }

                ctx.SaveDebugScreenshot(NRun.Instance!, shotName);
                hideOverlayMethod!.Invoke(null, new object[] { anchor });
                await LiveVerifyContext.AwaitFrames(NRun.Instance!, 1);
            }
        }
        finally
        {
            if (GodotObject.IsInstanceValid(anchor))
            {
                anchor.GetParent()?.RemoveChild(anchor);
                anchor.QueueFree();
            }
        }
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

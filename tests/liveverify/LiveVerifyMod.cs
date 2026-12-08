using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.PauseMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;
using MegaCrit.Sts2.Core.Nodes.TopBar;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Unlocks;

namespace LiveVerify;

[ModInitializer(nameof(Init))]
public static class LiveVerifyMod
{
    public const string HarmonyId = "ernes.liveverify";
    private static bool _started;

    public static void Init()
    {
        var harmony = new Harmony(HarmonyId);
        harmony.PatchAll(typeof(LiveVerifyMod).Assembly);
        Log.Info("[LiveVerify] initialized");
    }

    internal static void OnMainMenuReady(NMainMenu menu)
    {
        if (_started) return;
        _started = true;
        TaskHelper.RunSafely(RunSuiteAsync(menu));
    }

    private static void Fail(List<string> failures, string message)
    {
        failures.Add(message);
        Log.Error($"[LiveVerify] FAIL: {message}");
    }

    private static async Task AwaitFrames(Node node, int count)
    {
        SceneTree? tree = node.GetTree();
        if (tree == null) return;
        for (int i = 0; i < count; i++)
            await node.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    private static async Task RunSuiteAsync(NMainMenu menu)
    {
        var failures = new List<string>();
        try
        {
            Assembly? trainModeAsm = AppDomain.CurrentDomain
                .GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "trainmode", StringComparison.OrdinalIgnoreCase));

            await StartEphemeralRunAsync(menu, failures, trainModeAsm);
            NMapScreen? mapScreen = await WaitForMapScreenAsync(failures);
            if (mapScreen != null)
            {
                await RunFlatMapChecksAsync(mapScreen, failures);
                await RunDeckViewChecksAsync(mapScreen, failures);
                await RunSettingsChecksAsync(mapScreen, failures, trainModeAsm);
                if (trainModeAsm != null)
                    await RunTrainModeChecksAsync(mapScreen, failures, trainModeAsm);
            }
        }
        catch (Exception ex)
        {
            Fail(failures, $"Unhandled suite exception: {ex}");
        }
        finally
        {
            if (failures.Count == 0)
                Log.Info("[LiveVerify] ALL_CHECKS_PASSED");
            else
                Log.Error($"[LiveVerify] SUITE_FAILED ({failures.Count} failure(s))");

            SceneTree? tree = NGame.Instance?.GetTree();
            if (tree != null)
                tree.Quit(0);
        }
    }

    private static async Task StartEphemeralRunAsync(NMainMenu menu, List<string> failures, Assembly? trainModeAsm)
    {
        for (int i = 0; i < 100 && (NGame.Instance?.Transition?.InTransition ?? false); i++)
            await Task.Delay(50);

        if (!GodotObject.IsInstanceValid(menu))
        {
            Fail(failures, "NMainMenu freed before starting ephemeral run");
            return;
        }

        await AwaitFrames(menu, 10);

        NGame? game = NGame.Instance;
        if (game == null || !GodotObject.IsInstanceValid(game))
        {
            Fail(failures, "NGame.Instance is null on main menu");
            return;
        }

        var rng = new Rng(1UL, "liveverify_acts");
        List<ActModel> acts = ActModel.GetRandomList(rng, UnlockState.all, isMultiplayer: true).ToList();
        Player player = Player.CreateForNewRun<Ironclad>(UnlockState.all, (ulong)NetSingleplayerGameService.defaultNetId);
        Log.Info("[LiveVerify] Starting ephemeral non-saving singleplayer run (shouldSave: false)");
        Task startTask = game.StartNewSingleplayerRun(
            player,
            shouldSave: false,
            acts,
            Array.Empty<ModifierModel>(),
            "LIVEVERIFY1",
            GameMode.Standard,
            isCustomGame: false,
            ascensionLevel: 0);

        // When Training Mode is active, Floor 1 Neow entry opens NStagingScreen while startTask awaits.
        MethodInfo? getActiveScreen = trainModeAsm?.GetType("TrainMode.Staging.StagingController")?.GetMethod("GetActiveScreenForTest", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        MethodInfo? confirmEnterReal = trainModeAsm?.GetType("TrainMode.Staging.StagingController")?.GetMethod("ConfirmEnterRealForTest", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        bool confirmedNeow = false;
        for (int i = 0; i < 900 && !startTask.IsCompleted; i++)
        {
            if (!confirmedNeow && getActiveScreen != null && confirmEnterReal != null && getActiveScreen.Invoke(null, null) != null)
            {
                confirmedNeow = true;
                await AwaitFrames(game, 2);
                Log.Info("[LiveVerify] Confirming Neow staging screen during ephemeral run startup");
                confirmEnterReal.Invoke(null, null);
            }
            await Task.Delay(100);
        }

        if (!startTask.IsCompleted)
        {
            Fail(failures, "Timed out waiting for StartNewSingleplayerRun to finish");
            return;
        }

        await startTask;
    }

    private static async Task<NMapScreen?> WaitForMapScreenAsync(List<string> failures)
    {
        FieldInfo pointDictField = AccessTools.Field(typeof(NMapScreen), "_mapPointDictionary")
            ?? throw new MissingFieldException(typeof(NMapScreen).FullName, "_mapPointDictionary");

        for (int i = 0; i < 300; i++)
        {
            await Task.Delay(100);
            NMapScreen? ms = NRun.Instance?.GlobalUi?.MapScreen;
            if (ms != null && GodotObject.IsInstanceValid(ms))
            {
                if (pointDictField.GetValue(ms) is Dictionary<MapCoord, NMapPoint> dict && dict.Count > 0)
                {
                    bool inTrans = NGame.Instance?.Transition?.InTransition ?? false;
                    if (!inTrans)
                    {
                        await AwaitFrames(ms, 10);
                        return ms;
                    }
                }
            }
        }
        Fail(failures, "Timed out waiting for NMapScreen to populate");
        return null;
    }

    private static void ClickCustomToggle(Control toggle)
    {
        toggle.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left,
            Pressed = true,
            GlobalPosition = toggle.GlobalPosition + toggle.Size * 0.5f,
            Position = toggle.Size * 0.5f,
        });
    }

    private static async Task RunFlatMapChecksAsync(NMapScreen screen, List<string> failures)
    {
        Log.Info("[LiveVerify] Running FlatMap checks...");
        FieldInfo pointDictField = AccessTools.Field(typeof(NMapScreen), "_mapPointDictionary")!;
        FieldInfo mapBgField = AccessTools.Field(typeof(NMapScreen), "_mapBgContainer")!;
        FieldInfo drawingInputField = AccessTools.Field(typeof(NMapScreen), "_drawingInput")!;
        FieldInfo markerField = AccessTools.Field(typeof(NMapScreen), "_marker")!;
        FieldInfo markerTweenField = AccessTools.Field(typeof(NMapMarker), "_tween")!;
        FieldInfo markerIsEnabledField = AccessTools.Field(typeof(NMapMarker), "_isEnabled")!;
        MethodInfo onDrawBtn = AccessTools.Method(typeof(NMapScreen), "OnMapDrawingButtonPressed", new[] { typeof(NButton) })!;
        MethodInfo guiInputMethod = AccessTools.Method(typeof(NMapScreen), "_GuiInput", new[] { typeof(InputEvent) })!;

        if (!screen.IsOpen)
            screen.Open(isOpenedFromTopBar: true);

        await Task.Delay(600);
        for (int i = 0; i < 80; i++)
        {
            if (!screen.GetChildren().OfType<NActBanner>().Any())
                break;
            await Task.Delay(50);
        }
        await AwaitFrames(screen, 10);

        NMapDrawings drawings = screen.Drawings;
        var mapBg = (Control)mapBgField.GetValue(screen)!;
        Control? flatToggle = screen.FindChild("FlatMapToggle", recursive: true, owned: false) as Control;
        if (flatToggle == null)
        {
            Fail(failures, "FlatMapToggle not found on NMapScreen");
            return;
        }

        // Ensure Flat mode is active (click toggle if user cfg had flat=false).
        if (drawings.Scale == Vector2.One || mapBg.Visible)
        {
            ClickCustomToggle(flatToggle);
            await AwaitFrames(screen, 6);
        }

        if (drawings.Scale == Vector2.One || mapBg.Visible)
        {
            Fail(failures, $"Flat mode not active after toggle (scale={drawings.Scale}, mapBg.Visible={mapBg.Visible})");
            return;
        }
        if (drawings.PivotOffset != Vector2.Zero)
            Fail(failures, $"Expected Drawings.PivotOffset == Zero in Flat mode, got {drawings.PivotOffset}");

        // 1A. NMouseModeMapDrawingInput accuracy test
        drawings.ClearDrawnLinesLocal();
        await AwaitFrames(screen, 4);

        var dict = (Dictionary<MapCoord, NMapPoint>)pointDictField.GetValue(screen)!;
        List<NMapPoint> ordered = dict
            .Where(kv => GodotObject.IsInstanceValid(kv.Value))
            .OrderBy(kv => kv.Key.row)
            .ThenBy(kv => kv.Key.col)
            .Select(kv => kv.Value)
            .ToList();

        static Vector2 VisualCenter(Control c) => c.GetGlobalTransform() * (c.Size * 0.5f);
        NMapPoint startNode = ordered.First();
        NMapPoint bossNode = ordered.Last();
        NMapPoint row5 = ordered.Where(p => p.Point.coord.row == 5).FirstOrDefault() ?? ordered[ordered.Count / 3];
        NMapPoint row10 = ordered.Where(p => p.Point.coord.row == 10).LastOrDefault() ?? ordered[(ordered.Count * 2) / 3];
        Vector2[] waypoints = { VisualCenter(startNode), VisualCenter(row5), VisualCenter(row10), VisualCenter(bossNode) };

        onDrawBtn.Invoke(screen, new object?[] { null });
        await AwaitFrames(screen, 4);
        var drawingInput = drawingInputField.GetValue(screen) as NMapDrawingInput;
        if (drawingInput == null)
        {
            Fail(failures, "OnMapDrawingButtonPressed did not create NMouseModeMapDrawingInput");
        }
        else
        {
            drawingInput._Input(new InputEventMouseButton
            {
                ButtonIndex = MouseButton.Left,
                Pressed = true,
                GlobalPosition = waypoints[0],
                Position = waypoints[0],
            });
            var sentPts = new List<Vector2> { waypoints[0] };
            for (int s = 0; s < waypoints.Length - 1; s++)
            {
                for (int k = 1; k <= 8; k++)
                {
                    Vector2 pt = waypoints[s].Lerp(waypoints[s + 1], k / 8f);
                    sentPts.Add(pt);
                    drawingInput._Input(new InputEventMouseMotion { GlobalPosition = pt, Position = pt });
                }
            }
            drawingInput._Input(new InputEventMouseButton
            {
                ButtonIndex = MouseButton.Left,
                Pressed = false,
                GlobalPosition = waypoints[^1],
                Position = waypoints[^1],
            });
            drawingInput.StopDrawing();
            await AwaitFrames(screen, 8);

            List<Line2D> lines = GetAllLines(drawings);
            if (lines.Count != 1)
            {
                Fail(failures, $"MouseMode drawing expected 1 Line2D, found {lines.Count}");
            }
            else
            {
                Transform2D gt = drawings.GetGlobalTransform();
                float startErr = (gt * (lines[0].Points[0] * 2f)).DistanceTo(waypoints[0]);
                float endErr = (gt * (lines[0].Points[^1] * 2f)).DistanceTo(waypoints[^1]);
                float maxPolyErr = MaxPolylineErrorPx(lines[0].Points, 0, gt, sentPts);
                Log.Info($"[LiveVerify] MouseMode drawing: startErr={startErr:F2}px endErr={endErr:F2}px maxPolyErr={maxPolyErr:F2}px");
                if (startErr > 2.0f || endErr > 2.0f || maxPolyErr > 2.0f)
                    Fail(failures, $"MouseMode drawing error > 2px: start={startErr:F2}, end={endErr:F2}, max={maxPolyErr:F2}");
            }
            drawings.ClearDrawnLinesLocal();
            await AwaitFrames(screen, 4);
        }

        // 1B. NMouseHeldMapDrawingInput right-click draw & middle-click erase accuracy
        Vector2 center = screen.Size * 0.5f;
        Vector2 pLeft = center + new Vector2(-180f, -40f);
        Vector2 pRight = center + new Vector2(180f, -40f);
        Vector2 pTop = center + new Vector2(0f, -120f);
        Vector2 pBot = center + new Vector2(0f, 80f);

        guiInputMethod.Invoke(screen, new object[]
        {
            new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, GlobalPosition = pLeft, Position = pLeft }
        });
        await AwaitFrames(screen, 2);
        var heldDraw = drawingInputField.GetValue(screen) as NMapDrawingInput;
        var drawPts = new List<Vector2>();
        if (heldDraw == null)
        {
            Fail(failures, "Right-click did not activate NMouseHeldMapDrawingInput");
        }
        else
        {
            for (int k = 0; k <= 8; k++)
            {
                Vector2 pt = pLeft.Lerp(pRight, k / 8f);
                drawPts.Add(pt);
                heldDraw._Input(new InputEventMouseMotion { GlobalPosition = pt, Position = pt });
            }
            heldDraw._Input(new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = false, GlobalPosition = pRight, Position = pRight });
            await AwaitFrames(screen, 6);
        }

        guiInputMethod.Invoke(screen, new object[]
        {
            new InputEventMouseButton { ButtonIndex = MouseButton.Middle, Pressed = true, GlobalPosition = pTop, Position = pTop }
        });
        await AwaitFrames(screen, 2);
        var heldErase = drawingInputField.GetValue(screen) as NMapDrawingInput;
        var erasePts = new List<Vector2>();
        if (heldErase == null)
        {
            Fail(failures, "Middle-click did not activate NMouseHeldMapDrawingInput");
        }
        else
        {
            for (int k = 0; k <= 8; k++)
            {
                Vector2 pt = pTop.Lerp(pBot, k / 8f);
                erasePts.Add(pt);
                heldErase._Input(new InputEventMouseMotion { GlobalPosition = pt, Position = pt });
            }
            heldErase._Input(new InputEventMouseButton { ButtonIndex = MouseButton.Middle, Pressed = false, GlobalPosition = pBot, Position = pBot });
            await AwaitFrames(screen, 8);
        }

        List<Line2D> heldLines = GetAllLines(drawings);
        if (heldLines.Count != 2)
        {
            Fail(failures, $"Held draw/erase expected 2 Line2Ds, found {heldLines.Count}");
        }
        else
        {
            Transform2D gt = drawings.GetGlobalTransform();
            float drawErr = MaxPolylineErrorPx(heldLines[0].Points, 2, gt, drawPts);
            float eraseErr = MaxPolylineErrorPx(heldLines[1].Points, 2, gt, erasePts);
            Log.Info($"[LiveVerify] Held draw/erase: drawErr={drawErr:F2}px eraseErr={eraseErr:F2}px");
            if (drawErr > 2.0f || eraseErr > 2.0f)
                Fail(failures, $"Held draw/erase error > 2px: draw={drawErr:F2}, erase={eraseErr:F2}");
        }
        drawings.ClearDrawnLinesLocal();
        await AwaitFrames(screen, 4);

        // 1C. Flat <-> Classic toggle round-trip
        ClickCustomToggle(flatToggle);
        await AwaitFrames(screen, 6);
        if (drawings.Scale != Vector2.One || !mapBg.Visible)
            Fail(failures, $"Classic mode did not restore cleanly (scale={drawings.Scale}, mapBg.Visible={mapBg.Visible})");

        ClickCustomToggle(flatToggle);
        await AwaitFrames(screen, 6);
        if (drawings.Scale == Vector2.One || mapBg.Visible)
            Fail(failures, $"Flat mode did not re-apply cleanly (scale={drawings.Scale}, mapBg.Visible={mapBg.Visible})");

        // 1D. NMapMarker.HideMapPoint must not pop from 1.0x
        if (markerField.GetValue(screen) is NMapMarker marker && GodotObject.IsInstanceValid(marker))
        {
            bool wasVisible = marker.Visible;
            Vector2 origScale = marker.Scale;
            bool origEnabled = (bool)markerIsEnabledField.GetValue(marker)!;
            if (markerTweenField.GetValue(marker) is Tween oldT && GodotObject.IsInstanceValid(oldT))
                oldT.Kill();

            markerIsEnabledField.SetValue(marker, true);
            marker.Visible = true;
            marker.Scale = new Vector2(0.55f, 0.55f);
            marker.HideMapPoint();
            await AwaitFrames(screen, 2);
            if (marker.Scale.X > 0.56f || marker.Scale.Y > 0.56f)
                Fail(failures, $"NMapMarker.HideMapPoint popped scale to {marker.Scale} instead of shrinking from 0.55");
            else
                Log.Info($"[LiveVerify] NMapMarker.HideMapPoint scale after 2 frames: {marker.Scale} (OK)");

            if (markerTweenField.GetValue(marker) is Tween curT && GodotObject.IsInstanceValid(curT))
                curT.Kill();
            markerIsEnabledField.SetValue(marker, origEnabled);
            marker.Scale = origScale;
            marker.Visible = wasVisible;
        }
        else
        {
            Fail(failures, "NMapMarker not found on NMapScreen");
        }

        // 1E. Close map cleanly
        screen.Close();
        await AwaitFrames(screen, 8);
        if (screen.IsOpen)
            Fail(failures, "NMapScreen did not close cleanly");
    }

    private static async Task RunDeckViewChecksAsync(Node contextNode, List<string> failures)
    {
        Log.Info("[LiveVerify] Running DeckView checks...");
        NTopBarDeckButton? deckBtn = NRun.Instance?.GlobalUi?.TopBar?.Deck;
        if (deckBtn == null)
        {
            Fail(failures, "TopBar.Deck not found");
            return;
        }

        FieldInfo btnPlayerField = AccessTools.Field(typeof(NTopBarDeckButton), "_player")!;
        var player = btnPlayerField.GetValue(deckBtn) as Player;
        if (player == null)
        {
            Fail(failures, "TopBar.Deck._player is null");
            return;
        }

        NDeckViewScreen.ShowScreen(player);
        await AwaitFrames(contextNode, 14);

        if (NCapstoneContainer.Instance?.CurrentCapstoneScreen is not NDeckViewScreen deckScreen || !GodotObject.IsInstanceValid(deckScreen))
        {
            Fail(failures, "NDeckViewScreen did not open");
            return;
        }

        Control? miniToggle = deckScreen.GetNodeOrNull<Control>("MiniCardsToggle");
        if (miniToggle == null || !miniToggle.IsVisibleInTree())
        {
            Fail(failures, "MiniCardsToggle missing or not visible on NDeckViewScreen");
            NCapstoneContainer.Instance?.Close();
            await AwaitFrames(contextNode, 6);
            return;
        }

        FieldInfo viewGridField = AccessTools.Field(typeof(NCardsViewScreen), "_grid")!;
        FieldInfo cardSizeField = AccessTools.Field(typeof(NCardGrid), "_cardSize")!;
        FieldInfo cardRowsField = AccessTools.Field(typeof(NCardGrid), "_cardRows")!;
        var grid = (NCardGrid)viewGridField.GetValue(deckScreen)!;

        NGridCardHolder? FirstVisibleHolder()
        {
            if (cardRowsField.GetValue(grid) is not List<List<NGridCardHolder>> rows) return null;
            return rows.SelectMany(r => r).FirstOrDefault(h => GodotObject.IsInstanceValid(h) && h.Visible);
        }

        // Ensure Mini mode is ON before measuring shrunk state.
        NGridCardHolder? first = FirstVisibleHolder();
        if (first == null)
        {
            Fail(failures, "No visible card holders in NDeckViewScreen");
        }
        else
        {
            if (first.SmallScale.X >= 0.7f)
            {
                ClickCustomToggle(miniToggle);
                await AwaitFrames(contextNode, 14);
                first = FirstVisibleHolder();
            }

            Vector2 miniCardSize = (Vector2)cardSizeField.GetValue(grid)!;
            if (first == null || first.SmallScale.X >= 0.7f || first.Scale.X >= 0.7f)
            {
                Fail(failures, $"Expected shrunk SmallScale/Scale < 0.7 in mini mode, got SmallScale={first?.SmallScale} Scale={first?.Scale}");
            }
            else
            {
                Log.Info($"[LiveVerify] DeckView mini active: SmallScale={first.SmallScale}, Scale={first.Scale}, cardSize={miniCardSize}");
            }

            // Sort buttons + badges check
            string[] sorterFields = { "_obtainedSorter", "_typeSorter", "_costSorter", "_alphabetSorter" };
            NCardViewSortButton? costBtn = null;
            NCardViewSortButton? alphaBtn = null;
            foreach (string sf in sorterFields)
            {
                var btn = AccessTools.Field(typeof(NDeckViewScreen), sf)!.GetValue(deckScreen) as NCardViewSortButton;
                if (btn == null || btn.GetNodeOrNull("DeckViewSortBadge") == null)
                    Fail(failures, $"Sort button {sf} missing DeckViewSortBadge");
                if (sf == "_costSorter") costBtn = btn;
                if (sf == "_alphabetSorter") alphaBtn = btn;
            }

            MethodInfo onPress = AccessTools.Method(typeof(NClickableControl), "OnPressHandler")!;
            MethodInfo onRelease = AccessTools.Method(typeof(NClickableControl), "OnReleaseHandler")!;
            if (costBtn != null)
            {
                onPress.Invoke(costBtn, null);
                onRelease.Invoke(costBtn, null);
                await AwaitFrames(contextNode, 10);
            }
            if (alphaBtn != null)
            {
                onPress.Invoke(alphaBtn, null);
                onRelease.Invoke(alphaBtn, null);
                await AwaitFrames(contextNode, 10);
            }
            if (FirstVisibleHolder() == null)
                Fail(failures, "DeckView grid empty after clicking sort buttons");

            // Optional pointer hover check when OS allows mouse warping
            Viewport? vp = grid.GetViewport();
            NGridCardHolder? hoverCandidate = FirstVisibleHolder();
            if (vp != null && hoverCandidate != null)
            {
                NClickableControl? hb = hoverCandidate.Hitbox;
                Vector2 targetPt = hb != null
                    ? hb.GetGlobalTransformWithCanvas() * (hb.Size * 0.5f)
                    : hoverCandidate.GetGlobalTransformWithCanvas() * (hoverCandidate.Size * 0.5f);
                vp.WarpMouse(targetPt);
                vp.PushInput(new InputEventMouseMotion { Position = targetPt, GlobalPosition = targetPt });
                await AwaitFrames(contextNode, 4);
                Control? guiHovered = vp.GuiGetHoveredControl();
                if (vp.GetMousePosition().DistanceTo(targetPt) < 12f
                    && guiHovered != null && (guiHovered == grid || grid.IsAncestorOf(guiHovered)))
                {
                    if (hoverCandidate.Scale.X < 0.9f)
                        Fail(failures, $"Mini-card did not pop up to HoverScale on pointer hover (scale={hoverCandidate.Scale})");
                    var awayPt = new Vector2(4f, 4f);
                    vp.WarpMouse(awayPt);
                    vp.PushInput(new InputEventMouseMotion { Position = awayPt, GlobalPosition = awayPt });
                    await AwaitFrames(contextNode, 4);
                    if (hoverCandidate.Scale.X >= 0.7f)
                        Fail(failures, $"Mini-card stayed enlarged after pointer left (scale={hoverCandidate.Scale})");
                    Log.Info("[LiveVerify] DeckView GridHoverGate hover/unhover verified");
                }
                else
                {
                    Log.Info($"[LiveVerify] SKIP GridHoverGate pointer check (winFocus={vp.GetWindow()?.HasFocus()}, guiHovered={guiHovered?.Name}, mouseDist={vp.GetMousePosition().DistanceTo(targetPt):F1})");
                }
            }

            // Toggle Mini-cards OFF -> large, then back ON -> mini
            ClickCustomToggle(miniToggle);
            await AwaitFrames(contextNode, 14);
            Vector2 largeCardSize = (Vector2)cardSizeField.GetValue(grid)!;
            NGridCardHolder? largeHolder = FirstVisibleHolder();
            if (largeCardSize.X <= miniCardSize.X * 1.4f || largeHolder == null || largeHolder.SmallScale.X < 0.75f)
                Fail(failures, $"Toggle Mini-cards OFF failed: largeCardSize={largeCardSize}, SmallScale={largeHolder?.SmallScale}");

            ClickCustomToggle(miniToggle);
            await AwaitFrames(contextNode, 14);
            Vector2 restoredCardSize = (Vector2)cardSizeField.GetValue(grid)!;
            NGridCardHolder? miniAgain = FirstVisibleHolder();
            if (!Mathf.IsEqualApprox(restoredCardSize.X, miniCardSize.X) || miniAgain == null || miniAgain.SmallScale.X >= 0.7f)
                Fail(failures, $"Toggle Mini-cards back ON failed: restoredCardSize={restoredCardSize}, SmallScale={miniAgain?.SmallScale}");
        }

        NCapstoneContainer.Instance?.Close();
        await AwaitFrames(contextNode, 8);
        if (NCapstoneContainer.Instance?.CurrentCapstoneScreen != null)
            Fail(failures, "DeckView did not close cleanly");
    }

    private static async Task RunSettingsChecksAsync(Node contextNode, List<string> failures, Assembly? trainModeAsm)
    {
        Log.Info("[LiveVerify] Running Settings -> General checks (DeckView + PlayFast)...");
        NGlobalUi? globalUi = NRun.Instance?.GlobalUi;
        NTopBarPauseButton? pauseBtn = globalUi?.TopBar?.Pause;
        if (globalUi == null || pauseBtn == null)
        {
            Fail(failures, "GlobalUi or TopBar.Pause not found");
            return;
        }

        FieldInfo pauseRunStateField = AccessTools.Field(typeof(NTopBarPauseButton), "_runState")!;
        var runState = pauseRunStateField.GetValue(pauseBtn) as IRunState;
        if (runState == null)
        {
            Fail(failures, "TopBar.Pause._runState is null");
            return;
        }

        var pauseMenu = (NPauseMenu)globalUi.SubmenuStack.ShowScreen(CapstoneSubmenuType.PauseMenu);
        pauseMenu.Initialize(runState);
        await AwaitFrames(contextNode, 4);

        var settingsScreen = globalUi.SubmenuStack.Stack.PushSubmenuType<NSettingsScreen>();
        await AwaitFrames(contextNode, 10);

        NSettingsPanel? generalPanel = settingsScreen.GetNodeOrNull<NSettingsPanel>("%GeneralSettings");
        VBoxContainer? content = generalPanel?.Content;
        if (content == null)
        {
            Fail(failures, "Settings %GeneralSettings.Content not found");
        }
        else
        {
            string[] expectedRows =
            {
                "DeckViewEnhancedSelection",
                "DeckViewEnhancedSort",
                "PlayFastCombat",
                "PlayFastGameOver",
                "PlayFastRooms",
            };
            foreach (string rowName in expectedRows)
            {
                Control? row = content.GetNodeOrNull<Control>(rowName);
                if (row == null || !row.Visible)
                    Fail(failures, $"Settings row missing or hidden: {rowName}");
            }
            if (trainModeAsm != null)
            {
                string[] tmRows =
                {
                    "TrainModeStaging",
                    "TrainModeUtilityRooms",
                    "TrainModeWhatIf",
                    "TrainModeMapPredictor",
                };
                foreach (string rowName in tmRows)
                {
                    Control? row = content.GetNodeOrNull<Control>(rowName);
                    if (row == null || !row.Visible)
                        Fail(failures, $"Training Mode settings row missing or hidden: {rowName}");
                }
            }
            Log.Info("[LiveVerify] Verified Settings -> General rows");
        }

        NCapstoneContainer.Instance?.Close();
        await AwaitFrames(contextNode, 8);
    }

    private static async Task RunTrainModeChecksAsync(NMapScreen mapScreen, List<string> failures, Assembly trainModeAsm)
    {
        Log.Info("[LiveVerify] Running TrainingMode checks...");
        const BindingFlags AllStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags AllInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        Type modRuntimeType = trainModeAsm.GetType("TrainMode.ModRuntime")
            ?? throw new MissingMemberException("TrainMode.ModRuntime");
        PropertyInfo enabledProp = modRuntimeType.GetProperty("Enabled", AllStatic)!;
        if (!(bool)enabledProp.GetValue(null)!)
        {
            Fail(failures, "TrainMode.ModRuntime.Enabled is false");
            return;
        }

        RunManager? rm = RunManager.Instance;
        if (rm == null)
        {
            Fail(failures, "RunManager.Instance is null during TrainingMode checks");
            return;
        }

        FieldInfo rmStateField = AccessTools.Field(typeof(RunManager), "<State>k__BackingField")!;
        var state = rmStateField.GetValue(rm) as RunState;
        if (state == null)
        {
            Fail(failures, "RunState is null during TrainingMode checks");
            return;
        }

        static string SnapshotGameStateJson(RunManager runManager)
        {
            SerializableRun save = runManager.ToSave(null);
            save.SaveTime = 0;
            save.RunTime = 0;
            return SaveManager.ToJson(save);
        }

        static void AssertJsonUnchanged(List<string> failList, string baseline, string current, string label)
        {
            if (string.Equals(baseline, current, StringComparison.Ordinal))
                return;
            int minLen = Math.Min(baseline.Length, current.Length);
            int diffIdx = 0;
            while (diffIdx < minLen && baseline[diffIdx] == current[diffIdx])
                diffIdx++;
            int start = Math.Max(0, diffIdx - 40);
            string baseCtx = baseline.Substring(start, Math.Min(100, baseline.Length - start));
            string curCtx = current.Substring(start, Math.Min(100, current.Length - start));
            Fail(failList, $"{label} diff@{diffIdx}: before='{baseCtx}' vs after='{curCtx}'");
        }

        string jsonBefore = SnapshotGameStateJson(rm);
        Player? me = LocalContext.GetMe(state);
        int baselineDeckCount = me != null ? PileType.Deck.GetPile(me).Cards.Count : 0;

        // 1. MapNodePredictor ex-seed distribution checks
        Log.Info("[LiveVerify] TrainingMode 1/4: MapNodePredictor");
        Type predictorType = trainModeAsm.GetType("TrainMode.MapPredictor.MapNodePredictor")!;
        MethodInfo predictMethod = predictorType.GetMethod("Predict", AllStatic)!;

        List<MapPoint> allPoints = state.Map.GetAllMapPoints().ToList();
        MapPoint? unvisitedMonster = allPoints.FirstOrDefault(p => p.PointType == MapPointType.Monster && p.coord.row >= 0);
        MapPoint? unvisitedElite = allPoints.FirstOrDefault(p => p.PointType == MapPointType.Elite);
        MapPoint? unvisitedUnknown = allPoints.FirstOrDefault(p => p.PointType == MapPointType.Unknown);

        static double SumProbabilities(object distObj)
        {
            var enumerable = (System.Collections.IEnumerable)distObj;
            double sum = 0.0;
            PropertyInfo? probProp = null;
            foreach (object item in enumerable)
            {
                probProp ??= item.GetType().GetProperty("Probability", AllInst)!;
                sum += (double)probProp.GetValue(item)!;
            }
            return sum;
        }

        if (unvisitedMonster != null)
        {
            object res = predictMethod.Invoke(null, new object[] { state, unvisitedMonster })!;
            object mDist = res.GetType().GetProperty("MonsterDistribution", AllInst)!.GetValue(res)!;
            int count = ((System.Collections.ICollection)mDist).Count;
            double sum = SumProbabilities(mDist);
            if (count == 0 || Math.Abs(sum - 1.0) > 1e-3)
                Fail(failures, $"MapNodePredictor Monster dist invalid: count={count}, sum={sum:F5}");
        }
        if (unvisitedElite != null)
        {
            object res = predictMethod.Invoke(null, new object[] { state, unvisitedElite })!;
            object eDist = res.GetType().GetProperty("EliteDistribution", AllInst)!.GetValue(res)!;
            int count = ((System.Collections.ICollection)eDist).Count;
            double sum = SumProbabilities(eDist);
            if (count == 0 || Math.Abs(sum - 1.0) > 1e-3)
                Fail(failures, $"MapNodePredictor Elite dist invalid: count={count}, sum={sum:F5}");
        }
        if (unvisitedUnknown != null)
        {
            object res = predictMethod.Invoke(null, new object[] { state, unvisitedUnknown })!;
            object? uOdds = res.GetType().GetProperty("UnknownRoomOdds", AllInst)!.GetValue(res);
            if (uOdds == null)
            {
                Fail(failures, "MapNodePredictor UnknownRoomOdds was null for Unknown node");
            }
            else
            {
                double sum =
                    (double)uOdds.GetType().GetProperty("Event", AllInst)!.GetValue(uOdds)! +
                    (double)uOdds.GetType().GetProperty("Monster", AllInst)!.GetValue(uOdds)! +
                    (double)uOdds.GetType().GetProperty("Shop", AllInst)!.GetValue(uOdds)! +
                    (double)uOdds.GetType().GetProperty("Treasure", AllInst)!.GetValue(uOdds)! +
                    (double)uOdds.GetType().GetProperty("Elite", AllInst)!.GetValue(uOdds)!;
                if (Math.Abs(sum - 1.0) > 1e-3)
                    Fail(failures, $"MapNodePredictor UnknownRoomOdds sum={sum:F5} != 1.0");
            }
        }

        string jsonAfterPredict = SnapshotGameStateJson(rm);
        AssertJsonUnchanged(failures, jsonBefore, jsonAfterPredict, "MapNodePredictor");

        // 2. Detached Alt-Seed Combat Sandbox + Save Invariance
        Log.Info("[LiveVerify] TrainingMode 2/4: Detached alt-seed combat sandbox");
        Type scenarioType = trainModeAsm.GetType("TrainMode.Sandbox.SandboxScenario")!;
        Type roomKindEnum = trainModeAsm.GetType("TrainMode.Sandbox.SandboxRoomKind")!;
        Type mutKindEnum = trainModeAsm.GetType("TrainMode.Sandbox.HypotheticalMutationKind")!;
        Type mutType = trainModeAsm.GetType("TrainMode.Sandbox.HypotheticalMutation")!;
        Type runnerType = trainModeAsm.GetType("TrainMode.Sandbox.DetachedSandboxRunner")!;
        Type sessionType = trainModeAsm.GetType("TrainMode.Sandbox.SandboxSession")!;

        MethodInfo runSandboxAsync = runnerType.GetMethod("RunAsync", AllStatic)!;
        PropertyInfo isInSandboxProp = sessionType.GetProperty("IsInSandbox", AllStatic)!;
        MethodInfo notifyEndedEarly = sessionType.GetMethod("NotifyEndedEarly", AllStatic)!;

        EncounterModel firstWeak = state.Act.CanonicalInstance.AllWeakEncounters.First().CanonicalInstance;
        object combatScenario = Activator.CreateInstance(scenarioType)!;
        scenarioType.GetProperty("RoomKind")!.SetValue(combatScenario, Enum.Parse(roomKindEnum, "Combat"));
        scenarioType.GetProperty("CanonicalEncounter")!.SetValue(combatScenario, firstWeak);
        scenarioType.GetProperty("AltSeed")!.SetValue(combatScenario, "LIVEALT001");
        scenarioType.GetProperty("CandidateLabel")!.SetValue(combatScenario, "Alt Test");
        scenarioType.GetProperty("TargetName")!.SetValue(combatScenario, "LiveVerify Weak Combat");

        var sandboxTask = (Task)runSandboxAsync.Invoke(null, new[] { combatScenario })!;
        bool sawSandboxCombat = false;
        string? observedSandboxSeed = null;
        for (int i = 0; i < 120 && !sandboxTask.IsCompleted; i++)
        {
            await Task.Delay(100);
            if ((bool)isInSandboxProp.GetValue(null)! && CombatManager.Instance.IsInProgress)
            {
                sawSandboxCombat = true;
                var sbState = rmStateField.GetValue(RunManager.Instance) as RunState;
                observedSandboxSeed = sbState?.Rng.StringSeed;
                notifyEndedEarly.Invoke(null, null);
                break;
            }
        }
        for (int i = 0; i < 100 && !sandboxTask.IsCompleted; i++)
            await Task.Delay(100);

        if (!sandboxTask.IsCompleted)
            Fail(failures, "Detached alt-seed sandbox did not complete after NotifyEndedEarly");
        else
        {
            await sandboxTask;
            object summary = sandboxTask.GetType().GetProperty("Result")!.GetValue(sandboxTask)!;
            string summarySeed = (string)summary.GetType().GetProperty("AltSeed")!.GetValue(summary)!;
            if (!sawSandboxCombat || observedSandboxSeed != "LIVEALT001" || summarySeed != "LIVEALT001")
                Fail(failures, $"Alt-seed sandbox check failed (saw={sawSandboxCombat}, activeSeed={observedSandboxSeed}, summarySeed={summarySeed})");
        }
        if ((bool)isInSandboxProp.GetValue(null)!)
            Fail(failures, "SandboxSession.IsInSandbox still true after Restore");

        string jsonAfterSandbox = SnapshotGameStateJson(rm);
        AssertJsonUnchanged(failures, jsonBefore, jsonAfterSandbox, "Detached alt-seed combat");

        // 3. What-If +Card Boss Sandbox + Save Invariance
        Log.Info("[LiveVerify] TrainingMode 3/4: What-If +Card Boss sandbox");
        CardModel addCard = ModelDb.AllCards.First().CanonicalInstance;
        object mut = Activator.CreateInstance(
            mutType,
            new object?[] { Enum.Parse(mutKindEnum, "AddCard"), "What-If Card", addCard, false, -1, null, null, 0 })!;
        Array mutArray = Array.CreateInstance(mutType, 1);
        mutArray.SetValue(mut, 0);

        EncounterModel bossEnc = state.Act.BossEncounter.CanonicalInstance;
        object whatIfScenario = Activator.CreateInstance(scenarioType)!;
        scenarioType.GetProperty("RoomKind")!.SetValue(whatIfScenario, Enum.Parse(roomKindEnum, "Combat"));
        scenarioType.GetProperty("CanonicalEncounter")!.SetValue(whatIfScenario, bossEnc);
        scenarioType.GetProperty("AltSeed")!.SetValue(whatIfScenario, "LIVEWHATIF1");
        scenarioType.GetProperty("CandidateLabel")!.SetValue(whatIfScenario, "+1 Card");
        scenarioType.GetProperty("TargetName")!.SetValue(whatIfScenario, "Boss What-If");
        scenarioType.GetProperty("Mutations")!.SetValue(whatIfScenario, mutArray);

        var whatIfTask = (Task)runSandboxAsync.Invoke(null, new[] { whatIfScenario })!;
        int? observedWhatIfDeckCount = null;
        for (int i = 0; i < 120 && !whatIfTask.IsCompleted; i++)
        {
            await Task.Delay(100);
            if ((bool)isInSandboxProp.GetValue(null)! && CombatManager.Instance.IsInProgress)
            {
                var sbState = rmStateField.GetValue(RunManager.Instance) as RunState;
                Player? sbMe = sbState != null ? LocalContext.GetMe(sbState) : null;
                if (sbMe != null)
                    observedWhatIfDeckCount = PileType.Deck.GetPile(sbMe).Cards.Count;
                notifyEndedEarly.Invoke(null, null);
                break;
            }
        }
        for (int i = 0; i < 100 && !whatIfTask.IsCompleted; i++)
            await Task.Delay(100);

        if (!whatIfTask.IsCompleted)
            Fail(failures, "What-If Boss sandbox did not complete");
        else
        {
            await whatIfTask;
            if (observedWhatIfDeckCount != baselineDeckCount + 1)
                Fail(failures, $"What-If +Card deck count expected {baselineDeckCount + 1}, got {observedWhatIfDeckCount}");
        }

        string jsonAfterWhatIf = SnapshotGameStateJson(rm);
        AssertJsonUnchanged(failures, jsonBefore, jsonAfterWhatIf, "What-If Boss simulation");

        // 4. Combat Staging pre-RNG interception check
        Log.Info("[LiveVerify] TrainingMode 4/4: Combat staging pre-RNG interception");
        Type stagingType = trainModeAsm.GetType("TrainMode.Staging.StagingController")!;
        MethodInfo getActiveScreen = stagingType.GetMethod("GetActiveScreenForTest", AllStatic)!;
        MethodInfo confirmEnterReal = stagingType.GetMethod("ConfirmEnterRealForTest", AllStatic)!;

        EncounterModel mutWeak = firstWeak.ToMutable();
        var combatRoom = new CombatRoom(mutWeak, state);
        Task enterTask = rm.EnterRoom(combatRoom);

        bool stagedBeforeRng = false;
        for (int i = 0; i < 80 && !enterTask.IsCompleted; i++)
        {
            await Task.Delay(100);
            if (getActiveScreen.Invoke(null, null) != null)
            {
                stagedBeforeRng = !mutWeak.HaveMonstersBeenGenerated;
                if (!stagedBeforeRng)
                    Fail(failures, "Monsters were already generated BEFORE Enter Real Room was clicked!");
                AssertJsonUnchanged(failures, jsonBefore, SnapshotGameStateJson(rm), "Parked on NStagingScreen");
                await AwaitFrames(mapScreen, 2);
                confirmEnterReal.Invoke(null, null);
                break;
            }
        }

        for (int i = 0; i < 100 && !enterTask.IsCompleted; i++)
            await Task.Delay(100);

        if (!stagedBeforeRng)
            Fail(failures, "Staging screen did not intercept CombatRoom before monster RNG");
        else if (!enterTask.IsCompleted)
            Fail(failures, "Real CombatRoom entry timed out after ConfirmEnterRealForTest");
        else
        {
            await enterTask;
            if (!mutWeak.HaveMonstersBeenGenerated)
                Fail(failures, "Monsters were not generated even after confirming Enter Real Room");
        }

        Log.Info("[LiveVerify] TrainingMode checks passed");
    }

    private static List<Line2D> GetAllLines(NMapDrawings drawings)
    {
        var lines = new List<Line2D>();
        foreach (Node child in drawings.GetChildren())
        {
            SubViewport? vp = child.GetNodeOrNull<SubViewport>("DrawViewport");
            if (vp == null) continue;
            lines.AddRange(vp.GetChildren().OfType<Line2D>());
        }
        return lines;
    }

    private static float MaxPolylineErrorPx(Vector2[] linePoints, int startIndex, Transform2D gt, IReadOnlyList<Vector2> targetPts)
    {
        float maxDist = 0f;
        for (int i = startIndex; i < linePoints.Length; i++)
        {
            Vector2 screenPt = gt * (linePoints[i] * 2f);
            float best = float.PositiveInfinity;
            for (int j = 0; j < targetPts.Count - 1; j++)
            {
                Vector2 closest = Geometry2D.GetClosestPointToSegment(screenPt, targetPts[j], targetPts[j + 1]);
                float d = screenPt.DistanceTo(closest);
                if (d < best) best = d;
            }
            if (best > maxDist) maxDist = best;
        }
        return maxDist;
    }
}

[HarmonyPatch(typeof(NMainMenu), "_Ready")]
internal static class LiveVerify_MainMenu_Patch
{
    private static void Postfix(NMainMenu __instance) => LiveVerifyMod.OnMainMenuReady(__instance);
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SaveRun), new[] { typeof(AbstractRoom), typeof(bool) })]
internal static class LiveVerify_SaveRun_Patch
{
    private static bool Prefix(ref Task __result)
    {
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SaveProgressFile))]
internal static class LiveVerify_SaveProgressFile_Patch
{
    private static bool Prefix() => false;
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SavePrefsFile))]
internal static class LiveVerify_SavePrefsFile_Patch
{
    private static bool Prefix() => false;
}

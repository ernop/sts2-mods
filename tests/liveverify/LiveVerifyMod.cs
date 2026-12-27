using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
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
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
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
    internal static int LogoAnimationCreatedCount;
    internal static ShowcaseConfig? ActiveShowcaseConfig { get; private set; }
    internal static bool BellboundVerifyActive =>
        string.Equals(System.Environment.GetEnvironmentVariable("LIVEVERIFY_BELLBOUND"), "1", StringComparison.Ordinal);
    internal static bool ShowcaseNoSaveActive => ActiveShowcaseConfig != null || BellboundVerifyActive;

    public static void Init()
    {
        string? asmDir = Path.GetDirectoryName(typeof(LiveVerifyMod).Assembly.Location);
        string? showcasePath = asmDir != null ? Path.Combine(asmDir, "liveverify_showcase.json") : null;
        if (showcasePath != null && File.Exists(showcasePath))
        {
            ActiveShowcaseConfig = JsonSerializer.Deserialize<ShowcaseConfig>(
                File.ReadAllText(showcasePath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            Log.Info($"[LiveVerify] Showcase mode armed: mode={ActiveShowcaseConfig?.Mode}, save={ActiveShowcaseConfig?.SavePath}");
        }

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
        // Background display throttling can stall the frame-driven asset queue.
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        var ctx = new LiveVerifyContext();
        List<string> failures = ctx.Failures;
        try
        {
            Assembly? trainModeAsm = AppDomain.CurrentDomain
                .GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "trainmode", StringComparison.OrdinalIgnoreCase));

            if (ActiveShowcaseConfig != null)
            {
                if (trainModeAsm == null)
                    Fail(failures, "TrainingMode assembly not loaded in showcase mode");
                else
                    await TrainModeShowcaseScenario.RunAsync(ctx, menu, ActiveShowcaseConfig, trainModeAsm);
                return;
            }

            if (BellboundVerifyActive)
            {
                Assembly? bellboundAsm = AppDomain.CurrentDomain
                    .GetAssemblies()
                    .FirstOrDefault(a => string.Equals(a.GetName().Name, "bellbound", StringComparison.OrdinalIgnoreCase));
                if (bellboundAsm == null)
                    Fail(failures, "Bellbound assembly not loaded in LIVEVERIFY_BELLBOUND mode");
                else
                    await BellboundLiveScenario.RunAsync(ctx, menu, bellboundAsm);
                return;
            }

            await StartEphemeralRunAsync(menu, ctx, trainModeAsm);
            NMapScreen? mapScreen = await WaitForMapScreenAsync(failures);
            if (mapScreen != null)
            {
                await RunFlatMapChecksAsync(mapScreen, failures);
                await RunDeckViewChecksAsync(mapScreen, failures);
                await RunSettingsChecksAsync(mapScreen, failures, trainModeAsm);
                if (trainModeAsm != null)
                    await TrainModeLiveScenario.RunAsync(ctx, mapScreen, trainModeAsm);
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

    private static async Task StartEphemeralRunAsync(NMainMenu menu, LiveVerifyContext ctx, Assembly? trainModeAsm)
    {
        var failures = ctx.Failures;
        ulong fadeStartMsec = Time.GetTicksMsec();
        for (int i = 0; i < 100 && (NGame.Instance?.Transition?.InTransition ?? false); i++)
            await Task.Delay(50);
        ulong fadeElapsedMsec = Time.GetTicksMsec() - fadeStartMsec;

        Assembly? playFastAsm = AppDomain.CurrentDomain
            .GetAssemblies()
            .FirstOrDefault(a => string.Equals(a.GetName().Name, "playfast", StringComparison.OrdinalIgnoreCase));
        if (playFastAsm != null)
        {
            const BindingFlags allStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            bool pfEnabled = (bool)(playFastAsm.GetType("PlayFast.ModRuntime")?.GetProperty("Enabled", allStatic)?.GetValue(null) ?? false);
            bool pfFastRooms = (bool)(playFastAsm.GetType("PlayFast.PlayFastConfig")?.GetProperty("FastRooms", allStatic)?.GetValue(null) ?? false);
            if (pfEnabled && pfFastRooms)
            {
                if (LogoAnimationCreatedCount != 0)
                    Fail(failures, $"PlayFast FastRooms did not skip intro logo (NLogoAnimation.Create called {LogoAnimationCreatedCount} time(s))");
                else
                    Log.Info($"[LiveVerify] Verified PlayFast skipped startup intro logo (main-menu transition cleared in {fadeElapsedMsec}ms)");
                if (fadeElapsedMsec > 1000)
                    Fail(failures, $"PlayFast startup main-menu fade took {fadeElapsedMsec}ms (>1000ms; vanilla is 2000ms)");
            }
        }

        if (!GodotObject.IsInstanceValid(menu))
        {
            Fail(failures, "NMainMenu freed before starting ephemeral run");
            return;
        }

        await AwaitFrames(menu, 10);
        if (trainModeAsm != null)
        {
            // Common assets share the frame-driven queue with the first history combat.
            while (NAssetLoader.Instance.IsProcessing())
                await AwaitFrames(menu, 1);
            await TrainSimulatorChecks.VerifyHistoryAsync(ctx, trainModeAsm, menu);
            var select = menu.SubmenuStack.GetSubmenuType<NCharacterSelectScreen>();
            select.InitializeSingleplayer();
            menu.SubmenuStack.Push(select);
            await AwaitFrames(menu, 4);
            var toggle = select.GetNode<Button>("TrainModeStatsModeCharSelectToggle");
            ctx.ClickButton(toggle, "Character Select Stats Mode");
            await AwaitFrames(menu, 3);
            var setup = (Control)NModalContainer.Instance!.OpenModal!;
            ctx.AssertActiveScreen(s => ReferenceEquals(s, setup), "Character Select Stats setup");
            var vanilla = LiveVerifyContext.FindVisibleButtonByName(setup, "TrainModeStatsVanillaButton")!;
            vanilla.GrabFocus();
            ctx.Assert(vanilla.HasFocus(), "Character Select setup cannot receive focus");
            // The menu and its modal share a canvas layer. Let Godot hit-test the button.
            Vector2 point = vanilla.GetGlobalRect().GetCenter();
            foreach (bool pressed in new[] { true, false })
                vanilla.GetViewport().PushInput(new InputEventMouseButton
                {
                    ButtonIndex = MouseButton.Left, Pressed = pressed, Position = point, GlobalPosition = point,
                }, inLocalCoords: true);
            await AwaitFrames(menu, 2);
            ctx.Assert(NModalContainer.Instance.OpenModal == null, "Character Select setup stayed open");
            menu.SubmenuStack.Pop();
            await AwaitFrames(menu, 4);
        }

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

        // Floor 1 Neow (AncientEventModel) must enter directly without opening NStagingScreen.
        MethodInfo? getActiveScreen = trainModeAsm?.GetType("TrainMode.Staging.StagingController")?.GetMethod("GetActiveScreenForTest", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        MethodInfo? confirmEnterReal = trainModeAsm?.GetType("TrainMode.Staging.StagingController")?.GetMethod("ConfirmEnterRealForTest", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        bool unexpectedNeowStage = false;
        for (int i = 0; i < 900 && !startTask.IsCompleted; i++)
        {
            if (getActiveScreen != null && getActiveScreen.Invoke(null, null) != null)
            {
                if (!unexpectedNeowStage)
                {
                    unexpectedNeowStage = true;
                    Fail(failures, "Floor 1 Neow (AncientEventModel) opened NStagingScreen instead of entering directly");
                }
                await AwaitFrames(game, 2);
                confirmEnterReal?.Invoke(null, null);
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
        // Deliver the synthetic stroke before physical pointer events can interleave.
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
        // Deliver the synthetic stroke before physical pointer events can interleave.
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

            Control? expectedBottomTarget = grid.FocusedControlFromTopBar;
            foreach (string sf in sorterFields)
            {
                var btn = AccessTools.Field(typeof(NDeckViewScreen), sf)!.GetValue(deckScreen) as NCardViewSortButton;
                if (btn == null) continue;
                NodePath expectedBottom = expectedBottomTarget != null ? expectedBottomTarget.GetPath() : btn.GetPath();
                if (btn.FocusNeighborBottom != expectedBottom)
                    Fail(failures, $"Sort button {sf} FocusNeighborBottom='{btn.FocusNeighborBottom}' != expected '{expectedBottom}' (UpdateSorterToGridNavigation missing)");
            }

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
                    "TrainModeMajorFights",
                    "TrainModeStageEvents",
                    "TrainModeWhatIf",
                    "TrainModeMapPredictor",
                    "TrainModeMonsterGraph",
                    "TrainModeRefight",
                };
                foreach (string rowName in tmRows)
                {
                    Control? row = content.GetNodeOrNull<Control>(rowName);
                    if (row == null || !row.Visible)
                        Fail(failures, $"Training Mode settings row missing or hidden: {rowName}");
                }
                Control? acceptRow = content.GetNodeOrNull<Control>("TrainModeAcceptRefight");
                if (acceptRow != null)
                    Fail(failures, "Practice must not expose an option to replace the real outcome");
            }
            Log.Info("[LiveVerify] Verified Settings -> General rows");
        }

        NCapstoneContainer.Instance?.Close();
        await AwaitFrames(contextNode, 8);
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
[HarmonyPriority(Priority.First)]
internal static class LiveVerify_SaveRun_Patch
{
    private static bool Prefix(ref Task __result)
    {
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SaveProgressFile))]
[HarmonyPriority(Priority.First)]
internal static class LiveVerify_SaveProgressFile_Patch
{
    private static bool Prefix() => false;
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SavePrefsFile))]
[HarmonyPriority(Priority.First)]
internal static class LiveVerify_SavePrefsFile_Patch
{
    private static bool Prefix() => false;
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.IncrementNumReloads))]
[HarmonyPriority(Priority.First)]
internal static class LiveVerify_IncrementNumReloads_Patch
{
    private static bool Prefix(ref Task __result)
    {
        if (!LiveVerifyMod.ShowcaseNoSaveActive) return true;
        __result = Task.CompletedTask;
        return false;
    }
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.UpdateProgressAfterCombatWon))]
[HarmonyPriority(Priority.First)]
internal static class LiveVerify_UpdateProgressAfterCombatWon_Patch
{
    private static bool Prefix() => !LiveVerifyMod.ShowcaseNoSaveActive;
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.DeleteCurrentRun))]
[HarmonyPriority(Priority.First)]
internal static class LiveVerify_DeleteCurrentRun_Patch
{
    private static bool Prefix() => !LiveVerifyMod.ShowcaseNoSaveActive;
}

[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SaveRunHistory))]
[HarmonyPriority(Priority.First)]
internal static class LiveVerify_SaveRunHistory_Patch
{
    private static bool Prefix() => !LiveVerifyMod.ShowcaseNoSaveActive;
}

[HarmonyPatch(typeof(RunManager), "WriteReplay")]
[HarmonyPriority(Priority.First)]
internal static class LiveVerify_WriteReplay_Patch
{
    private static bool Prefix() => !LiveVerifyMod.ShowcaseNoSaveActive;
}

[HarmonyPatch(typeof(NLogoAnimation), nameof(NLogoAnimation.Create))]
internal static class LiveVerify_LogoAnimationCreate_Patch
{
    private static void Postfix() => LiveVerifyMod.LogoAnimationCreatedCount++;
}

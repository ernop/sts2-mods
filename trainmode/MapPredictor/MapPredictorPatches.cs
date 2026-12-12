using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Sandbox;

namespace TrainMode.MapPredictor;

internal static class MapPredictorHost
{
    private const string WiredMetaKey = "TrainModeHoverWired";

    private static NMapNodePredictorPanel? _panel;

    static MapPredictorHost()
    {
        ModRuntime.Disabled += Hide;
    }

    internal static void AttachToScreen(NMapScreen screen)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox)
            return;

        try
        {
            if (_panel != null && GodotObject.IsInstanceValid(_panel))
                _panel.QueueFree();

            _panel = new NMapNodePredictorPanel();
            screen.AddChild(_panel);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable("MapPredictorHost.AttachToScreen", ex);
        }
    }

    internal static void WirePointSignals(NMapPoint point)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox)
            return;

        try
        {
            if (point.HasMeta(WiredMetaKey))
                return;
            point.SetMeta(WiredMetaKey, true);

            point.MouseEntered += () => OnPointHovered(point);
            point.MouseExited += () => OnPointUnhovered(point);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable("MapPredictorHost.WirePointSignals", ex);
        }
    }

    internal static void OnPointHovered(NMapPoint point)
    {
        if (!ModRuntime.Enabled || !TrainModeConfig.MapHoverPredictorEnabled || SandboxSession.IsInSandbox)
            return;
        if (_panel == null || !GodotObject.IsInstanceValid(_panel))
            return;
        if (NMapScreen.Instance == null || !NMapScreen.Instance.IsOpen || NMapScreen.Instance.IsTraveling)
            return;

        try
        {
            RunState? state = RunManager.Instance?.DebugOnlyGetState();
            if (state == null || point.Point == null)
                return;

            // Leave visited non-current nodes exclusively to vanilla NMapPointHistoryHoverTip.
            if (point.State == MapPointState.Traveled && state.CurrentMapCoord != point.Point.coord)
            {
                _panel.HideIfCoord(point.Point.coord);
                return;
            }

            // Focus and MouseEntered can both fire on the same hover.
            if (_panel.IsShowing(point.Point.coord)) return;
            MapPredictionResult result = MapNodePredictor.Predict(state, point.Point);
            _panel.ShowPrediction(point, result);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable("MapPredictorHost.OnPointHovered", ex);
        }
    }

    internal static void OnPointUnhovered(NMapPoint point)
    {
        if (_panel == null || !GodotObject.IsInstanceValid(_panel) || point.Point == null)
            return;
        _panel.HideIfCoord(point.Point.coord);
    }

    internal static void Hide()
    {
        if (_panel != null && GodotObject.IsInstanceValid(_panel))
            _panel.HideAll();
    }
}

[HarmonyPatch(typeof(NMapScreen), "_Ready")]
internal static class NMapScreen_Ready_PredictorPatch
{
    private static void Postfix(NMapScreen __instance)
    {
        MapPredictorHost.AttachToScreen(__instance);
    }
}

[HarmonyPatch(typeof(NMapScreen), "Close")]
internal static class NMapScreen_Close_PredictorPatch
{
    private static void Postfix()
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox)
            return;
        MapPredictorHost.Hide();
    }
}

[HarmonyPatch(typeof(NMapPoint), "ConnectSignals")]
internal static class NMapPoint_ConnectSignals_PredictorPatch
{
    private static void Postfix(NMapPoint __instance)
    {
        MapPredictorHost.WirePointSignals(__instance);
    }
}

[HarmonyPatch(typeof(NMapPoint), "OnFocus")]
internal static class NMapPoint_OnFocus_PredictorPatch
{
    private static void Postfix(NMapPoint __instance)
    {
        MapPredictorHost.OnPointHovered(__instance);
    }
}

[HarmonyPatch(typeof(NMapPoint), "OnUnfocus")]
internal static class NMapPoint_OnUnfocus_PredictorPatch
{
    private static void Postfix(NMapPoint __instance)
    {
        MapPredictorHost.OnPointUnhovered(__instance);
    }
}

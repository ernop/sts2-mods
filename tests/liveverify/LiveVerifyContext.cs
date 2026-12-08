using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace LiveVerify;

/// <summary>
/// Reusable project-level verification context for live STS2 mods. Provides frame-synced waits,
/// button interaction helpers, ActiveScreenContext checks, scene-tree occlusion/CanvasLayer
/// assertions, normalized save-state invariance checks, and optional screenshot capture.
/// </summary>
internal sealed class LiveVerifyContext
{
    internal readonly List<string> Failures = new();

    internal void LogInfo(string message) => Log.Info($"[LiveVerify] {message}");

    internal void Fail(string message)
    {
        Failures.Add(message);
        Log.Error($"[LiveVerify] FAIL: {message}");
    }

    internal bool Assert(bool condition, string failureMessage)
    {
        if (!condition)
            Fail(failureMessage);
        return condition;
    }

    internal static async Task AwaitFrames(Node node, int count)
    {
        SceneTree? tree = node.GetTree();
        if (tree == null) return;
        for (int i = 0; i < count; i++)
            await node.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    internal async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs, string description)
    {
        int waited = 0;
        const int stepMs = 50;
        while (waited < timeoutMs)
        {
            if (predicate())
                return true;
            await Task.Delay(stepMs);
            waited += stepMs;
        }
        if (predicate())
            return true;
        Fail($"Timed out after {timeoutMs}ms waiting for: {description}");
        return false;
    }

    internal static Control? FindControlByName(Node? root, string name)
    {
        if (root == null || !GodotObject.IsInstanceValid(root))
            return null;
        if (root is Control c && string.Equals(c.Name.ToString(), name, StringComparison.Ordinal))
            return c;
        foreach (Node child in root.GetChildren())
        {
            Control? hit = FindControlByName(child, name);
            if (hit != null) return hit;
        }
        return null;
    }

    internal static Button? FindVisibleButtonByName(Node? root, string name) =>
        FindControlByName(root, name) as Button is { } btn && GodotObject.IsInstanceValid(btn) && btn.Visible
            ? btn
            : null;

    internal bool ClickButton(Button? btn, string label)
    {
        if (btn == null || !GodotObject.IsInstanceValid(btn) || !btn.IsVisibleInTree() || btn.Disabled)
        {
            Fail($"Cannot click button '{label}' (null/hidden/disabled)");
            return false;
        }
        btn.EmitSignal(BaseButton.SignalName.Pressed);
        return true;
    }

    internal bool AssertActiveScreen(Func<IScreenContext?, bool> predicate, string label)
    {
        IScreenContext? current = ActiveScreenContext.Instance.GetCurrentScreen();
        if (!predicate(current))
        {
            Fail($"ActiveScreenContext mismatch for {label}: got {current?.GetType().Name ?? "null"}");
            return false;
        }
        if (current?.DefaultFocusedControl == null || !GodotObject.IsInstanceValid(current.DefaultFocusedControl))
        {
            Fail($"ActiveScreenContext '{current?.GetType().Name}' has null/invalid DefaultFocusedControl ({label})");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Walks the entire SceneTree (descending even under hidden Controls so broken CanvasLayers
    /// are caught!) and fails if any visible blocking Control outside expectedOwnerRoot covers
    /// screenPoint at layer >= expectedOwnerLayer.
    /// </summary>
    internal bool AssertNotOccludedAt(Vector2 screenPoint, Node expectedOwnerRoot, string label)
    {
        SceneTree? tree = expectedOwnerRoot.GetTree();
        Window? root = tree?.Root;
        if (root == null)
        {
            Fail($"SceneTree.Root is null during occlusion check ({label})");
            return false;
        }

        int expectedLayer = GetEffectiveCanvasLayer(expectedOwnerRoot);
        var occluders = new List<string>();

        void Scan(Node node, int layer, bool hiddenByItem)
        {
            if (!GodotObject.IsInstanceValid(node))
                return;

            if (node is CanvasLayer cl)
            {
                if (!cl.Visible) return;
                // CanvasLayer resets Control visibility inheritance in Godot 4!
                foreach (Node ch in cl.GetChildren())
                    Scan(ch, cl.Layer, false);
                return;
            }

            bool nextHidden = hiddenByItem;
            bool isTransitionBlocker = node is MegaCrit.Sts2.Core.Nodes.NTransition;
            if (node is CanvasItem ci)
            {
                if (!ci.Visible || (!isTransitionBlocker && ci.Modulate.A < 0.05f))
                    nextHidden = true;
            }

            if (!nextHidden && node is Control ctrl)
            {
                bool isAllowedRelationship = ctrl == expectedOwnerRoot
                    || expectedOwnerRoot.IsAncestorOf(ctrl)
                    || ctrl.IsAncestorOf(expectedOwnerRoot);

                if (!isAllowedRelationship && layer >= expectedLayer && ctrl.MouseFilter == Control.MouseFilterEnum.Stop)
                {
                    float selfAlpha = ctrl is ColorRect rect ? rect.Color.A : 1f;
                    if ((isTransitionBlocker || selfAlpha * ctrl.Modulate.A > 0.05f) && ctrl.GetGlobalRect().HasPoint(screenPoint))
                    {
                        string extra = ctrl is MegaCrit.Sts2.Core.Nodes.NTransition trans
                            ? $" [InTransition={trans.InTransition}, MouseFilter={trans.MouseFilter}]"
                            : "";
                        occluders.Add($"layer={layer} {ctrl.GetPath()} ({ctrl.GetType().Name}){extra}");
                    }
                }
            }

            foreach (Node ch in node.GetChildren())
                Scan(ch, layer, nextHidden);
        }

        foreach (Node ch in root.GetChildren())
            Scan(ch, 0, false);

        if (occluders.Count > 0)
        {
            Fail($"Viewport point {screenPoint} occluded during {label} by: {string.Join("; ", occluders)}");
            return false;
        }
        return true;
    }

    private static int GetEffectiveCanvasLayer(Node node)
    {
        Node? cur = node;
        while (cur != null)
        {
            if (cur is CanvasLayer cl)
                return cl.Layer;
            cur = cur.GetParent();
        }
        return 0;
    }

    internal static string SnapshotGameStateJson(RunManager runManager)
    {
        SerializableRun save = runManager.ToSave(null);
        save.SaveTime = 0;
        save.RunTime = 0;
        return SaveManager.ToJson(save);
    }

    internal void AssertGameStateUnchanged(RunManager runManager, string baselineJson, string label)
    {
        string current = SnapshotGameStateJson(runManager);
        if (string.Equals(baselineJson, current, StringComparison.Ordinal))
            return;

        int minLen = Math.Min(baselineJson.Length, current.Length);
        int diffIdx = 0;
        while (diffIdx < minLen && baselineJson[diffIdx] == current[diffIdx])
            diffIdx++;

        int start = Math.Max(0, diffIdx - 40);
        string baseCtx = baselineJson.Substring(start, Math.Min(100, baselineJson.Length - start));
        string curCtx = current.Substring(start, Math.Min(100, current.Length - start));
        Fail($"{label} mutated real RunState save diff@{diffIdx}: before='{baseCtx}' vs after='{curCtx}'");
    }

    internal void SaveDebugScreenshot(Node anyNode, string tag)
    {
        string? dir = System.Environment.GetEnvironmentVariable("LIVEVERIFY_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) return;

        try
        {
            Image? img = anyNode.GetViewport()?.GetTexture()?.GetImage();
            if (img == null) return;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"{tag}.png");
            img.SavePng(path);
            LogInfo($"Saved screenshot: {path}");
        }
        catch (Exception ex)
        {
            LogInfo($"WARNING: screenshot '{tag}' skipped: {ex.Message}");
        }
    }
}

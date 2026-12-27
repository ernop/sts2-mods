using System;
using System.Collections.Generic;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;

namespace TrainMode;

/// <summary>
/// Injects Training Mode's four toggles into STS2's built-in Settings -> General panel
/// using native NTickbox and HoverTip controls (works in both Main Menu and pause settings).
/// </summary>
internal static class TrainModeSettings
{
    private const string AddedMeta = "trainmode_settings_added";
    private const string SettingsTickboxScenePath = "res://scenes/screens/settings_tickbox.tscn";
    private static readonly Color DividerColor = new(0.909804f, 0.862745f, 0.745098f, 0.25098f);

    private static readonly MethodInfo PanelRefreshSizeMethod = Reflect.Method(typeof(NSettingsPanel), "RefreshSize", Type.EmptyTypes);
    private static readonly MethodInfo PanelUpdateNavMethod = Reflect.Method(typeof(NSettingsPanel), "UpdateNavigation", Type.EmptyTypes);
    private static readonly MethodInfo HoverTipTitleSetter = Reflect.PropertySetter(typeof(HoverTip), "Title");
    private static readonly MethodInfo HoverTipDescriptionSetter = Reflect.PropertySetter(typeof(HoverTip), "Description");

    private sealed class InjectedSettings
    {
        public readonly NSettingsPanel Panel;
        public readonly List<Control> Nodes = new();
        public NTickbox? StagingTickbox;
        public NTickbox? MajorFightsTickbox;
        public NTickbox? StageEventsTickbox;
        public NTickbox? WhatIfTickbox;
        public NTickbox? PredictorTickbox;
        public NTickbox? MonsterGraphTickbox;
        public NTickbox? RefightTickbox;
        public NTickbox? StatsModeTickbox;
        public NTickbox? StatsCompactTickbox;

        public InjectedSettings(NSettingsPanel panel) => Panel = panel;
    }

    private static readonly List<InjectedSettings> Live = new();

    static TrainModeSettings()
    {
        TrainModeConfig.Changed += SyncAllTickboxes;
        ModRuntime.Disabled += CleanupAll;
    }

    internal static void Inject(NSettingsScreen screen)
    {
        if (screen.HasMeta(AddedMeta))
            return;
        screen.SetMeta(AddedMeta, true);

        NSettingsPanel? generalPanel = screen.GetNodeOrNull<NSettingsPanel>("%GeneralSettings");
        VBoxContainer? content = generalPanel?.Content;
        if (generalPanel == null || content == null)
        {
            Log.Info("[TrainingMode] WARNING: could not find %GeneralSettings panel; settings rows skipped");
            return;
        }

        Control? templateRow = content.GetNodeOrNull<Control>("FastMode")
                            ?? content.GetNodeOrNull<Control>("TextEffects")
                            ?? content.GetNodeOrNull<Control>("ShowHandCardCount");
        MegaRichTextLabel? templateLabel = templateRow?.GetNodeOrNull<MegaRichTextLabel>("Label");
        PackedScene? tickboxScene = GD.Load<PackedScene>(SettingsTickboxScenePath);
        if (templateLabel == null || tickboxScene == null)
        {
            Log.Info("[TrainingMode] WARNING: missing vanilla settings row template or tickbox scene; settings rows skipped");
            return;
        }

        var record = new InjectedSettings(generalPanel);

        // Anchor after PlayFastRooms if present, otherwise after templateRow.
        Control? anchorRow = content.GetNodeOrNull<Control>("PlayFastRooms") ?? templateRow;
        int insertIndex = anchorRow != null && anchorRow.GetParent() == content
            ? anchorRow.GetIndex() + 1
            : content.GetChildCount();

        record.StagingTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "TrainModeStaging",
            rowLabel: "Training Mode: Room Staging",
            tipTitle: "Training Mode — Room Staging",
            tipDescription: "Pause before fights to check guides or practice on fresh seeds.",
            getValue: () => TrainModeConfig.RoomStagingEnabled,
            setValue: v => TrainModeConfig.RoomStagingEnabled = v);

        record.MajorFightsTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "TrainModeMajorFights",
            rowLabel: "Training Mode: Stage only elites and bosses",
            tipTitle: "Pause before elites and bosses",
            tipDescription: "Skip staging prompts for normal fights.",
            getValue: () => TrainModeConfig.MajorFightsOnly,
            setValue: v => TrainModeConfig.MajorFightsOnly = v);

        record.StageEventsTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "TrainModeStageEvents",
            rowLabel: "Training Mode: Stage ? events",
            tipTitle: "Stage ? events",
            tipDescription: "Also pause before regular ? events to view guides or practice on fresh seeds.",
            getValue: () => TrainModeConfig.StageEvents,
            setValue: v => TrainModeConfig.StageEvents = v);

        record.WhatIfTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "TrainModeWhatIf",
            rowLabel: "Training Mode: What-If Simulator",
            tipTitle: "Training Mode — What-If Simulator",
            tipDescription: "Adds Simulate Fight to decision screens so you can test choices against upcoming fights.",
            getValue: () => TrainModeConfig.WhatIfSimEnabled,
            setValue: v => TrainModeConfig.WhatIfSimEnabled = v);

        record.PredictorTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "TrainModeMapPredictor",
            rowLabel: "Training Mode: Map Hover Predictor",
            tipTitle: "Training Mode — Map Estimates",
            tipDescription: "Shows room odds on map hover from public pools.",
            getValue: () => TrainModeConfig.MapHoverPredictorEnabled,
            setValue: v => TrainModeConfig.MapHoverPredictorEnabled = v);

        record.MonsterGraphTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "TrainModeMonsterGraph",
            rowLabel: "Training Mode: Combat Monster Graph",
            tipTitle: "Training Mode — Monster Behavior Graph",
            tipDescription: "Shows a monster's move pattern and odds on hover.",
            getValue: () => TrainModeConfig.MonsterHoverGraphEnabled,
            setValue: v => TrainModeConfig.MonsterHoverGraphEnabled = v);

        record.RefightTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "TrainModeRefight",
            rowLabel: "Training Mode: Post-Fight Refight",
            tipTitle: "Training Mode — Post-Fight Refight",
            tipDescription: "Replay a completed fight on its original seed or a fresh one.",
            getValue: () => TrainModeConfig.PostFightRefightEnabled,
            setValue: v => TrainModeConfig.PostFightRefightEnabled = v);

        record.StatsModeTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "TrainModeStatsMode",
            rowLabel: "Training Mode: Stats Mode setup",
            tipTitle: "Training Mode — Stats Mode",
            tipDescription: "Run-start Stats Mode options (Easy Best of 2, Hard Worst of 2, encounter scopes, and enemy HP weight).",
            getValue: () => TrainModeConfig.StatsModeEnabled,
            setValue: v => TrainModeConfig.StatsModeEnabled = v);

        record.StatsCompactTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "TrainModeStatsCompact",
            rowLabel: "Training Mode: Compact Stats intermission",
            tipTitle: "Stats Mode — Compact intermission",
            tipDescription: "Skip the between-fights modal in paired fights and display Fight 1's result in the Fight 2 banner.",
            getValue: () => TrainModeConfig.StatsModeCompactIntermission,
            setValue: v => TrainModeConfig.StatsModeCompactIntermission = v);

        Live.RemoveAll(r => !GodotObject.IsInstanceValid(r.Panel));
        Live.Add(record);

        screen.Connect(NSettingsScreen.SignalName.SettingsOpened, Callable.From(SyncAllTickboxes));
        screen.Connect(Node.SignalName.TreeExiting, Callable.From(() => Live.Remove(record)));

        RefreshPanel(generalPanel);
        Callable.From(() => RefreshPanel(generalPanel)).CallDeferred();
    }

    private static NTickbox AddOptionRow(
        VBoxContainer content,
        ref int insertIndex,
        List<Control> trackedNodes,
        MegaRichTextLabel templateLabel,
        PackedScene tickboxScene,
        string namePrefix,
        string rowLabel,
        string tipTitle,
        string tipDescription,
        Func<bool> getValue,
        Action<bool> setValue)
    {
        var divider = new ColorRect
        {
            Name = namePrefix + "Divider",
            CustomMinimumSize = new Vector2(0f, 2f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Color = DividerColor,
        };
        content.AddChild(divider);
        content.MoveChild(divider, insertIndex++);
        trackedNodes.Add(divider);

        var row = new MarginContainer
        {
            Name = namePrefix,
            CustomMinimumSize = new Vector2(0f, 64f),
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        row.AddThemeConstantOverride("margin_left", 12);
        row.AddThemeConstantOverride("margin_top", 0);
        row.AddThemeConstantOverride("margin_right", 12);
        row.AddThemeConstantOverride("margin_bottom", 0);

        var label = (MegaRichTextLabel)templateLabel.Duplicate();
        label.Name = "Label";
        label.UniqueNameInOwner = false;
        label.MouseFilter = Control.MouseFilterEnum.Ignore;
        row.AddChild(label);

        var tickbox = BuildNativeSettingsTickbox(tickboxScene, namePrefix + "Tickbox");
        row.AddChild(tickbox);

        content.AddChild(row);
        content.MoveChild(row, insertIndex++);
        trackedNodes.Add(row);

        label.Text = rowLabel;
        tickbox.IsTicked = getValue();
        tickbox.Connect(NTickbox.SignalName.Toggled, Callable.From<NTickbox>(tb =>
        {
            if (!ModRuntime.Enabled) return;
            try { setValue(tb.IsTicked); }
            catch (Exception ex) { ModRuntime.Disable($"{nameof(TrainModeSettings)} '{namePrefix}'", ex); }
        }));

        NSelectionReticle? reticle = tickbox.GetNodeOrNull<NSelectionReticle>("SelectionReticle");
        if (reticle != null)
        {
            tickbox.Connect(NClickableControl.SignalName.Focused, Callable.From<NClickableControl>(_ =>
            {
                if (NControllerManager.Instance?.IsUsingDirectionalNavigation == true && GodotObject.IsInstanceValid(reticle))
                    reticle.OnSelect();
            }));
            tickbox.Connect(NClickableControl.SignalName.Unfocused, Callable.From<NClickableControl>(_ =>
            {
                if (GodotObject.IsInstanceValid(reticle))
                    reticle.OnDeselect();
            }));
        }

        IHoverTip tip = CreateHoverTip(tipTitle, tipDescription);
        row.Connect(Control.SignalName.MouseEntered, Callable.From(() =>
        {
            if (!ModRuntime.Enabled || !GodotObject.IsInstanceValid(row)) return;
            NHoverTipSet.CreateAndShow(row, tip)?.SetGlobalPosition(NSettingsScreen.GetSettingTipPosition(row));
        }));
        row.Connect(Control.SignalName.MouseExited, Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(row))
                NHoverTipSet.Remove(row);
        }));
        row.Connect(Node.SignalName.TreeExiting, Callable.From(() => NHoverTipSet.Remove(row)));

        return tickbox;
    }

    private static NTickbox BuildNativeSettingsTickbox(PackedScene tickboxScene, string name)
    {
        var tickbox = new NTickbox
        {
            Name = name,
            CustomMinimumSize = new Vector2(320f, 64f),
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd,
            FocusMode = Control.FocusModeEnum.All,
            MouseFilter = Control.MouseFilterEnum.Pass,
        };

        Node template = tickboxScene.Instantiate();
        foreach (Node child in template.GetChildren())
        {
            template.RemoveChild(child);
            tickbox.AddChild(child);
            if (child.Name == "TickboxVisuals")
            {
                child.UniqueNameInOwner = false;
                child.Owner = tickbox;
                child.UniqueNameInOwner = true;
            }
            else
            {
                child.Owner = tickbox;
            }
        }
        template.QueueFree();
        return tickbox;
    }

    private static IHoverTip CreateHoverTip(string title, string description)
    {
        object boxed = default(HoverTip);
        HoverTipTitleSetter.Invoke(boxed, new object?[] { title });
        HoverTipDescriptionSetter.Invoke(boxed, new object?[] { description });
        return (HoverTip)boxed;
    }

    private static void SyncAllTickboxes()
    {
        Live.RemoveAll(r => !GodotObject.IsInstanceValid(r.Panel));
        foreach (InjectedSettings record in Live)
        {
            if (record.StagingTickbox != null && GodotObject.IsInstanceValid(record.StagingTickbox))
                record.StagingTickbox.IsTicked = TrainModeConfig.RoomStagingEnabled;
            if (record.MajorFightsTickbox != null && GodotObject.IsInstanceValid(record.MajorFightsTickbox))
                record.MajorFightsTickbox.IsTicked = TrainModeConfig.MajorFightsOnly;
            if (record.StageEventsTickbox != null && GodotObject.IsInstanceValid(record.StageEventsTickbox))
                record.StageEventsTickbox.IsTicked = TrainModeConfig.StageEvents;
            if (record.WhatIfTickbox != null && GodotObject.IsInstanceValid(record.WhatIfTickbox))
                record.WhatIfTickbox.IsTicked = TrainModeConfig.WhatIfSimEnabled;
            if (record.PredictorTickbox != null && GodotObject.IsInstanceValid(record.PredictorTickbox))
                record.PredictorTickbox.IsTicked = TrainModeConfig.MapHoverPredictorEnabled;
            if (record.MonsterGraphTickbox != null && GodotObject.IsInstanceValid(record.MonsterGraphTickbox))
                record.MonsterGraphTickbox.IsTicked = TrainModeConfig.MonsterHoverGraphEnabled;
            if (record.RefightTickbox != null && GodotObject.IsInstanceValid(record.RefightTickbox))
                record.RefightTickbox.IsTicked = TrainModeConfig.PostFightRefightEnabled;
            if (record.StatsModeTickbox != null && GodotObject.IsInstanceValid(record.StatsModeTickbox))
                record.StatsModeTickbox.IsTicked = TrainModeConfig.StatsModeEnabled;
            if (record.StatsCompactTickbox != null && GodotObject.IsInstanceValid(record.StatsCompactTickbox))
                record.StatsCompactTickbox.IsTicked = TrainModeConfig.StatsModeCompactIntermission;
        }
    }

    private static void RefreshPanel(NSettingsPanel panel)
    {
        if (!GodotObject.IsInstanceValid(panel) || !panel.IsInsideTree())
            return;
        PanelRefreshSizeMethod.Invoke(panel, null);
        PanelUpdateNavMethod.Invoke(panel, null);
    }

    private static void CleanupAll()
    {
        foreach (InjectedSettings record in Live)
        {
            foreach (Control node in record.Nodes)
            {
                if (GodotObject.IsInstanceValid(node))
                    node.Visible = false;
            }
            if (GodotObject.IsInstanceValid(record.Panel))
                RefreshPanel(record.Panel);
        }
        Live.Clear();
    }
}

[HarmonyPatch(typeof(NSettingsScreen), "_Ready")]
internal static class NSettingsScreen_TrainModeOptions_Patch
{
    private static void Postfix(NSettingsScreen __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { TrainModeSettings.Inject(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NSettingsScreen_TrainModeOptions_Patch), ex); }
    }
}

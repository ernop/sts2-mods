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

namespace PlayFast;

/// <summary>
/// Injects Play Fast's three pillar toggles directly into STS2's built-in Settings -> General
/// panel right beneath vanilla Fast Mode using native NTickbox and HoverTip controls (zero
/// external mod dependencies; works in both Main Menu and mid-run pause settings).
/// </summary>
internal static class PlayFastSettings
{
    private const string AddedMeta = "playfast_settings_added";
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
        public NTickbox? CombatTickbox;
        public NTickbox? GameOverTickbox;
        public NTickbox? RoomsTickbox;

        public InjectedSettings(NSettingsPanel panel) => Panel = panel;
    }

    private static readonly List<InjectedSettings> Live = new();

    static PlayFastSettings()
    {
        PlayFastConfig.Changed += SyncAllTickboxes;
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
            Log.Info("[PlayFast] WARNING: could not find %GeneralSettings panel; settings rows skipped");
            return;
        }

        // Anchor directly below vanilla FastMode so all pacing options sit together.
        Control? templateRow = content.GetNodeOrNull<Control>("FastMode")
                            ?? content.GetNodeOrNull<Control>("TextEffects")
                            ?? content.GetNodeOrNull<Control>("ShowHandCardCount");
        MegaRichTextLabel? templateLabel = templateRow?.GetNodeOrNull<MegaRichTextLabel>("Label");
        PackedScene? tickboxScene = GD.Load<PackedScene>(SettingsTickboxScenePath);
        if (templateLabel == null || tickboxScene == null)
        {
            Log.Info("[PlayFast] WARNING: missing vanilla settings row template or tickbox scene; settings rows skipped");
            return;
        }

        var record = new InjectedSettings(generalPanel);

        int insertIndex = templateRow != null && templateRow.GetParent() == content
            ? templateRow.GetIndex() + 1
            : content.GetChildCount();

        record.CombatTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "PlayFastCombat",
            rowLabel: "Play Fast: Combat & End Turn",
            tipTitle: "Play Fast — Combat & End Turn",
            tipDescription: "Removes dead pauses at combat start and turn switches, rapid-fades turn banners, trims enemy wrapper delays while keeping enemy attack animations readable, and speeds up card draw, shuffles, powers, potions, orbs, and status previews.",
            getValue: () => PlayFastConfig.FastCombat,
            setValue: v => PlayFastConfig.FastCombat = v);

        record.GameOverTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "PlayFastGameOver",
            rowLabel: "Play Fast: Game Over & Post-Run",
            tipTitle: "Play Fast — Game Over & Post-Run",
            tipDescription: "Speeds up the Game Over dissolve, score lines, badges, unlock bar, discoveries, and return-to-menu / Timeline transitions so Continue and Main Menu unlock quickly.",
            getValue: () => PlayFastConfig.FastGameOver,
            setValue: v => PlayFastConfig.FastGameOver = v);

        record.RoomsTickbox = AddOptionRow(
            content,
            ref insertIndex,
            record.Nodes,
            templateLabel,
            tickboxScene,
            namePrefix: "PlayFastRooms",
            rowLabel: "Play Fast: Rooms, Rewards & Transitions",
            tipTitle: "Play Fast — Rooms, Rewards & Transitions",
            tipDescription: "Speeds up room fades, map travel, start-of-act scroll, post-combat reward delay, campfire rest/smith, shop, events, and treasure animations. Keeps the 0.35s card-reward accidental-click guard.",
            getValue: () => PlayFastConfig.FastRooms,
            setValue: v => PlayFastConfig.FastRooms = v);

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
            catch (Exception ex) { ModRuntime.Disable($"{nameof(PlayFastSettings)} '{namePrefix}'", ex); }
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
            if (record.CombatTickbox != null && GodotObject.IsInstanceValid(record.CombatTickbox))
                record.CombatTickbox.IsTicked = PlayFastConfig.FastCombat;
            if (record.GameOverTickbox != null && GodotObject.IsInstanceValid(record.GameOverTickbox))
                record.GameOverTickbox.IsTicked = PlayFastConfig.FastGameOver;
            if (record.RoomsTickbox != null && GodotObject.IsInstanceValid(record.RoomsTickbox))
                record.RoomsTickbox.IsTicked = PlayFastConfig.FastRooms;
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
internal static class NSettingsScreen_PlayFastOptions_Patch
{
    private static void Postfix(NSettingsScreen __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { PlayFastSettings.Inject(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NSettingsScreen_PlayFastOptions_Patch), ex); }
    }
}

using System;
using System.Collections.Generic;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;

namespace DeckView;

/// <summary>
/// Feature 1 (controlled by DeckViewConfig.EnhancedSelection, default false):
///   1. Strengthens NCardHighlight's cyan SDF outline slightly on NCardGridSelectionScreen grids
///      so selected cards stand out clearly even at mini-card scale.
///   2. Displays a live chosen count (e.g. "8 / 10 selected") inline alongside the selection prompt
///      for multi-card selections, automatically hiding during confirmation previews.
///   3. Also restores _highlightedCards across NCardGrid.InitGrid() rebuilds (e.g. toggling
///      Mini-cards mid-selection).
/// </summary>
internal static class SelectionEnhancer
{
    // Vanilla AnimShow targets width=0.075f (AnimFlash peaks at 0.15f).
    // 0.145f roughly compensates for 0.6x mini-card scale + slight boost while staying inside the 24px gap.
    private const float EnhancedHighlightWidth = 0.145f;
    private const float VanillaHighlightWidth = 0.075f;
    private const double EnhancedShowDuration = 0.25;

    // Brighter cyan-aqua tint (kept at alpha=1.0 so card_ripple.gdshader's SDF distance stays intact;
    // RGB > 1.0 under blend_add makes the inner rim punchier without widening the outer blur).
    private static readonly Color EnhancedHighlightColor = new(0.24f, 1.35f, 1.45f, 1.0f);

    private static readonly string[] PreviewOverlayNames =
    {
        "PreviewContainer",
        "UpgradeMultiPreviewContainer",
        "UpgradeSinglePreviewContainer",
        "EnchantMultiPreviewContainer",
        "EnchantSinglePreviewContainer",
    };

    internal static readonly Type[] SelectionScreenTypes =
    {
        typeof(NDeckCardSelectScreen),
        typeof(NDeckUpgradeSelectScreen),
        typeof(NDeckTransformSelectScreen),
        typeof(NDeckEnchantSelectScreen),
        typeof(NCombatPileCardSelectScreen),
        typeof(NSimpleCardSelectScreen),
    };

    private static readonly FieldInfo ScreenGridField = Reflect.Field(typeof(NCardGridSelectionScreen), "_grid");
    private static readonly FieldInfo ScreenCardsField = Reflect.Field(typeof(NCardGridSelectionScreen), "_cards");
    private static readonly FieldInfo GridHighlightedCardsField = Reflect.Field(typeof(NCardGrid), "_highlightedCards");
    private static readonly FieldInfo HighlightTweenField = Reflect.Field(typeof(NCardHighlight), "_curTween");
    private static readonly MethodInfo HighlightGetParamMethod = Reflect.Method(typeof(NCardHighlight), "GetShaderParameter", Type.EmptyTypes);
    private static readonly MethodInfo HighlightSetParamMethod = Reflect.Method(typeof(NCardHighlight), "SetShaderParameter", new[] { typeof(float) });

    private sealed record ScreenFields(FieldInfo SelectedCards, FieldInfo Prefs, FieldInfo InfoLabel);

    private static readonly Dictionary<Type, ScreenFields> FieldsByScreenType = BuildScreenFields();

    private sealed class TrackedScreen
    {
        public readonly NCardGridSelectionScreen Screen;
        public readonly NCardGrid Grid;
        public readonly ScreenFields Fields;
        public readonly List<Control> PreviewOverlays = new();
        public MegaRichTextLabel? InfoLabel;
        public string? BasePrompt;
        public bool RefreshPending;

        public TrackedScreen(NCardGridSelectionScreen screen, NCardGrid grid, ScreenFields fields)
        {
            Screen = screen;
            Grid = grid;
            Fields = fields;
        }
    }

    private static readonly Dictionary<NCardGrid, TrackedScreen> ByGrid = new();
    private static readonly Dictionary<NCardGridSelectionScreen, TrackedScreen> ByScreen = new();

    static SelectionEnhancer()
    {
        DeckViewConfig.EnhancedSelectionChanged += OnOptionChanged;
        ModRuntime.Disabled += RestoreAll;
    }

    private static Dictionary<Type, ScreenFields> BuildScreenFields()
    {
        var map = new Dictionary<Type, ScreenFields>();
        foreach (Type t in SelectionScreenTypes)
        {
            map[t] = new ScreenFields(
                Reflect.Field(t, "_selectedCards"),
                Reflect.Field(t, "_prefs"),
                Reflect.Field(t, "_infoLabel"));
        }
        return map;
    }

    internal static void RegisterScreen(NCardGridSelectionScreen screen)
    {
        if (ByScreen.ContainsKey(screen))
            return;
        if (!FieldsByScreenType.TryGetValue(screen.GetType(), out ScreenFields? fields))
            return;
        if (ScreenGridField.GetValue(screen) is not NCardGrid grid)
            return;

        var tracked = new TrackedScreen(screen, grid, fields);
        ByScreen[screen] = tracked;
        ByGrid[grid] = tracked;

        screen.Connect(Node.SignalName.TreeExiting, Callable.From(() => Unregister(tracked)));
        ScheduleRefresh(tracked);
    }

    private static void Unregister(TrackedScreen tracked)
    {
        ByScreen.Remove(tracked.Screen);
        ByGrid.Remove(tracked.Grid);
    }

    internal static void OnGridSelectionMaybeChanged(NCardGrid grid)
    {
        if (ByGrid.TryGetValue(grid, out TrackedScreen? tracked))
            ScheduleRefresh(tracked);
    }

    internal static void RestoreGridHighlightsAfterInit(NCardGrid grid)
    {
        if (GridHighlightedCardsField.GetValue(grid) is not List<CardModel> highlighted || highlighted.Count == 0)
            return;

        var set = new HashSet<CardModel>(highlighted);
        foreach (NGridCardHolder holder in grid.CurrentlyDisplayedCardHolders)
        {
            if (holder != null && GodotObject.IsInstanceValid(holder) && set.Contains(holder.CardModel))
                holder.CardNode?.CardHighlight?.AnimShow();
        }
    }

    internal static bool IsSelectionGridHighlight(NCardHighlight highlight)
    {
        bool seenGrid = false;
        for (Node? p = highlight.GetParent(); p != null; p = p.GetParent())
        {
            if (p is NCardGrid)
                seenGrid = true;
            else if (seenGrid && p is NCardGridSelectionScreen)
                return true;
        }
        return false;
    }

    internal static bool TryRunEnhancedAnimShow(NCardHighlight highlight)
    {
        if (!DeckViewConfig.EnhancedSelection || !IsSelectionGridHighlight(highlight))
            return false;

        highlight.Modulate = EnhancedHighlightColor;
        ApplyHighlightWidthTween(highlight, EnhancedHighlightWidth, EnhancedShowDuration);
        return true;
    }

    internal static void ResetHighlightModulateIfSelection(NCardHighlight highlight)
    {
        if (IsSelectionGridHighlight(highlight))
            highlight.Modulate = NCardHighlight.playableColor;
    }

    private static void ApplyHighlightWidthTween(NCardHighlight highlight, float targetWidth, double duration)
    {
        if (HighlightTweenField.GetValue(highlight) is Tween oldTween && GodotObject.IsInstanceValid(oldTween))
            oldTween.Kill();

        float start = (float)HighlightGetParamMethod.Invoke(highlight, null)!;
        Tween tween = highlight.CreateTween();
        tween.TweenMethod(
            Callable.From<float>(v =>
            {
                if (GodotObject.IsInstanceValid(highlight))
                    HighlightSetParamMethod.Invoke(highlight, new object[] { v });
            }),
            start,
            targetWidth,
            duration)
            .SetEase(Tween.EaseType.Out)
            .SetTrans(Tween.TransitionType.Cubic);
        HighlightTweenField.SetValue(highlight, tween);
    }

    private static void ScheduleRefresh(TrackedScreen tracked)
    {
        if (tracked.RefreshPending)
            return;
        tracked.RefreshPending = true;
        Callable.From(() => RefreshNow(tracked)).CallDeferred();
    }

    private static void EnsureScreenBound(TrackedScreen tracked)
    {
        if (tracked.InfoLabel != null)
            return;
        if (!GodotObject.IsInstanceValid(tracked.Screen))
            return;

        if (tracked.Fields.InfoLabel.GetValue(tracked.Screen) is not MegaRichTextLabel label
            || !GodotObject.IsInstanceValid(label))
            return;

        tracked.InfoLabel = label;
        tracked.BasePrompt = label.Text ?? "";

        foreach (string overlayName in PreviewOverlayNames)
        {
            Control? overlay = tracked.Screen.GetNodeOrNull<Control>("%" + overlayName)
                            ?? tracked.Screen.GetNodeOrNull<Control>(overlayName);
            if (overlay != null && GodotObject.IsInstanceValid(overlay))
            {
                tracked.PreviewOverlays.Add(overlay);
                overlay.Connect(CanvasItem.SignalName.VisibilityChanged, Callable.From(() => ScheduleRefresh(tracked)));
            }
        }
    }

    private static bool IsAnyPreviewVisible(TrackedScreen tracked)
    {
        foreach (Control overlay in tracked.PreviewOverlays)
        {
            if (GodotObject.IsInstanceValid(overlay) && overlay.Visible)
                return true;
        }
        return false;
    }

    private static void RefreshNow(TrackedScreen tracked)
    {
        tracked.RefreshPending = false;
        if (!GodotObject.IsInstanceValid(tracked.Screen) || !GodotObject.IsInstanceValid(tracked.Grid))
        {
            Unregister(tracked);
            return;
        }

        EnsureScreenBound(tracked);
        if (tracked.InfoLabel == null || !GodotObject.IsInstanceValid(tracked.InfoLabel) || tracked.BasePrompt == null)
            return;

        if (!ModRuntime.Enabled || !DeckViewConfig.EnhancedSelection || IsAnyPreviewVisible(tracked))
        {
            if (tracked.InfoLabel.Text != tracked.BasePrompt)
                tracked.InfoLabel.Text = tracked.BasePrompt;
            return;
        }

        if (tracked.Fields.SelectedCards.GetValue(tracked.Screen) is not HashSet<CardModel> selected)
            return;
        var prefs = (CardSelectorPrefs)tracked.Fields.Prefs.GetValue(tracked.Screen)!;

        int available = tracked.Grid.SortedCards.Count;
        if (available <= 0 && ScreenCardsField.GetValue(tracked.Screen) is IReadOnlyList<CardModel> fallbackCards)
            available = fallbackCards.Count;

        string desired = SelectionCountFormatter.ShouldShowCounter(
                prefs.MinSelect, prefs.MaxSelect, available, prefs.RequireManualConfirmation)
            ? SelectionCountFormatter.FormatPromptWithCounter(
                tracked.BasePrompt, selected.Count, prefs.MinSelect, prefs.MaxSelect, available)
            : tracked.BasePrompt;

        if (tracked.InfoLabel.Text != desired)
            tracked.InfoLabel.Text = desired;
    }

    private static void OnOptionChanged(bool enabled)
    {
        foreach (TrackedScreen tracked in new List<TrackedScreen>(ByScreen.Values))
        {
            if (!GodotObject.IsInstanceValid(tracked.Screen) || !GodotObject.IsInstanceValid(tracked.Grid))
            {
                Unregister(tracked);
                continue;
            }
            RefreshNow(tracked);
            ResyncGridHighlights(tracked.Grid, enabled);
        }
    }

    private static void ResyncGridHighlights(NCardGrid grid, bool enhanced)
    {
        if (GridHighlightedCardsField.GetValue(grid) is not List<CardModel> highlighted || highlighted.Count == 0)
            return;
        var set = new HashSet<CardModel>(highlighted);
        foreach (NGridCardHolder holder in grid.CurrentlyDisplayedCardHolders)
        {
            if (holder == null || !GodotObject.IsInstanceValid(holder) || !set.Contains(holder.CardModel))
                continue;
            NCardHighlight? hl = holder.CardNode?.CardHighlight;
            if (hl == null || !GodotObject.IsInstanceValid(hl))
                continue;

            if (enhanced)
            {
                hl.Modulate = EnhancedHighlightColor;
                ApplyHighlightWidthTween(hl, EnhancedHighlightWidth, EnhancedShowDuration);
            }
            else
            {
                hl.Modulate = NCardHighlight.playableColor;
                ApplyHighlightWidthTween(hl, VanillaHighlightWidth, EnhancedShowDuration);
            }
        }
    }

    private static void RestoreAll()
    {
        foreach (TrackedScreen tracked in new List<TrackedScreen>(ByScreen.Values))
        {
            if (GodotObject.IsInstanceValid(tracked.InfoLabel) && tracked.BasePrompt != null)
                tracked.InfoLabel.Text = tracked.BasePrompt;
            if (GodotObject.IsInstanceValid(tracked.Grid))
                ResyncGridHighlights(tracked.Grid, enhanced: false);
        }
        ByScreen.Clear();
        ByGrid.Clear();
    }
}

[HarmonyPatch(typeof(NCardGridSelectionScreen), "ConnectSignalsAndInitGrid")]
internal static class NCardGridSelectionScreen_SelectionEnhancer_Patch
{
    private static void Postfix(NCardGridSelectionScreen __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { SelectionEnhancer.RegisterScreen(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCardGridSelectionScreen_SelectionEnhancer_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NCardGrid), "HighlightCard")]
internal static class NCardGrid_HighlightCard_Patch
{
    private static void Postfix(NCardGrid __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { SelectionEnhancer.OnGridSelectionMaybeChanged(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCardGrid_HighlightCard_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NCardGrid), "UnhighlightCard")]
internal static class NCardGrid_UnhighlightCard_Patch
{
    private static void Postfix(NCardGrid __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { SelectionEnhancer.OnGridSelectionMaybeChanged(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCardGrid_UnhighlightCard_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NCardGrid), "SetCards")]
internal static class NCardGrid_SetCards_SelectionRefresh_Patch
{
    private static void Postfix(NCardGrid __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { SelectionEnhancer.OnGridSelectionMaybeChanged(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCardGrid_SetCards_SelectionRefresh_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NCardGrid), "InitGrid", new Type[0])]
internal static class NCardGrid_InitGrid_RestoreHighlights_Patch
{
    private static void Postfix(NCardGrid __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { SelectionEnhancer.RestoreGridHighlightsAfterInit(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCardGrid_InitGrid_RestoreHighlights_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NCardHighlight), "AnimShow")]
internal static class NCardHighlight_AnimShow_Patch
{
    private static bool Prefix(NCardHighlight __instance)
    {
        if (!ModRuntime.Enabled) return true;
        try
        {
            return !SelectionEnhancer.TryRunEnhancedAnimShow(__instance);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(NCardHighlight_AnimShow_Patch), ex);
            return true;
        }
    }
}

[HarmonyPatch(typeof(NCardHighlight), "AnimHide")]
internal static class NCardHighlight_AnimHide_Patch
{
    private static void Postfix(NCardHighlight __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { SelectionEnhancer.ResetHighlightModulateIfSelection(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCardHighlight_AnimHide_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NCardHighlight), "AnimHideInstantly")]
internal static class NCardHighlight_AnimHideInstantly_Patch
{
    private static void Postfix(NCardHighlight __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { SelectionEnhancer.ResetHighlightModulateIfSelection(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCardHighlight_AnimHideInstantly_Patch), ex); }
    }
}

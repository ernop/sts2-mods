using System;
using System.Collections.Generic;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;

namespace DeckView;

/// <summary>
/// Feature 2 (controlled by DeckViewConfig.EnhancedSort, default true):
///   1. Persists Deck View sort criteria and directions across repeated openings & sessions.
///   2. Fixes vanilla's multi-sort Obtained tiebreaker bug (vanilla read stale/empty NCardGrid._cards
///      instead of true deck-pile order) and Cost sorting of X-cost / unplayable cards.
///   3. Fixes vanilla's inverted/uninitialized sort arrow (FlipV) and gives each sort button a
///      calm, readable indication of primary (1st), secondary (2nd), and direction (ascending vs rev).
/// </summary>
internal static class DeckSortController
{
    private static readonly Color VanillaGold = new(0.937255f, 0.784314f, 0.317647f, 1f);
    private static readonly Color WarmCream = new(1f, 0.964706f, 0.886275f, 1f);

    private static readonly FieldInfo ScreenGridField = Reflect.Field(typeof(NCardsViewScreen), "_grid");
    private static readonly FieldInfo ScreenCardsField = Reflect.Field(typeof(NCardsViewScreen), "_cards");
    private static readonly FieldInfo ScreenPileField = Reflect.Field(typeof(NDeckViewScreen), "_pile");
    private static readonly FieldInfo ScreenSortingPriorityField = Reflect.Field(typeof(NDeckViewScreen), "_sortingPriority");
    private static readonly FieldInfo ObtainedSorterField = Reflect.Field(typeof(NDeckViewScreen), "_obtainedSorter");
    private static readonly FieldInfo TypeSorterField = Reflect.Field(typeof(NDeckViewScreen), "_typeSorter");
    private static readonly FieldInfo CostSorterField = Reflect.Field(typeof(NDeckViewScreen), "_costSorter");
    private static readonly FieldInfo AlphabetSorterField = Reflect.Field(typeof(NDeckViewScreen), "_alphabetSorter");
    private static readonly MethodInfo DisplayCardsMethod = Reflect.Method(typeof(NDeckViewScreen), "DisplayCards", Type.EmptyTypes);
    private static readonly MethodInfo UpdateSorterToGridNavigationMethod = Reflect.Method(typeof(NDeckViewScreen), "UpdateSorterToGridNavigation", Type.EmptyTypes);

    private static readonly FieldInfo SortBtnIsDescendingField = Reflect.Field(typeof(NCardViewSortButton), "_isDescending");
    private static readonly FieldInfo SortBtnLabelField = Reflect.Field(typeof(NCardViewSortButton), "_label");
    private static readonly FieldInfo SortBtnIconField = Reflect.Field(typeof(NCardViewSortButton), "_sortIcon");

    private sealed class TrackedDeckScreen
    {
        public readonly NDeckViewScreen Screen;
        public readonly Dictionary<DeckSortKey, NCardViewSortButton> Buttons = new();
        public readonly Dictionary<DeckSortKey, SortButtonBadge> Badges = new();
        public readonly Dictionary<DeckSortKey, bool> Hovered = new();

        public TrackedDeckScreen(NDeckViewScreen screen) => Screen = screen;
    }

    private static readonly Dictionary<NDeckViewScreen, TrackedDeckScreen> LiveScreens = new();

    static DeckSortController()
    {
        DeckViewConfig.EnhancedSortChanged += OnOptionChanged;
        ModRuntime.Disabled += RestoreAll;
    }

    internal static void Register(NDeckViewScreen screen)
    {
        if (LiveScreens.ContainsKey(screen))
            return;

        var tracked = new TrackedDeckScreen(screen);
        BindButton(tracked, DeckSortKey.Obtained, ObtainedSorterField.GetValue(screen) as NCardViewSortButton);
        BindButton(tracked, DeckSortKey.CardType, TypeSorterField.GetValue(screen) as NCardViewSortButton);
        BindButton(tracked, DeckSortKey.Cost, CostSorterField.GetValue(screen) as NCardViewSortButton);
        BindButton(tracked, DeckSortKey.Alphabet, AlphabetSorterField.GetValue(screen) as NCardViewSortButton);

        LiveScreens[screen] = tracked;
        screen.Connect(Node.SignalName.TreeExiting, Callable.From(() => LiveScreens.Remove(screen)));

        if (DeckViewConfig.EnhancedSort)
        {
            SyncButtonVisuals(tracked, DeckViewConfig.SortState);
            Callable.From(() =>
            {
                if (ModRuntime.Enabled && DeckViewConfig.EnhancedSort && GodotObject.IsInstanceValid(screen))
                    SyncButtonVisuals(tracked, DeckViewConfig.SortState);
            }).CallDeferred();
        }
    }

    private static void BindButton(TrackedDeckScreen tracked, DeckSortKey key, NCardViewSortButton? button)
    {
        if (button == null || !GodotObject.IsInstanceValid(button))
            return;

        tracked.Buttons[key] = button;
        tracked.Hovered[key] = false;

        var badge = new SortButtonBadge
        {
            Name = "DeckViewSortBadge",
        };
        button.AddChild(badge);
        tracked.Badges[key] = badge;

        button.Connect(NClickableControl.SignalName.Focused, Callable.From<NClickableControl>(_ =>
        {
            tracked.Hovered[key] = true;
            if (ModRuntime.Enabled && DeckViewConfig.EnhancedSort)
                SyncButtonVisuals(tracked, DeckViewConfig.SortState);
        }));
        button.Connect(NClickableControl.SignalName.Unfocused, Callable.From<NClickableControl>(_ =>
        {
            tracked.Hovered[key] = false;
            if (ModRuntime.Enabled && DeckViewConfig.EnhancedSort)
                SyncButtonVisuals(tracked, DeckViewConfig.SortState);
        }));
    }

    internal static bool HandleSortClick(NDeckViewScreen screen, DeckSortKey key)
    {
        if (!DeckViewConfig.EnhancedSort)
            return false;

        DeckViewConfig.SortState = DeckViewConfig.SortState.OnSorterClicked(key);
        DisplayCardsMethod.Invoke(screen, null);
        return true;
    }

    internal static bool TryDisplayCards(NDeckViewScreen screen)
    {
        if (!DeckViewConfig.EnhancedSort)
            return false;

        Register(screen);

        if (ScreenGridField.GetValue(screen) is not NCardGrid grid
            || ScreenCardsField.GetValue(screen) is not List<CardModel> cards
            || ScreenPileField.GetValue(screen) is not CardPile pile)
        {
            return false;
        }

        DeckSortState state = DeckViewConfig.SortState;

        // Keep NDeckViewScreen._sortingPriority synchronized for anything inspecting it.
        if (ScreenSortingPriorityField.GetValue(screen) is List<SortingOrders> priority)
        {
            priority.Clear();
            foreach (DeckSortCriterion c in state.Order)
                priority.Add(ToVanillaOrder(c));
        }

        // Build exact CardSortInfo using true Obtained index (0..cards.Count-1 from _pile.Cards).
        int count = cards.Count;
        var entries = new (CardModel Card, CardSortInfo Info)[count];
        for (int i = 0; i < count; i++)
        {
            CardModel card = cards[i];
            CardEnergyCost cost = card.EnergyCost;
            entries[i] = (card, new CardSortInfo(
                ObtainedIndex: i,
                CardTypeOrder: (int)card.Type,
                EnergyCost: cost.GetResolved(),
                CostsX: cost.CostsX,
                IsUnplayableCost: !cost.CostsX && cost.Canonical < 0,
                Title: card.Title ?? "",
                TieId: card.Id.ToString()));
        }

        var culture = LocManager.Instance?.CultureInfo;
        Array.Sort(entries, (a, b) => state.Compare(a.Info, b.Info, culture));

        var sorted = new List<CardModel>(count);
        for (int i = 0; i < count; i++)
            sorted.Add(entries[i].Card);

        grid.YOffset = 100;
        // Pass SortingOrders.Ascending so NCardGrid preserves our exact pre-sorted list untouched.
        grid.SetCards(sorted, pile.Type, new List<SortingOrders> { SortingOrders.Ascending });

        IEnumerable<NGridCardHolder>? topRow = grid.GetTopRowOfCardNodes();
        if (topRow != null && ObtainedSorterField.GetValue(screen) is NCardViewSortButton obtainedBtn)
        {
            NodePath targetPath = obtainedBtn.GetPath();
            foreach (NGridCardHolder holder in topRow)
                holder.FocusNeighborTop = targetPath;
        }
        UpdateSorterToGridNavigationMethod.Invoke(screen, null);

        if (LiveScreens.TryGetValue(screen, out TrackedDeckScreen? tracked))
            SyncButtonVisuals(tracked, state);

        return true;
    }

    private static void SyncButtonVisuals(TrackedDeckScreen tracked, DeckSortState state)
    {
        foreach (KeyValuePair<DeckSortKey, NCardViewSortButton> kv in tracked.Buttons)
        {
            DeckSortKey key = kv.Key;
            NCardViewSortButton btn = kv.Value;
            if (!GodotObject.IsInstanceValid(btn))
                continue;

            int rank = state.PriorityOf(key); // 0 = primary, 1 = secondary, 2..3 = inactive
            bool isPrimary = rank == 0;
            bool isSecondary = rank == 1 && state.HasActiveSecondary;
            bool isActive = isPrimary || isSecondary;
            bool isDesc = state.GetCriterion(key).Descending;
            bool isHovered = tracked.Hovered.TryGetValue(key, out bool h) && h;

            // Keep backing field consistent without firing vanilla's inverted OnToggle().
            SortBtnIsDescendingField.SetValue(btn, isDesc);

            var label = SortBtnLabelField.GetValue(btn) as MegaLabel;
            var icon = SortBtnIconField.GetValue(btn) as TextureRect;

            if (label != null && GodotObject.IsInstanceValid(label))
            {
                float alpha = isPrimary ? 1.0f : isSecondary ? 0.84f : (isHovered ? 0.88f : 0.56f);
                label.Modulate = new Color(1f, 1f, 1f, alpha);
            }

            if (icon != null && GodotObject.IsInstanceValid(icon))
            {
                // Vanilla artwork (sort_descending.tres) draws short->long bars with a downward arrow
                // (= natural ascending order). Unflipped = ascending ("as shown"), FlipV = reversed/descending.
                icon.FlipV = isActive && isDesc;
                if (isPrimary)
                {
                    icon.Visible = true;
                    icon.Modulate = isDesc ? WarmCream : VanillaGold;
                }
                else if (isSecondary)
                {
                    icon.Visible = true;
                    Color baseCol = isDesc ? WarmCream : VanillaGold;
                    icon.Modulate = new Color(baseCol.R, baseCol.G, baseCol.B, 0.80f);
                }
                else
                {
                    // Calmly hide direction arrows on inactive sorters; faintly preview on hover.
                    icon.Visible = isHovered;
                    icon.Modulate = new Color(VanillaGold.R, VanillaGold.G, VanillaGold.B, 0.45f);
                }
            }

            if (tracked.Badges.TryGetValue(key, out SortButtonBadge? badge) && GodotObject.IsInstanceValid(badge))
            {
                float contentRight = EstimateContentRight(label, icon);
                badge.SetState(
                    visible: true,
                    rank: isPrimary ? 1 : isSecondary ? 2 : 0,
                    descending: isDesc,
                    contentRightX: contentRight);
            }
        }
    }

    private static float EstimateContentRight(MegaLabel? label, TextureRect? icon)
    {
        if (icon != null && GodotObject.IsInstanceValid(icon) && icon.Visible && icon.Size.X > 0f)
        {
            float parentX = icon.GetParent() is Control p ? p.Position.X : 8f;
            return parentX + icon.Position.X + icon.Size.X + 8f;
        }
        if (label != null && GodotObject.IsInstanceValid(label) && label.Size.X > 0f)
        {
            float parentX = label.GetParent() is Control p ? p.Position.X : 8f;
            return parentX + label.Position.X + label.Size.X + 48f;
        }
        return 160f;
    }

    private static void RestoreButtonVisualsVanilla(TrackedDeckScreen tracked)
    {
        foreach (KeyValuePair<DeckSortKey, NCardViewSortButton> kv in tracked.Buttons)
        {
            NCardViewSortButton btn = kv.Value;
            if (!GodotObject.IsInstanceValid(btn))
                continue;

            var label = SortBtnLabelField.GetValue(btn) as MegaLabel;
            var icon = SortBtnIconField.GetValue(btn) as TextureRect;

            if (label != null && GodotObject.IsInstanceValid(label))
                label.Modulate = Colors.White;

            if (icon != null && GodotObject.IsInstanceValid(icon))
            {
                icon.Visible = true;
                icon.Modulate = VanillaGold;
                icon.FlipV = !btn.IsDescending;
            }

            if (tracked.Badges.TryGetValue(kv.Key, out SortButtonBadge? badge) && GodotObject.IsInstanceValid(badge))
                badge.SetState(visible: false, rank: 0, descending: false, contentRightX: 0f);
        }
    }

    private static void OnOptionChanged(bool enabled)
    {
        foreach (TrackedDeckScreen tracked in new List<TrackedDeckScreen>(LiveScreens.Values))
        {
            if (!GodotObject.IsInstanceValid(tracked.Screen))
            {
                LiveScreens.Remove(tracked.Screen);
                continue;
            }

            if (enabled)
            {
                DisplayCardsMethod.Invoke(tracked.Screen, null);
            }
            else
            {
                RestoreButtonVisualsVanilla(tracked);
                DisplayCardsMethod.Invoke(tracked.Screen, null);
            }
        }
    }

    private static void RestoreAll()
    {
        foreach (TrackedDeckScreen tracked in new List<TrackedDeckScreen>(LiveScreens.Values))
        {
            if (GodotObject.IsInstanceValid(tracked.Screen))
                RestoreButtonVisualsVanilla(tracked);
        }
        LiveScreens.Clear();
    }

    private static SortingOrders ToVanillaOrder(DeckSortCriterion c) => c.Key switch
    {
        DeckSortKey.Obtained => c.Descending ? SortingOrders.Descending : SortingOrders.Ascending,
        DeckSortKey.CardType => c.Descending ? SortingOrders.TypeDescending : SortingOrders.TypeAscending,
        DeckSortKey.Cost => c.Descending ? SortingOrders.CostDescending : SortingOrders.CostAscending,
        DeckSortKey.Alphabet => c.Descending ? SortingOrders.AlphabetDescending : SortingOrders.AlphabetAscending,
        _ => SortingOrders.Ascending,
    };

    /// <summary>
    /// Gentle, event-driven overlay on each NCardViewSortButton drawing:
    ///   - Subtle gold active border on 1st (primary) and soft muted border on 2nd (secondary).
    ///   - Clean right-aligned rank & reversal hint ("1st", "rev  1st", "2nd", "rev  2nd").
    /// Zero per-frame redraws.
    /// </summary>
    private sealed partial class SortButtonBadge : Control
    {
        private static readonly Color PrimaryBorder = new(0.937255f, 0.784314f, 0.317647f, 0.85f);
        private static readonly Color PrimaryFill = new(1f, 0.93f, 0.70f, 0.08f);
        private static readonly Color SecondaryBorder = new(0.937255f, 0.784314f, 0.317647f, 0.36f);
        private static readonly Color PrimaryRankColor = new(0.937255f, 0.784314f, 0.317647f, 0.96f);
        private static readonly Color SecondaryRankColor = new(0.937255f, 0.784314f, 0.317647f, 0.72f);
        private static readonly Color RevColorPrimary = new(1f, 0.964706f, 0.886275f, 0.92f);
        private static readonly Color RevColorSecondary = new(1f, 0.964706f, 0.886275f, 0.68f);
        private static readonly Color OutlineColor = new(0f, 0f, 0f, 0.65f);

        private int _rank; // 0 = inactive, 1 = primary, 2 = secondary
        private bool _descending;
        private float _contentRightX;

        internal SortButtonBadge()
        {
            MouseFilter = MouseFilterEnum.Ignore;
            SetAnchorsPreset(LayoutPreset.FullRect);
            OffsetLeft = 0f;
            OffsetTop = 0f;
            OffsetRight = 0f;
            OffsetBottom = 0f;
            Visible = false;
            Connect(CanvasItem.SignalName.Draw, Callable.From(OnDraw));
            Connect(Control.SignalName.Resized, Callable.From(QueueRedraw));
        }

        internal void SetState(bool visible, int rank, bool descending, float contentRightX)
        {
            bool changed = Visible != visible
                || _rank != rank
                || _descending != descending
                || !Mathf.IsEqualApprox(_contentRightX, contentRightX);
            Visible = visible;
            _rank = rank;
            _descending = descending;
            _contentRightX = contentRightX;
            if (changed)
                QueueRedraw();
        }

        private void OnDraw()
        {
            if (!Visible || _rank == 0)
                return;

            // Match ButtonImage's visual bounds (ButtonImage sits at x=[7..w-5] scaled 1.05 around center).
            var pill = new Rect2(1f, 1f, Mathf.Max(0f, Size.X - 2f), Mathf.Max(0f, Size.Y - 2f));
            if (_rank == 1)
            {
                DrawRect(pill, PrimaryFill, filled: true);
                DrawRect(pill, PrimaryBorder, filled: false, width: 2.0f);
            }
            else if (_rank == 2)
            {
                DrawRect(pill, SecondaryBorder, filled: false, width: 1.25f);
            }

            GameStyle.EnsureLoaded();
            Font font = GameStyle.Font ?? GetThemeDefaultFont();
            const int rankFontSize = 15;
            const int revFontSize = 14;
            const float rightMargin = 10f;

            string rankText = _rank == 1 ? "1st" : "2nd";
            float rankWidth = font.GetStringSize(rankText, HorizontalAlignment.Left, -1, rankFontSize).X;
            float rankX = Size.X - rightMargin - rankWidth;
            float baselineY = Size.Y * 0.5f + rankFontSize * 0.36f;

            Color rankColor = _rank == 1 ? PrimaryRankColor : SecondaryRankColor;
            if (rankX >= _contentRightX - 8f)
            {
                DrawStringOutline(font, new Vector2(rankX, baselineY), rankText, HorizontalAlignment.Left, -1, rankFontSize, 4, OutlineColor);
                DrawString(font, new Vector2(rankX, baselineY), rankText, HorizontalAlignment.Left, -1, rankFontSize, rankColor);
            }

            if (_descending)
            {
                const string revText = "rev";
                float revWidth = font.GetStringSize(revText, HorizontalAlignment.Left, -1, revFontSize).X;
                float revX = rankX - 8f - revWidth;
                if (revX >= _contentRightX)
                {
                    Color revColor = _rank == 1 ? RevColorPrimary : RevColorSecondary;
                    float revY = Size.Y * 0.5f + revFontSize * 0.36f;
                    DrawStringOutline(font, new Vector2(revX, revY), revText, HorizontalAlignment.Left, -1, revFontSize, 4, OutlineColor);
                    DrawString(font, new Vector2(revX, revY), revText, HorizontalAlignment.Left, -1, revFontSize, revColor);
                }
            }
        }
    }
}

[HarmonyPatch(typeof(NDeckViewScreen), "_Ready")]
internal static class NDeckViewScreen_Ready_Sort_Patch
{
    private static void Postfix(NDeckViewScreen __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { DeckSortController.Register(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NDeckViewScreen_Ready_Sort_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NDeckViewScreen), "DisplayCards")]
internal static class NDeckViewScreen_DisplayCards_Sort_Patch
{
    private static bool Prefix(NDeckViewScreen __instance)
    {
        if (!ModRuntime.Enabled) return true;
        try
        {
            return !DeckSortController.TryDisplayCards(__instance);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(NDeckViewScreen_DisplayCards_Sort_Patch), ex);
            return true;
        }
    }
}

[HarmonyPatch(typeof(NDeckViewScreen), "OnObtainedSort")]
internal static class NDeckViewScreen_OnObtainedSort_Patch
{
    private static bool Prefix(NDeckViewScreen __instance)
    {
        if (!ModRuntime.Enabled) return true;
        try { return !DeckSortController.HandleSortClick(__instance, DeckSortKey.Obtained); }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(NDeckViewScreen_OnObtainedSort_Patch), ex);
            return true;
        }
    }
}

[HarmonyPatch(typeof(NDeckViewScreen), "OnCardTypeSort")]
internal static class NDeckViewScreen_OnCardTypeSort_Patch
{
    private static bool Prefix(NDeckViewScreen __instance)
    {
        if (!ModRuntime.Enabled) return true;
        try { return !DeckSortController.HandleSortClick(__instance, DeckSortKey.CardType); }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(NDeckViewScreen_OnCardTypeSort_Patch), ex);
            return true;
        }
    }
}

[HarmonyPatch(typeof(NDeckViewScreen), "OnCostSort")]
internal static class NDeckViewScreen_OnCostSort_Patch
{
    private static bool Prefix(NDeckViewScreen __instance)
    {
        if (!ModRuntime.Enabled) return true;
        try { return !DeckSortController.HandleSortClick(__instance, DeckSortKey.Cost); }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(NDeckViewScreen_OnCostSort_Patch), ex);
            return true;
        }
    }
}

[HarmonyPatch(typeof(NDeckViewScreen), "OnAlphabetSort")]
internal static class NDeckViewScreen_OnAlphabetSort_Patch
{
    private static bool Prefix(NDeckViewScreen __instance)
    {
        if (!ModRuntime.Enabled) return true;
        try { return !DeckSortController.HandleSortClick(__instance, DeckSortKey.Alphabet); }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(NDeckViewScreen_OnAlphabetSort_Patch), ex);
            return true;
        }
    }
}

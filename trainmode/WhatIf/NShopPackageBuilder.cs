using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;
using TrainMode.UI;

namespace TrainMode.WhatIf;

/// <summary>
/// Interactive visual shop rug for composing multi-item purchase + card-removal packages
/// using real STS2 card portraits, relic icons, potion images, live gold/potion-slot checks,
/// and tooltips before simulating against any target enemy.
/// </summary>
internal sealed partial class NShopPackageBuilder : VBoxContainer
{
    private static readonly Regex BbCodeTagRegex = new(@"\[/?[^\]]+\]", RegexOptions.Compiled);

    private sealed class SelectableTileState
    {
        public ShopCartItemSpec Spec { get; }
        public HypotheticalMutation ItemMutation { get; }
        public Button TileButton { get; }
        public Label SelectedBadge { get; }
        public Label CostLabel { get; }
        public bool Selected { get; set; }

        public SelectableTileState(
            ShopCartItemSpec spec,
            HypotheticalMutation itemMutation,
            Button tileButton,
            Label selectedBadge,
            Label costLabel)
        {
            Spec = spec;
            ItemMutation = itemMutation;
            TileButton = tileButton;
            SelectedBadge = selectedBadge;
            CostLabel = costLabel;
        }
    }

    private readonly ShopSimCatalog _catalog;
    private readonly List<SelectableTileState> _tiles = new();
    private readonly List<int> _removalDeckIndices = new();
    private readonly List<string> _removalDeckTitles = new();

    private Label _budgetLabel = null!;
    private Button _clearBtn = null!;
    private Button? _removalToggleBtn;
    private OptionButton? _removalSelect;
    private Label _packageSummaryLabel = null!;
    private bool _removalEnabled;
    private bool _controlsDisabled;

    internal event Action? PackageChanged;

    internal NShopPackageBuilder(ShopSimCatalog catalog, Player player)
    {
        _catalog = catalog;
        Name = "TrainModeShopPackageBuilder";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 8);

        BuildUi(player);
        RefreshBudgetAndStates();
    }

    internal WhatIfCandidate BuildActiveCandidate()
    {
        List<ShopCartItemSpec> selectedSpecs = _tiles.Where(t => t.Selected).Select(t => t.Spec).ToList();
        int removalCost = _catalog.CardRemovalCost ?? 0;
        int removalDeckIdx = -1;
        string? removedTitle = null;

        if (_removalEnabled && _catalog.CardRemovalCost.HasValue && _removalSelect != null &&
            _removalDeckIndices.Count > 0)
        {
            int sel = Math.Clamp(_removalSelect.Selected, 0, _removalDeckIndices.Count - 1);
            removalDeckIdx = _removalDeckIndices[sel];
            removedTitle = _removalDeckTitles[sel];
        }

        ShopCartEvaluation eval = ShopPackageLogic.EvaluateCart(
            _catalog.PlayerGold,
            _catalog.CurrentPotionCount,
            _catalog.MaxPotionSlots,
            selectedSpecs,
            removedTitle,
            removalCost,
            _catalog.HasShopRefillRelic);

        var muts = new List<HypotheticalMutation>(selectedSpecs.Count + 2);
        // Apply card removal BEFORE adding new cards so deck indices stay valid!
        if (removalDeckIdx >= 0 && removedTitle != null)
        {
            muts.Add(new HypotheticalMutation(
                HypotheticalMutationKind.RemoveDeckCard,
                removedTitle,
                DeckCardIndex: removalDeckIdx));
        }

        foreach (SelectableTileState t in _tiles)
        {
            if (t.Selected)
                muts.Add(t.ItemMutation);
        }

        if (eval.TotalCost > 0)
        {
            muts.Add(new HypotheticalMutation(
                HypotheticalMutationKind.SpendGold,
                $"{eval.TotalCost}g",
                Amount: eval.TotalCost));
        }

        return new WhatIfCandidate(eval.CompactLabel, muts, eval.FullDescription);
    }

    internal void SetControlsDisabled(bool disabled)
    {
        _controlsDisabled = disabled;
        RefreshBudgetAndStates();
    }

    private void BuildUi(Player player)
    {
        // Budget & Clear header bar
        var budgetBar = new HBoxContainer();
        budgetBar.AddThemeConstantOverride("separation", 8);
        AddChild(budgetBar);

        _budgetLabel = new Label
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        TrainModeStyle.ApplyLabelStyle(_budgetLabel, TrainModeStyle.SizeTableCell, TrainModeStyle.Gold, bold: true);
        budgetBar.AddChild(_budgetLabel);

        _clearBtn = new Button
        {
            Name = "TrainModeShopClearBtn",
            Text = "Clear",
            CustomMinimumSize = new Vector2(88f, 36f),
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.StyleActionButton(_clearBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 36f, radius: 6, padH: 12, padV: 4);
        _clearBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(ClearPackage));
        budgetBar.AddChild(_clearBtn);

        if (_catalog.HasShopRefillRelic)
        {
            string relicName = string.IsNullOrWhiteSpace(_catalog.ShopRefillRelicName)
                ? "Shop restock relic"
                : _catalog.ShopRefillRelicName!;
            var refillPanel = new PanelContainer
            {
                Name = "TrainModeShopRefillNotice",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                TooltipText = "Replacement shop items roll from the real seed when you buy in the real shop. Buy first, then reopen Sim Shop Package to test the newly revealed stock.",
            };
            refillPanel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
                new Color("261E11"), new Color("A87E32"), borderWidth: 1, radius: 5, padH: 10, padV: 6));
            AddChild(refillPanel);

            var refillLbl = new Label
            {
                Text = $"{relicName}: testing visible stock only — replacement items roll on real purchase and are not previewed.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            TrainModeStyle.ApplyLabelStyle(refillLbl, TrainModeStyle.SizeMicro, new Color("F4D68C"));
            refillPanel.AddChild(refillLbl);
        }

        // Visual scrollable shop rug
        var rugScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        AddChild(rugScroll);

        var rugVbox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rugVbox.AddThemeConstantOverride("separation", 10);
        rugScroll.AddChild(rugVbox);

        if (_catalog.Cards.Count > 0)
        {
            AddSectionHeader(rugVbox, "Cards");
            var cardGrid = new GridContainer
            {
                Columns = 5,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            cardGrid.AddThemeConstantOverride("h_separation", 8);
            cardGrid.AddThemeConstantOverride("v_separation", 8);
            rugVbox.AddChild(cardGrid);

            for (int i = 0; i < _catalog.Cards.Count; i++)
            {
                ShopSimCardItem item = _catalog.Cards[i];
                CardModel card = item.Card;
                string energyTxt = card.EnergyCost.CostsX
                    ? "X"
                    : card.EnergyCost.Canonical.ToString(CultureInfo.InvariantCulture);
                string topTag = item.IsOnSale ? $"{energyTxt} · SALE" : energyTxt;
                string desc = StripBbCode(card.GetDescriptionForPile(PileType.None, null));
                string tip = $"{card.Title} — {item.Cost}g ({card.Rarity} {card.Type})\n{desc}".TrimEnd();

                var spec = new ShopCartItemSpec(item.Key, "Card", card.Title, item.Cost, IsPotion: false);
                var mut = new HypotheticalMutation(
                    HypotheticalMutationKind.AddCard,
                    card.Title,
                    Card: card,
                    Upgraded: card.IsUpgraded);
                AddTile(
                    cardGrid,
                    name: $"TrainModeShopCard_{i}",
                    size: new Vector2(0f, 140f),
                    texture: card.Portrait,
                    iconSize: new Vector2(126f, 64f),
                    title: item.IsColorless ? $"{card.Title} *" : card.Title,
                    topTag: topTag,
                    topTagColor: item.IsOnSale ? TrainModeStyle.WinGreen : TrainModeStyle.Gold,
                    cost: item.Cost,
                    tooltip: tip,
                    spec: spec,
                    mutation: mut);
            }
        }

        if (_catalog.Relics.Count > 0)
        {
            AddSectionHeader(rugVbox, "Relics");
            var relicGrid = new GridContainer
            {
                Columns = 4,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            relicGrid.AddThemeConstantOverride("h_separation", 8);
            relicGrid.AddThemeConstantOverride("v_separation", 8);
            rugVbox.AddChild(relicGrid);

            for (int i = 0; i < _catalog.Relics.Count; i++)
            {
                ShopSimRelicItem item = _catalog.Relics[i];
                RelicModel relic = item.Relic;
                string title = GuideResolver.SafeLocText(relic.Title, relic.Id.Entry);
                string desc = StripBbCode(GuideResolver.SafeLocText(relic.DynamicDescription, ""));
                string tip = $"{title} — {item.Cost}g ({relic.Rarity} Relic)\n{desc}".TrimEnd();

                var spec = new ShopCartItemSpec(item.Key, "Relic", title, item.Cost, IsPotion: false);
                var mut = new HypotheticalMutation(HypotheticalMutationKind.ObtainRelic, title, Relic: relic);
                AddTile(
                    relicGrid,
                    name: $"TrainModeShopRelic_{i}",
                    size: new Vector2(0f, 118f),
                    texture: relic.Icon,
                    iconSize: new Vector2(40f, 40f),
                    title: title,
                    topTag: relic.Rarity.ToString(),
                    topTagColor: TrainModeStyle.LightSlate,
                    cost: item.Cost,
                    tooltip: tip,
                    spec: spec,
                    mutation: mut);
            }
        }

        if (_catalog.Potions.Count > 0)
        {
            AddSectionHeader(rugVbox, $"Potions ({_catalog.CurrentPotionCount}/{_catalog.MaxPotionSlots} slots full)");
            var potionGrid = new GridContainer
            {
                Columns = 4,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            potionGrid.AddThemeConstantOverride("h_separation", 8);
            potionGrid.AddThemeConstantOverride("v_separation", 8);
            rugVbox.AddChild(potionGrid);

            for (int i = 0; i < _catalog.Potions.Count; i++)
            {
                ShopSimPotionItem item = _catalog.Potions[i];
                PotionModel potion = item.Potion;
                string title = GuideResolver.SafeLocText(potion.Title, potion.Id.Entry);
                string desc = StripBbCode(GuideResolver.SafeLocText(potion.DynamicDescription, ""));
                string tip = $"{title} — {item.Cost}g ({potion.Rarity} Potion)\n{desc}".TrimEnd();

                var spec = new ShopCartItemSpec(item.Key, "Potion", title, item.Cost, IsPotion: true);
                var mut = new HypotheticalMutation(HypotheticalMutationKind.ProcurePotion, title, Potion: potion);
                AddTile(
                    potionGrid,
                    name: $"TrainModeShopPotion_{i}",
                    size: new Vector2(0f, 118f),
                    texture: potion.Image,
                    iconSize: new Vector2(40f, 40f),
                    title: title,
                    topTag: "Potion",
                    topTagColor: TrainModeStyle.PotionBlue,
                    cost: item.Cost,
                    tooltip: tip,
                    spec: spec,
                    mutation: mut);
            }
        }

        if (_catalog.CardRemovalCost.HasValue)
        {
            for (int i = 0; i < player.Deck.Cards.Count; i++)
            {
                CardModel dc = player.Deck.Cards[i];
                if (!dc.IsRemovable) continue;
                _removalDeckIndices.Add(i);
                _removalDeckTitles.Add(dc.IsUpgraded ? $"{dc.Title}+" : dc.Title);
            }

            if (_removalDeckIndices.Count > 0)
            {
                AddSectionHeader(rugVbox, "Card Removal Service");
                var remRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                remRow.AddThemeConstantOverride("separation", 8);
                rugVbox.AddChild(remRow);

                _removalToggleBtn = new Button
                {
                    Name = "TrainModeShopRemovalToggle",
                    Text = $"Remove Card ({_catalog.CardRemovalCost.Value}g)",
                    ToggleMode = true,
                    FocusMode = FocusModeEnum.None,
                    CustomMinimumSize = new Vector2(210f, 38f),
                };
                _removalToggleBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
                {
                    OnRemovalToggled();
                }));
                remRow.AddChild(_removalToggleBtn);

                _removalSelect = new OptionButton
                {
                    Name = "TrainModeShopRemovalSelect",
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    CustomMinimumSize = new Vector2(0f, 38f),
                    FocusMode = FocusModeEnum.None,
                };
                foreach (string deckLabel in _removalDeckTitles)
                    _removalSelect.AddItem(deckLabel);
                _removalSelect.Select(0);
                TrainModeStyle.StyleOptionButton(_removalSelect, TrainModeStyle.SizeCaption, minHeight: 38f);
                _removalSelect.Connect(OptionButton.SignalName.ItemSelected, Callable.From<long>(_ =>
                {
                    RefreshBudgetAndStates();
                    PackageChanged?.Invoke();
                }));
                remRow.AddChild(_removalSelect);
            }
        }

        // Active package footer strip
        var summaryPanel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        summaryPanel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.HeaderBg, TrainModeStyle.CardBorder, borderWidth: 1, radius: 5, padH: 10, padV: 6));
        AddChild(summaryPanel);

        _packageSummaryLabel = new Label
        {
            Name = "TrainModeShopPackageSummary",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(_packageSummaryLabel, TrainModeStyle.SizeCaption, TrainModeStyle.Cream);
        summaryPanel.AddChild(_packageSummaryLabel);
    }

    private void AddTile(
        GridContainer grid,
        string name,
        Vector2 size,
        Texture2D? texture,
        Vector2 iconSize,
        string title,
        string topTag,
        Color topTagColor,
        int cost,
        string tooltip,
        ShopCartItemSpec spec,
        HypotheticalMutation mutation)
    {
        var btn = new Button
        {
            Name = name,
            ToggleMode = true,
            FocusMode = FocusModeEnum.None,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = size,
            TooltipText = tooltip,
            ClipContents = true,
        };

        var margin = new MarginContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
        };
        margin.AddThemeConstantOverride("margin_left", 6);
        margin.AddThemeConstantOverride("margin_right", 6);
        margin.AddThemeConstantOverride("margin_top", 5);
        margin.AddThemeConstantOverride("margin_bottom", 5);
        btn.AddChild(margin);

        var vbox = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 3);
        margin.AddChild(vbox);

        var topRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        topRow.AddThemeConstantOverride("separation", 4);
        vbox.AddChild(topRow);

        var tagLbl = new Label
        {
            Text = topTag,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipText = true,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(tagLbl, TrainModeStyle.SizeMicro, topTagColor);
        topRow.AddChild(tagLbl);

        var selectedBadge = new Label
        {
            Text = "✓",
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(selectedBadge, TrainModeStyle.SizeBody, TrainModeStyle.Gold, bold: true);
        topRow.AddChild(selectedBadge);

        var art = new TextureRect
        {
            Texture = texture,
            CustomMinimumSize = iconSize,
            SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        vbox.AddChild(art);

        var titleLbl = new Label
        {
            Text = title,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            ClipText = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(titleLbl, TrainModeStyle.SizeMicro, TrainModeStyle.Cream);
        vbox.AddChild(titleLbl);

        var costLbl = new Label
        {
            Text = $"{cost.ToString(CultureInfo.InvariantCulture)}g",
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(costLbl, TrainModeStyle.SizeCaption, TrainModeStyle.Gold, bold: true);
        vbox.AddChild(costLbl);

        var tileState = new SelectableTileState(spec, mutation, btn, selectedBadge, costLbl);
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => OnTilePressed(tileState)));

        _tiles.Add(tileState);
        grid.AddChild(btn);
    }

    private void OnTilePressed(SelectableTileState tile)
    {
        if (_controlsDisabled)
        {
            tile.TileButton.ButtonPressed = tile.Selected;
            return;
        }

        if (tile.Selected)
        {
            tile.Selected = false;
        }
        else
        {
            List<ShopCartItemSpec> currentSpecs = _tiles.Where(t => t.Selected).Select(t => t.Spec).ToList();
            int remCost = (_removalEnabled && _catalog.CardRemovalCost.HasValue) ? _catalog.CardRemovalCost.Value : 0;
            bool allowed = ShopPackageLogic.CanAddItem(
                _catalog.PlayerGold,
                _catalog.CurrentPotionCount,
                _catalog.MaxPotionSlots,
                currentSpecs,
                remCost,
                tile.Spec);
            if (!allowed)
            {
                tile.TileButton.ButtonPressed = false;
                return;
            }
            tile.Selected = true;
        }

        RefreshBudgetAndStates();
        PackageChanged?.Invoke();
    }

    private void OnRemovalToggled()
    {
        if (_controlsDisabled || _removalToggleBtn == null || !_catalog.CardRemovalCost.HasValue)
            return;

        if (_removalEnabled)
        {
            _removalEnabled = false;
        }
        else
        {
            int spentOnItems = _tiles.Where(t => t.Selected).Sum(t => t.Spec.Cost);
            if (_catalog.PlayerGold - spentOnItems < _catalog.CardRemovalCost.Value)
            {
                _removalToggleBtn.ButtonPressed = false;
                return;
            }
            _removalEnabled = true;
        }

        RefreshBudgetAndStates();
        PackageChanged?.Invoke();
    }

    private void ClearPackage()
    {
        if (_controlsDisabled)
            return;
        foreach (SelectableTileState t in _tiles)
            t.Selected = false;
        _removalEnabled = false;
        RefreshBudgetAndStates();
        PackageChanged?.Invoke();
    }

    private void RefreshBudgetAndStates()
    {
        List<ShopCartItemSpec> selectedSpecs = _tiles.Where(t => t.Selected).Select(t => t.Spec).ToList();
        int remCost = _catalog.CardRemovalCost ?? 0;
        string? remTitle = (_removalEnabled && _catalog.CardRemovalCost.HasValue && _removalSelect != null &&
                            _removalDeckTitles.Count > 0)
            ? _removalDeckTitles[Math.Clamp(_removalSelect.Selected, 0, _removalDeckTitles.Count - 1)]
            : null;

        ShopCartEvaluation eval = ShopPackageLogic.EvaluateCart(
            _catalog.PlayerGold,
            _catalog.CurrentPotionCount,
            _catalog.MaxPotionSlots,
            selectedSpecs,
            remTitle,
            remCost,
            _catalog.HasShopRefillRelic);

        _budgetLabel.Text = $"Gold: {_catalog.PlayerGold}g  |  Cart: {eval.TotalCost}g  |  Left: {eval.RemainingGold}g  |  Potions: {_catalog.CurrentPotionCount + eval.SelectedPotions}/{_catalog.MaxPotionSlots}";
        _clearBtn.Disabled = _controlsDisabled || (selectedSpecs.Count == 0 && !_removalEnabled);
        _packageSummaryLabel.Text = $"Package: {eval.FullDescription}";

        foreach (SelectableTileState tile in _tiles)
        {
            bool canAddMore = tile.Selected || ShopPackageLogic.CanAddItem(
                _catalog.PlayerGold,
                _catalog.CurrentPotionCount,
                _catalog.MaxPotionSlots,
                selectedSpecs,
                remTitle != null ? remCost : 0,
                tile.Spec);

            tile.TileButton.ButtonPressed = tile.Selected;
            tile.TileButton.Disabled = _controlsDisabled || (!tile.Selected && !canAddMore);
            tile.SelectedBadge.Visible = tile.Selected;
            tile.TileButton.Modulate = (tile.Selected || canAddMore)
                ? Colors.White
                : new Color(0.55f, 0.58f, 0.65f, 0.85f);

            Color bg = tile.Selected ? new Color("152C22") : TrainModeStyle.RowEvenBg;
            Color hover = tile.Selected ? new Color("1D3B2E") : TrainModeStyle.RowHoverBg;
            Color border = tile.Selected ? TrainModeStyle.Gold : TrainModeStyle.CardBorder;
            int bw = tile.Selected ? 2 : 1;

            tile.TileButton.AddThemeStyleboxOverride("normal", TrainModeStyle.MakeFlatBox(bg, border, bw, 5, 0, 0));
            tile.TileButton.AddThemeStyleboxOverride("hover", TrainModeStyle.MakeFlatBox(hover, border, bw, 5, 0, 0));
            tile.TileButton.AddThemeStyleboxOverride("pressed", TrainModeStyle.MakeFlatBox(bg, border, bw, 5, 0, 0));
            tile.TileButton.AddThemeStyleboxOverride("disabled", TrainModeStyle.MakeFlatBox(TrainModeStyle.CardBg, TrainModeStyle.CardBorder, 1, 5, 0, 0));

            tile.CostLabel.AddThemeColorOverride("font_color",
                (tile.Selected || eval.RemainingGold >= tile.Spec.Cost)
                    ? TrainModeStyle.Gold
                    : TrainModeStyle.LossRed);
        }

        if (_removalToggleBtn != null && _catalog.CardRemovalCost.HasValue)
        {
            int itemsSpent = selectedSpecs.Sum(s => s.Cost);
            bool canAffordRemoval = _removalEnabled || (_catalog.PlayerGold - itemsSpent >= _catalog.CardRemovalCost.Value);
            _removalToggleBtn.ButtonPressed = _removalEnabled;
            _removalToggleBtn.Disabled = _controlsDisabled || (!canAffordRemoval && !_removalEnabled);
            Color remBg = _removalEnabled ? new Color("2B181E") : TrainModeStyle.RowEvenBg;
            Color remBorder = _removalEnabled ? TrainModeStyle.LossRed : TrainModeStyle.CardBorder;
            _removalToggleBtn.AddThemeStyleboxOverride("normal", TrainModeStyle.MakeFlatBox(remBg, remBorder, _removalEnabled ? 2 : 1, 5, 10, 4));
            _removalToggleBtn.AddThemeStyleboxOverride("pressed", TrainModeStyle.MakeFlatBox(remBg, remBorder, 2, 5, 10, 4));
            TrainModeStyle.ApplyButtonTextStyle(_removalToggleBtn, TrainModeStyle.SizeCaption,
                _removalEnabled ? TrainModeStyle.Cream : TrainModeStyle.LightSlate, TrainModeStyle.Cream);
        }
        if (_removalSelect != null)
            _removalSelect.Disabled = _controlsDisabled;
    }

    private static void AddSectionHeader(VBoxContainer parent, string text)
    {
        var lbl = new Label { Text = text };
        TrainModeStyle.ApplyLabelStyle(lbl, TrainModeStyle.SizeTableHeader, TrainModeStyle.HealAqua, bold: true);
        parent.AddChild(lbl);
    }

    private static string StripBbCode(string raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : BbCodeTagRegex.Replace(raw, string.Empty).Trim();
}

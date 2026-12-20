using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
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
        public string OriginalTip { get; }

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
            OriginalTip = tileButton.TooltipText;
        }
    }

    private readonly ShopSimCatalog _catalog;
    private int StartingPotionCount { get; set; }

    internal void SetStartingPotions(int count)
    {
        StartingPotionCount = count;
        RefreshBudgetAndStates();
    }
    private readonly List<SelectableTileState> _tiles = new();
    private readonly List<int> _removalDeckIndices = new();
    private readonly List<string> _removalDeckTitles = new();

    private Label _budgetLabel = null!;
    private Button _clearBtn = null!;
    private Button? _removalToggleBtn;
    private OptionButton? _removalSelect;
    private Label _packageSummaryLabel = null!;
    private readonly List<string> _order = new();
    private readonly List<CardModel> _removalCards = new();
    private readonly bool _potionBlocked;
    private bool _controlsDisabled;

    internal event Action? PackageChanged;

    internal NShopPackageBuilder(ShopSimCatalog catalog, Player player)
    {
        _catalog = catalog;
        StartingPotionCount = catalog.CurrentPotionCount;
        _potionBlocked = player.Relics.Any(r => r is Sozu);
        Name = "TrainModeShopPackageBuilder";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 8);

        BuildUi(player);
        RefreshBudgetAndStates();
    }

    private ShopCartEvaluation Quote()
    {
        int removalIdx = _order.IndexOf("remove");
        var items = _order.Where(key => key != "remove").Select(key => _tiles.Single(t => t.Spec.Key == key).Spec).ToList();
        return ShopPackageLogic.EvaluateCart(
            _catalog.PlayerGold, StartingPotionCount, _catalog.MaxPotionSlots,
            items, removalIdx < 0 ? null : _removalDeckTitles[_removalSelect!.Selected],
            _catalog.CardRemovalCost ?? 0, _catalog.HasShopRefillRelic, removalIdx);
    }

    internal WhatIfCandidate BuildActiveCandidate()
    {
        ShopCartEvaluation quote = Quote();
        if (!quote.LegalOrder)
            throw new InvalidOperationException("Clear the package and select purchases in order. Check gold and potion slots.");
        var mutations = new List<HypotheticalMutation>();
        foreach (ShopCartItemSpec item in quote.Purchases)
        {
            if (item.Kind == "Remove")
            {
                int selected = _removalSelect!.Selected;
                mutations.Add(new HypotheticalMutation(HypotheticalMutationKind.RemoveDeckCard,
                    item.ShortTitle, Card: _removalCards[selected], DeckCardIndex: _removalDeckIndices[selected],
                    Amount: item.Cost) { MerchantBaseCost = _catalog.RemovalBaseCost });
            }
            else
            {
                var tile = _tiles.Single(t => t.Spec.Key == item.Key);
                mutations.Add(tile.ItemMutation with { Amount = item.Cost });
            }
        }
        return new WhatIfCandidate(quote.CompactLabel, mutations, quote.FullDescription);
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
            FocusMode = FocusModeEnum.All,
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
                TooltipText = "Tests visible stock only; replacement items aren't previewed.",
            };
            refillPanel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
                new Color("261E11"), new Color("A87E32"), borderWidth: 1, radius: 5, padH: 10, padV: 6));
            AddChild(refillPanel);

            var refillLbl = new Label
            {
                Text = $"{relicName}: visible stock only.",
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
                    Upgraded: card.IsUpgraded) { MerchantBaseCost = item.BaseCost };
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

                var spec = new ShopCartItemSpec(item.Key, "Relic", title, item.Cost, IsPotion: false,
                    NextPriceFactor: relic is MembershipCard ? relic.DynamicVars["Discount"].BaseValue / 100m : 1m,
                    ExtraPotionSlots: relic is PotionBelt ? relic.DynamicVars["PotionSlots"].IntValue : 0);
                var mut = new HypotheticalMutation(HypotheticalMutationKind.ObtainRelic, title, Relic: relic)
                    { MerchantBaseCost = item.BaseCost };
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
            AddSectionHeader(rugVbox, _potionBlocked ? "Potions · Sozu prevents purchases" : "Potions");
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
                var mut = new HypotheticalMutation(HypotheticalMutationKind.ProcurePotion, title, Potion: potion)
                    { MerchantBaseCost = item.BaseCost };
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
                _removalCards.Add(dc);
                _removalDeckTitles.Add($"{dc.Title} (#{i + 1})");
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
                    FocusMode = FocusModeEnum.All,
                    CustomMinimumSize = new Vector2(210f, 38f),
                };
                _removalToggleBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
                {
                    TogglePurchase("remove");
                }));
                remRow.AddChild(_removalToggleBtn);

                _removalSelect = new OptionButton
                {
                    Name = "TrainModeShopRemovalSelect",
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    CustomMinimumSize = new Vector2(0f, 38f),
                    FocusMode = FocusModeEnum.All,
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
            FocusMode = FocusModeEnum.All,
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
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => TogglePurchase(spec.Key)));

        _tiles.Add(tileState);
        grid.AddChild(btn);
    }

    private void TogglePurchase(string key)
    {
        if (_controlsDisabled) return;
        if (!_order.Remove(key)) _order.Add(key);
        RefreshBudgetAndStates();
        PackageChanged?.Invoke();
    }

    private void ClearPackage()
    {
        if (_controlsDisabled) return;
        _order.Clear();
        RefreshBudgetAndStates();
        PackageChanged?.Invoke();
    }

    private void RefreshBudgetAndStates()
    {
        ShopCartEvaluation eval = Quote();
        _budgetLabel.Text = $"{_catalog.PlayerGold}g · Cart {eval.TotalCost}g · Left {eval.RemainingGold}g · Potions {StartingPotionCount + eval.SelectedPotions}/{eval.PotionSlots}";
        _clearBtn.Disabled = _controlsDisabled || _order.Count == 0;
        _packageSummaryLabel.Text = !eval.LegalOrder ? "Over budget or out of slots. Clear and select purchases in order." :
            _order.Count == 0 ? "Select items in purchase order, or test buying nothing." : eval.FullDescription;
        _packageSummaryLabel.Modulate = eval.LegalOrder ? Colors.White : TrainModeStyle.WarnAmber;

        foreach (SelectableTileState tile in _tiles)
        {
            int index = _order.IndexOf(tile.Spec.Key);
            bool selected = index >= 0;
            bool canAddMore = !(_potionBlocked && tile.Spec.IsPotion) &&
                ShopPackageLogic.CanAppend(eval, StartingPotionCount, tile.Spec);
            int price = selected ? eval.Purchases[index].Cost : (int)(tile.Spec.Cost * eval.PriceFactor);

            tile.TileButton.ButtonPressed = selected;
            tile.TileButton.Disabled = _controlsDisabled || (!selected && !canAddMore);
            tile.SelectedBadge.Visible = selected;
            tile.SelectedBadge.Text = $"#{index + 1}";
            tile.CostLabel.Text = $"{price}g";
            tile.TileButton.TooltipText = tile.OriginalTip.Replace($"— {tile.Spec.Cost}g", $"— {price}g", StringComparison.Ordinal);
            tile.TileButton.Modulate = (selected || canAddMore)
                ? Colors.White
                : new Color(0.55f, 0.58f, 0.65f, 0.85f);

            Color bg = selected ? new Color("152C22") : TrainModeStyle.RowEvenBg;
            Color hover = selected ? new Color("1D3B2E") : TrainModeStyle.RowHoverBg;
            Color border = selected ? TrainModeStyle.Gold : TrainModeStyle.CardBorder;
            int bw = selected ? 2 : 1;

            tile.TileButton.AddThemeStyleboxOverride("normal", TrainModeStyle.MakeFlatBox(bg, border, bw, 5, 0, 0));
            tile.TileButton.AddThemeStyleboxOverride("hover", TrainModeStyle.MakeFlatBox(hover, border, bw, 5, 0, 0));
            tile.TileButton.AddThemeStyleboxOverride("pressed", TrainModeStyle.MakeFlatBox(bg, border, bw, 5, 0, 0));
            tile.TileButton.AddThemeStyleboxOverride("disabled", TrainModeStyle.MakeFlatBox(TrainModeStyle.CardBg, TrainModeStyle.CardBorder, 1, 5, 0, 0));

            tile.CostLabel.AddThemeColorOverride("font_color",
                (selected || eval.RemainingGold >= price)
                    ? TrainModeStyle.Gold
                    : TrainModeStyle.LossRed);
        }

        if (_removalToggleBtn != null && _catalog.CardRemovalCost.HasValue)
        {
            int index = _order.IndexOf("remove");
            bool selected = index >= 0;
            int price = selected ? eval.Purchases[index].Cost : (int)(_catalog.CardRemovalCost.Value * eval.PriceFactor);
            bool canAffordRemoval = eval.LegalOrder && eval.RemainingGold >= price;
            _removalToggleBtn.Text = selected ? $"#{index + 1} Remove ({price}g)" : $"Remove Card ({price}g)";
            _removalToggleBtn.ButtonPressed = selected;
            _removalToggleBtn.Disabled = _controlsDisabled || (!canAffordRemoval && !selected);
            Color remBg = selected ? new Color("2B181E") : TrainModeStyle.RowEvenBg;
            Color remBorder = selected ? TrainModeStyle.LossRed : TrainModeStyle.CardBorder;
            _removalToggleBtn.AddThemeStyleboxOverride("normal", TrainModeStyle.MakeFlatBox(remBg, remBorder, selected ? 2 : 1, 5, 10, 4));
            _removalToggleBtn.AddThemeStyleboxOverride("pressed", TrainModeStyle.MakeFlatBox(remBg, remBorder, 2, 5, 10, 4));
            TrainModeStyle.ApplyButtonTextStyle(_removalToggleBtn, TrainModeStyle.SizeCaption,
                selected ? TrainModeStyle.Cream : TrainModeStyle.LightSlate, TrainModeStyle.Cream);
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

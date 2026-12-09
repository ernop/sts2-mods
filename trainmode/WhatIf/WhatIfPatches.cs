using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;
using TrainMode.UI;

namespace TrainMode.WhatIf;

/// <summary>
/// Listens to STS2's native ActiveScreenContext.Instance.Updated event rather than patching
/// individual screen _Ready methods, showing a single reusable "Simulate Fight..." launcher
/// inside NGlobalUi whenever a supported singleplayer decision screen is active.
/// </summary>
internal static class WhatIfHost
{
    private const string ButtonName = "TrainModeWhatIfButton";

    private static readonly FieldInfo CardRewardOptionsField =
        Reflect.Field(typeof(NCardRewardSelectionScreen), "_options");

    private static readonly FieldInfo RewardsSetField =
        Reflect.Field(typeof(NRewardsScreen), "_rewardsSet");

    private static readonly ConditionalWeakTable<object, AltSeedSession> Sessions = new();

    private static bool _initialized;
    private static Button? _button;
    private static NGlobalUi? _mountedGlobalUi;
    private static Action? _resizeHandler;
    private static IScreenContext? _currentTarget;

    internal static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        ActiveScreenContext.Instance.Updated += OnActiveScreenChanged;
        TrainModeConfig.Changed += OnActiveScreenChanged;
        ModRuntime.Disabled += Cleanup;
    }

    internal static void Cleanup()
    {
        _currentTarget = null;
        if (_mountedGlobalUi != null && GodotObject.IsInstanceValid(_mountedGlobalUi) && _resizeHandler != null)
            _mountedGlobalUi.Resized -= _resizeHandler;
        _mountedGlobalUi = null;
        _resizeHandler = null;
        if (NWhatIfPanel.ActivePanel != null && GodotObject.IsInstanceValid(NWhatIfPanel.ActivePanel))
            NOverlayStack.Instance?.Remove(NWhatIfPanel.ActivePanel);
        if (_button != null && GodotObject.IsInstanceValid(_button))
        {
            _button.GetParent()?.RemoveChild(_button);
            _button.QueueFree();
        }
        _button = null;
    }

    internal static void OnActiveScreenChanged()
    {
        if (!ModRuntime.Enabled || !TrainModeConfig.WhatIfSimEnabled || SandboxSession.IsInSandbox)
        {
            HideButton();
            return;
        }

        RunManager? rm = RunManager.Instance;
        NRun? nRun = NRun.Instance;
        RunState? state = rm?.DebugOnlyGetState();
        if (rm == null || nRun == null || state == null || !rm.IsSingleplayerOrFakeMultiplayer || state.Players.Count != 1)
        {
            HideButton();
            return;
        }

        IScreenContext? current = ActiveScreenContext.Instance.GetCurrentScreen();
        if (!IsSupportedDecisionScreen(current))
        {
            HideButton();
            return;
        }

        _currentTarget = current;
        EnsureButtonMounted(nRun.GlobalUi);
        if (_button != null && GodotObject.IsInstanceValid(_button))
        {
            _button.Text = current is NMerchantInventory or NMerchantRoom ? "Sim Shop Package..." : "Simulate Fight...";
            _button.Visible = true;
            _button.MoveToFront();
            PositionButton(nRun.GlobalUi, _button);
            NGlobalUi targetUi = nRun.GlobalUi;
            Button targetBtn = _button;
            Callable.From(() => PositionButton(targetUi, targetBtn)).CallDeferred();
        }
    }

    private static bool IsSupportedDecisionScreen(IScreenContext? screen) =>
        screen is NCardRewardSelectionScreen or NRewardsScreen or NMerchantInventory or NRestSiteRoom or NEventRoom ||
        (screen is NMerchantRoom mr && mr.Inventory?.Inventory != null);

    private static void HideButton()
    {
        _currentTarget = null;
        if (_button != null && GodotObject.IsInstanceValid(_button))
            _button.Visible = false;
    }

    private static void EnsureButtonMounted(NGlobalUi globalUi)
    {
        if (_button != null && GodotObject.IsInstanceValid(_button) && _button.GetParent() == globalUi)
            return;

        if (_mountedGlobalUi != null && GodotObject.IsInstanceValid(_mountedGlobalUi) && _resizeHandler != null)
            _mountedGlobalUi.Resized -= _resizeHandler;
        _mountedGlobalUi = null;
        _resizeHandler = null;

        if (_button != null && GodotObject.IsInstanceValid(_button))
        {
            _button.GetParent()?.RemoveChild(_button);
            _button.QueueFree();
        }

        var btn = new Button
        {
            Name = ButtonName,
            Text = "Simulate Fight...",
            FocusMode = Control.FocusModeEnum.None,
            ZIndex = 50,
            Visible = false,
        };
        TrainModeStyle.ApplyButtonTextStyle(btn, 13, TrainModeStyle.Gold, TrainModeStyle.Cream);
        btn.AddThemeStyleboxOverride("normal", TrainModeStyle.MakeFlatBox(
            new Color(0.08f, 0.11f, 0.17f, 0.92f), new Color(0.94f, 0.78f, 0.32f, 0.85f), borderWidth: 1, radius: 6, padH: 12, padV: 5));
        StyleBoxFlat hoverStyle = TrainModeStyle.MakeFlatBox(
            new Color(0.14f, 0.19f, 0.29f, 0.96f), TrainModeStyle.Gold, borderWidth: 1, radius: 6, padH: 12, padV: 5);
        btn.AddThemeStyleboxOverride("hover", hoverStyle);
        btn.AddThemeStyleboxOverride("focus", hoverStyle);
        btn.AddThemeStyleboxOverride("pressed", TrainModeStyle.MakeFlatBox(
            new Color(0.05f, 0.08f, 0.13f, 0.96f), TrainModeStyle.Gold, borderWidth: 1, radius: 6, padH: 12, padV: 5));
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnSimulateButtonPressed));
        globalUi.AddChild(btn);

        Action updatePos = () => PositionButton(globalUi, btn);
        globalUi.Resized += updatePos;
        _mountedGlobalUi = globalUi;
        _resizeHandler = updatePos;
        btn.TreeExiting += () =>
        {
            if (GodotObject.IsInstanceValid(globalUi))
                globalUi.Resized -= updatePos;
            if (ReferenceEquals(_resizeHandler, updatePos))
            {
                _mountedGlobalUi = null;
                _resizeHandler = null;
            }
        };

        _button = btn;
        PositionButton(globalUi, btn);
    }

    private static void PositionButton(NGlobalUi globalUi, Button btn)
    {
        if (!GodotObject.IsInstanceValid(globalUi) || !GodotObject.IsInstanceValid(btn))
            return;

        TrainModeStyle.ComputeUpperRightDockBounds(globalUi, out float topY, out float rightEdge, out _);
        Font? font = TrainModeStyle.Font ?? btn.GetThemeDefaultFont();
        float textW = font != null
            ? font.GetStringSize(btn.Text, HorizontalAlignment.Left, -1, 13).X + 4f
            : btn.Text.Length * 7.5f;
        float w = Math.Max(148f, textW + 28f);
        const float h = 32f;

        btn.CustomMinimumSize = new Vector2(w, h);
        btn.Size = new Vector2(w, h);
        btn.GlobalPosition = new Vector2(Math.Max(16f, rightEdge - w), topY);
    }

    private static void OnSimulateButtonPressed()
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || _currentTarget == null)
            return;

        RunState? liveState = RunManager.Instance.DebugOnlyGetState();
        if (liveState == null)
            return;

        WhatIfDecisionSession? session = _currentTarget switch
        {
            NCardRewardSelectionScreen cr => BuildForCardReward(cr),
            NRewardsScreen rs => BuildForRewardsScreen(rs),
            NMerchantInventory mi => BuildForMerchant(mi.Inventory, mi),
            NMerchantRoom mr => mr.Inventory?.Inventory != null ? BuildForMerchant(mr.Inventory.Inventory, mr.Inventory) : null,
            NRestSiteRoom rr => BuildForRestSite(rr),
            NEventRoom er => BuildForEventRoom(er),
            _ => null,
        };

        if (session != null)
            NWhatIfPanel.OpenForSession(session, liveState);
    }

    internal static WhatIfDecisionSession? BuildForCardReward(NCardRewardSelectionScreen screen)
    {
        RunState? state = RunManager.Instance.DebugOnlyGetState();
        Player? me = state != null ? LocalContext.GetMe(state) : null;
        if (state == null || me == null) return null;

        if (CardRewardOptionsField.GetValue(screen) is not IReadOnlyList<CardCreationResult> options)
            return null;

        var cands = new List<WhatIfCandidate>(options.Count + 1);
        foreach (CardCreationResult res in options)
        {
            CardModel card = res.Card;
            cands.Add(new WhatIfCandidate(
                $"+{card.Title}",
                new[] { new HypotheticalMutation(HypotheticalMutationKind.AddCard, card.Title, Card: card, Upgraded: card.IsUpgraded) },
                card.Type.ToString(),
                PreviewCard: card));
        }
        cands.Add(new WhatIfCandidate("Skip (Current Deck)", Array.Empty<HypotheticalMutation>(), "Baseline"));

        AltSeedSession altSeeds = Sessions.GetValue(screen, _ => new AltSeedSession(state.Rng.StringSeed));
        return new WhatIfDecisionSession("Card Reward", altSeeds, cands, me.Creature.CurrentHp);
    }

    internal static WhatIfDecisionSession? BuildForRewardsScreen(NRewardsScreen screen)
    {
        RunState? state = RunManager.Instance.DebugOnlyGetState();
        Player? me = state != null ? LocalContext.GetMe(state) : null;
        if (state == null || me == null) return null;

        if (RewardsSetField.GetValue(screen) is not RewardsSet rewardsSet)
            return null;

        var cands = new List<WhatIfCandidate>
        {
            new("Current State", Array.Empty<HypotheticalMutation>(), "No extra picks"),
        };

        foreach (Reward reward in rewardsSet.Rewards)
        {
            if (reward.SuccessfullySelected) continue;
            switch (reward)
            {
                case CardReward cr:
                    foreach (CardModel card in cr.Cards)
                    {
                        cands.Add(new WhatIfCandidate(
                            $"+Card: {card.Title}",
                            new[] { new HypotheticalMutation(HypotheticalMutationKind.AddCard, card.Title, Card: card, Upgraded: card.IsUpgraded) },
                            "Card reward"));
                    }
                    break;
                case RelicReward rr when rr.Relic != null:
                    string rTitle = GuideResolver.SafeLocText(rr.Relic.Title, rr.Relic.Id.Entry);
                    cands.Add(new WhatIfCandidate(
                        $"+Relic: {rTitle}",
                        new[] { new HypotheticalMutation(HypotheticalMutationKind.ObtainRelic, rTitle, Relic: rr.Relic) },
                        "Relic reward"));
                    break;
                case PotionReward pr when pr.Potion != null:
                    string pTitle = GuideResolver.SafeLocText(pr.Potion.Title, pr.Potion.Id.Entry);
                    cands.Add(new WhatIfCandidate(
                        $"+Potion: {pTitle}",
                        new[] { new HypotheticalMutation(HypotheticalMutationKind.ProcurePotion, pTitle, Potion: pr.Potion) },
                        "Potion reward"));
                    break;
            }
        }

        AltSeedSession altSeeds = Sessions.GetValue(screen, _ => new AltSeedSession(state.Rng.StringSeed));
        return new WhatIfDecisionSession("Rewards Screen", altSeeds, cands, me.Creature.CurrentHp);
    }

    internal static WhatIfDecisionSession? BuildForMerchant(MerchantInventory? inv, object sessionKey)
    {
        RunState? state = RunManager.Instance.DebugOnlyGetState();
        Player? me = state != null ? LocalContext.GetMe(state) : null;
        if (state == null || me == null || inv == null) return null;

        var cards = new List<ShopSimCardItem>();
        int idx = 0;
        foreach (MerchantCardEntry entry in inv.CharacterCardEntries)
        {
            if (!entry.IsStocked || entry.CreationResult?.Card == null) continue;
            cards.Add(new ShopSimCardItem($"card_{idx++}", entry.CreationResult.Card, entry.Cost, entry.IsOnSale, IsColorless: false));
        }
        foreach (MerchantCardEntry entry in inv.ColorlessCardEntries)
        {
            if (!entry.IsStocked || entry.CreationResult?.Card == null) continue;
            cards.Add(new ShopSimCardItem($"card_{idx++}", entry.CreationResult.Card, entry.Cost, entry.IsOnSale, IsColorless: true));
        }

        var relics = new List<ShopSimRelicItem>();
        idx = 0;
        foreach (MerchantRelicEntry entry in inv.RelicEntries)
        {
            if (!entry.IsStocked || entry.Model == null) continue;
            relics.Add(new ShopSimRelicItem($"relic_{idx++}", entry.Model, entry.Cost));
        }

        var potions = new List<ShopSimPotionItem>();
        idx = 0;
        foreach (MerchantPotionEntry entry in inv.PotionEntries)
        {
            if (!entry.IsStocked || entry.Model == null) continue;
            potions.Add(new ShopSimPotionItem($"potion_{idx++}", entry.Model, entry.Cost));
        }

        int? removalCost = inv.CardRemovalEntry is { IsStocked: true } rem ? rem.Cost : null;
        string? refillRelicName = DetectShopRefillSourceName(state, me, inv);
        var catalog = new ShopSimCatalog(
            me.Gold,
            me.Potions.Count(),
            me.MaxPotionCount,
            cards,
            relics,
            potions,
            removalCost,
            HasShopRefillRelic: refillRelicName != null,
            ShopRefillRelicName: refillRelicName);

        AltSeedSession altSeeds = Sessions.GetValue(sessionKey, _ => new AltSeedSession(state.Rng.StringSeed));
        return new WhatIfDecisionSession(
            "Merchant Shop Package",
            altSeeds,
            new[] { new WhatIfCandidate("Buy Nothing", Array.Empty<HypotheticalMutation>(), $"{me.Gold}g") },
            me.Creature.CurrentHp,
            shopCatalog: catalog);
    }

    private static string? DetectShopRefillSourceName(RunState state, Player me, MerchantInventory inv)
    {
        // Pure read-only check on already-visible merchant entries and active hook listeners (e.g. The Courier).
        // Never touches RunRng/PlayerRng or peeks replacement stock.
        MerchantEntry? sampleEntry =
            inv.CharacterCardEntries.Cast<MerchantEntry>().FirstOrDefault() ??
            inv.ColorlessCardEntries.Cast<MerchantEntry>().FirstOrDefault() ??
            inv.RelicEntries.Cast<MerchantEntry>().FirstOrDefault() ??
            inv.PotionEntries.Cast<MerchantEntry>().FirstOrDefault();
        if (sampleEntry == null)
            return null;

        try
        {
            foreach (AbstractModel listener in state.IterateHookListeners(null))
            {
                if (!listener.ShouldRefillMerchantEntry(sampleEntry, me))
                    continue;
                if (listener is RelicModel relic)
                    return GuideResolver.SafeLocText(relic.Title, relic.Id.Entry);
                return listener.Id.Entry;
            }
        }
        catch
        {
            // Fall through to null if a hook listener throws unexpectedly.
        }

        return null;
    }

    internal static WhatIfDecisionSession? BuildForRestSite(NRestSiteRoom screen)
    {
        RunState? state = RunManager.Instance.DebugOnlyGetState();
        Player? me = state != null ? LocalContext.GetMe(state) : null;
        if (state == null || me == null) return null;

        int healAmt = (int)HealRestSiteOption.GetHealAmount(me);
        var cands = new List<WhatIfCandidate>
        {
            new($"Rest (+{healAmt} HP)",
                new[] { new HypotheticalMutation(HypotheticalMutationKind.HealHp, $"Heal +{healAmt}", Amount: healAmt) },
                $"-> {Math.Min(me.Creature.MaxHp, me.Creature.CurrentHp + healAmt)}/{me.Creature.MaxHp}"),
        };

        for (int i = 0; i < me.Deck.Cards.Count; i++)
        {
            CardModel c = me.Deck.Cards[i];
            if (!c.IsUpgradable) continue;
            cands.Add(new WhatIfCandidate(
                $"Smith {c.Title}",
                new[] { new HypotheticalMutation(HypotheticalMutationKind.UpgradeDeckCard, c.Title, DeckCardIndex: i) },
                "Upgrade"));
        }

        cands.Add(new WhatIfCandidate("Current State (No Action)", Array.Empty<HypotheticalMutation>(), "Baseline"));

        AltSeedSession altSeeds = Sessions.GetValue(screen, _ => new AltSeedSession(state.Rng.StringSeed));
        return new WhatIfDecisionSession("Rest Site", altSeeds, cands, me.Creature.CurrentHp);
    }

    internal static WhatIfDecisionSession? BuildForEventRoom(NEventRoom screen)
    {
        RunState? state = RunManager.Instance.DebugOnlyGetState();
        Player? me = state != null ? LocalContext.GetMe(state) : null;
        if (state == null || me == null) return null;

        EventModel? ev = RunManager.Instance.EventSynchronizer.Events.Count > 0
            ? RunManager.Instance.EventSynchronizer.GetLocalEvent()
            : null;
        string evTitle = ev != null ? GuideResolver.SafeLocText(ev.Title, ev.Id.Entry) : "Event";

        AltSeedSession altSeeds = Sessions.GetValue(screen, _ => new AltSeedSession(state.Rng.StringSeed));
        return new WhatIfDecisionSession(
            $"Event: {evTitle}",
            altSeeds,
            new[] { new WhatIfCandidate("Current Deck", Array.Empty<HypotheticalMutation>(), "Baseline") },
            me.Creature.CurrentHp);
    }
}

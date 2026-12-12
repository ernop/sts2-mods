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
using MegaCrit.Sts2.Core.Logging;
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
        if (rm == null || rm.DailyTime.HasValue || nRun == null || state == null || !rm.IsSingleplayerOrFakeMultiplayer || state.Players.Count != 1)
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

        if (current is NCardRewardSelectionScreen reward && !ReferenceEquals(current, _currentTarget) &&
            CardRewardOptionsField.GetValue(reward) is IReadOnlyList<CardCreationResult> offers &&
            LocalContext.GetMe(state) is { } player)
            LastCardChoiceResolver.Observe(state, player, offers);

        _currentTarget = current;
        EnsureButtonMounted(nRun.GlobalUi);
        if (_button != null && GodotObject.IsInstanceValid(_button))
        {
            _button.Text = current switch
            {
                NMerchantInventory or NMerchantRoom => "Sim Shop Package...",
                NEventRoom => "Test Current Deck...",
                _ => "Simulate Fight...",
            };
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
        Refight.RefightController.RepositionFloatingUi();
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
            FocusMode = Control.FocusModeEnum.All,
            ZIndex = 50,
            Visible = false,
        };
        TrainModeStyle.StyleActionButton(btn, ActionButtonRole.SafeTest, TrainModeStyle.SizeCaption, minHeight: 38f, radius: 6, padH: 14, padV: 4);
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
        // A deferred resize can arrive after the run has left the scene tree.
        if (!ReferenceEquals(_mountedGlobalUi, globalUi) || !ReferenceEquals(_button, btn) ||
            !GodotObject.IsInstanceValid(globalUi) || globalUi.IsQueuedForDeletion() || !globalUi.IsInsideTree() ||
            !GodotObject.IsInstanceValid(btn) || btn.IsQueuedForDeletion() || !btn.IsInsideTree())
            return;

        TrainModeStyle.ComputeUpperRightDockBounds(globalUi, out float topY, out float rightEdge, out _);
        Font? font = TrainModeStyle.FontBold ?? btn.GetThemeDefaultFont();
        float textW = font != null
            ? font.GetStringSize(btn.Text, HorizontalAlignment.Left, -1, TrainModeStyle.SizeCaption).X + 6f
            : btn.Text.Length * 9f;
        float w = Math.Max(168f, textW + 32f);
        const float h = 38f;

        btn.CustomMinimumSize = new Vector2(w, h);
        btn.Size = new Vector2(w, h);
        btn.GlobalPosition = new Vector2(Math.Max(16f, rightEdge - w), topY);
        Refight.RefightController.RepositionFloatingUi();
    }

    private static void OnSimulateButtonPressed()
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || _currentTarget == null)
            return;

        if (RunManager.Instance.DailyTime.HasValue)
            return;
        try
        {
            OpenSimulator();
        }
        catch (Exception ex)
        {
            Log.Error($"[TrainingMode] Could not open decision screen: {ex}");
            if (_button != null && GodotObject.IsInstanceValid(_button))
            {
                _button.Text = "Could not load choices · Retry";
                if (NRun.Instance?.GlobalUi is { } globalUi)
                    PositionButton(globalUi, _button);
            }
        }
    }

    private static void OpenSimulator()
    {
        RunState? liveState = RunManager.Instance.DebugOnlyGetState();
        if (liveState == null)
            throw new InvalidOperationException("The run has ended.");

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

        if (session == null)
            throw new InvalidOperationException("The decision screen changed. Reopen it to refresh choices.");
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

        bool hasCardReward = false;
        foreach (Reward reward in rewardsSet.Rewards)
        {
            if (reward.SuccessfullySelected) continue;
            switch (reward)
            {
                case CardReward:
                    // The reward list hasn't revealed these cards yet.
                    hasCardReward = true;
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
        string title = hasCardReward ? "Rewards · open the card reward to test its cards" : "Rewards";
        return new WhatIfDecisionSession(title, altSeeds, cands, me.Creature.CurrentHp);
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
            cards.Add(new ShopSimCardItem($"card_{idx++}", entry.CreationResult.Card, entry.Cost, entry.IsOnSale, IsColorless: false)
                { BaseCost = SandboxSanitizer.MerchantBaseCost(entry) });
        }
        foreach (MerchantCardEntry entry in inv.ColorlessCardEntries)
        {
            if (!entry.IsStocked || entry.CreationResult?.Card == null) continue;
            cards.Add(new ShopSimCardItem($"card_{idx++}", entry.CreationResult.Card, entry.Cost, entry.IsOnSale, IsColorless: true)
                { BaseCost = SandboxSanitizer.MerchantBaseCost(entry) });
        }

        var relics = new List<ShopSimRelicItem>();
        idx = 0;
        foreach (MerchantRelicEntry entry in inv.RelicEntries)
        {
            if (!entry.IsStocked || entry.Model == null) continue;
            relics.Add(new ShopSimRelicItem($"relic_{idx++}", entry.Model, entry.Cost)
                { BaseCost = SandboxSanitizer.MerchantBaseCost(entry) });
        }

        var potions = new List<ShopSimPotionItem>();
        idx = 0;
        foreach (MerchantPotionEntry entry in inv.PotionEntries)
        {
            if (!entry.IsStocked || entry.Model == null) continue;
            potions.Add(new ShopSimPotionItem($"potion_{idx++}", entry.Model, entry.Cost)
                { BaseCost = SandboxSanitizer.MerchantBaseCost(entry) });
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
            ShopRefillRelicName: refillRelicName)
        {
            RemovalBaseCost = removalCost.HasValue ? SandboxSanitizer.MerchantBaseCost(inv.CardRemovalEntry!) : null,
        };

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

        foreach (AbstractModel listener in state.IterateHookListeners(null))
        {
            if (!listener.ShouldRefillMerchantEntry(sampleEntry, me))
                continue;
            if (listener is RelicModel relic)
                return GuideResolver.SafeLocText(relic.Title, relic.Id.Entry);
            return listener.Id.Entry;
        }

        return null;
    }

    internal static WhatIfDecisionSession? BuildForRestSite(NRestSiteRoom screen)
    {
        RunState? state = RunManager.Instance.DebugOnlyGetState();
        Player? me = state != null ? LocalContext.GetMe(state) : null;
        if (state == null || me == null) return null;

        // Read the options the game already generated. Generating them again can consume RNG.
        var cands = new List<WhatIfCandidate>();
        if (screen.Options.Any(option => option is HealRestSiteOption && option.IsEnabled))
        {
            cands.Add(new WhatIfCandidate("Rest",
                new[] { new HypotheticalMutation(HypotheticalMutationKind.Rest, "Rest") },
                "Heal and resolve rest effects before the fight"));
        }

        if (screen.Options.Any(option => option is SmithRestSiteOption && option.IsEnabled))
        {
            for (int i = 0; i < me.Deck.Cards.Count; i++)
            {
                CardModel c = me.Deck.Cards[i];
                if (!c.IsUpgradable) continue;
                cands.Add(new WhatIfCandidate(
                    $"Smith {c.Title} (#{i + 1})",
                    new[] { new HypotheticalMutation(HypotheticalMutationKind.UpgradeDeckCard, c.Title, Card: c, DeckCardIndex: i) },
                    "Upgrade this copy and resolve smith effects", PreviewCard: c));
            }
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

        EventModel? ev = RunManager.Instance.EventSynchronizer.Events.Any()
            ? RunManager.Instance.EventSynchronizer.GetLocalEvent()
            : null;
        string evTitle = ev != null ? GuideResolver.SafeLocText(ev.Title, ev.Id.Entry) : "Event";

        AltSeedSession altSeeds = Sessions.GetValue(screen, _ => new AltSeedSession(state.Rng.StringSeed));
        return new WhatIfDecisionSession(
            $"Event: {evTitle} · current deck only",
            altSeeds,
            new[] { new WhatIfCandidate("Current Deck", Array.Empty<HypotheticalMutation>(), "Event choices are not applied") },
            me.Creature.CurrentHp);
    }
}

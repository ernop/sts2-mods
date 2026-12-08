using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;

namespace TrainMode.WhatIf;

internal static class WhatIfUiHelper
{
    private const string ButtonMeta = "trainmode_whatif_btn";

    private static readonly FieldInfo CardRewardOptionsField =
        Reflect.Field(typeof(NCardRewardSelectionScreen), "_options");

    private static readonly FieldInfo RewardsSetField =
        Reflect.Field(typeof(NRewardsScreen), "_rewardsSet");

    private static readonly FieldInfo EventModelField =
        Reflect.Field(typeof(NEventRoom), "_event");

    private static readonly ConditionalWeakTable<object, AltSeedSession> Sessions = new();

    internal static void AttachButton(Control host, string buttonName, Func<WhatIfDecisionSession?> sessionFactory)
    {
        if (!ModRuntime.Enabled || !TrainModeConfig.WhatIfSimEnabled || SandboxSession.IsInSandbox)
            return;

        if (!RunManager.Instance.IsSingleplayerOrFakeMultiplayer)
            return;

        RunState? state = RunManager.Instance.DebugOnlyGetState();
        if (state == null || state.Players.Count != 1)
            return;

        if (host.HasMeta(ButtonMeta))
            return;
        host.SetMeta(ButtonMeta, true);

        var btn = new Button
        {
            Name = buttonName,
            Text = "Simulate Fight...",
            CustomMinimumSize = new Vector2(170f, 38f),
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 0f,
            AnchorBottom = 0f,
            OffsetLeft = -200f,
            OffsetRight = -24f,
            OffsetTop = 104f,
            OffsetBottom = 142f,
            ZIndex = 50,
        };
        btn.AddThemeColorOverride("font_color", new Color(0.98f, 0.88f, 0.56f));
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            if (!ModRuntime.Enabled || SandboxSession.IsInSandbox) return;
            RunState? liveState = RunManager.Instance.DebugOnlyGetState();
            if (liveState == null) return;
            WhatIfDecisionSession? session = sessionFactory();
            if (session != null)
                NWhatIfPanel.OpenForSession(session, liveState);
        }));
        host.AddChild(btn);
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
                card.Type.ToString()));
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

    internal static WhatIfDecisionSession? BuildForMerchant(NMerchantInventory screen)
    {
        RunState? state = RunManager.Instance.DebugOnlyGetState();
        Player? me = state != null ? LocalContext.GetMe(state) : null;
        if (state == null || me == null) return null;

        MerchantInventory? inv = screen.Inventory;
        if (inv == null) return null;

        var cands = new List<WhatIfCandidate>
        {
            new("Buy Nothing (Current State)", Array.Empty<HypotheticalMutation>(), $"{me.Gold}g"),
        };

        foreach (MerchantCardEntry entry in inv.CardEntries)
        {
            if (!entry.IsStocked || entry.CreationResult?.Card == null) continue;
            CardModel card = entry.CreationResult.Card;
            string afford = me.Gold >= entry.Cost ? $"{entry.Cost}g" : $"{entry.Cost}g (unaffordable)";
            cands.Add(new WhatIfCandidate(
                $"Buy {card.Title}",
                new[]
                {
                    new HypotheticalMutation(HypotheticalMutationKind.AddCard, card.Title, Card: card, Upgraded: card.IsUpgraded),
                    new HypotheticalMutation(HypotheticalMutationKind.SpendGold, $"{entry.Cost}g", Amount: entry.Cost),
                },
                afford));
        }

        foreach (MerchantRelicEntry entry in inv.RelicEntries)
        {
            if (!entry.IsStocked || entry.Model == null) continue;
            string title = GuideResolver.SafeLocText(entry.Model.Title, entry.Model.Id.Entry);
            cands.Add(new WhatIfCandidate(
                $"Buy Relic: {title}",
                new[]
                {
                    new HypotheticalMutation(HypotheticalMutationKind.ObtainRelic, title, Relic: entry.Model),
                    new HypotheticalMutation(HypotheticalMutationKind.SpendGold, $"{entry.Cost}g", Amount: entry.Cost),
                },
                $"{entry.Cost}g"));
        }

        foreach (MerchantPotionEntry entry in inv.PotionEntries)
        {
            if (!entry.IsStocked || entry.Model == null) continue;
            string title = GuideResolver.SafeLocText(entry.Model.Title, entry.Model.Id.Entry);
            cands.Add(new WhatIfCandidate(
                $"Buy Potion: {title}",
                new[]
                {
                    new HypotheticalMutation(HypotheticalMutationKind.ProcurePotion, title, Potion: entry.Model),
                    new HypotheticalMutation(HypotheticalMutationKind.SpendGold, $"{entry.Cost}g", Amount: entry.Cost),
                },
                $"{entry.Cost}g"));
        }

        if (inv.CardRemovalEntry is { IsStocked: true } removal)
        {
            for (int i = 0; i < me.Deck.Cards.Count; i++)
            {
                CardModel card = me.Deck.Cards[i];
                if (!card.IsRemovable) continue;
                cands.Add(new WhatIfCandidate(
                    $"Remove {card.Title}",
                    new[]
                    {
                        new HypotheticalMutation(HypotheticalMutationKind.RemoveDeckCard, card.Title, DeckCardIndex: i),
                        new HypotheticalMutation(HypotheticalMutationKind.SpendGold, $"{removal.Cost}g", Amount: removal.Cost),
                    },
                    $"{removal.Cost}g"));
            }
        }

        AltSeedSession altSeeds = Sessions.GetValue(screen, _ => new AltSeedSession(state.Rng.StringSeed));
        return new WhatIfDecisionSession("Merchant Shop", altSeeds, cands, me.Creature.CurrentHp);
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

        EventModel? ev = EventModelField.GetValue(screen) as EventModel;
        string evTitle = ev != null ? GuideResolver.SafeLocText(ev.Title, ev.Id.Entry) : "Event";

        AltSeedSession altSeeds = Sessions.GetValue(screen, _ => new AltSeedSession(state.Rng.StringSeed));
        return new WhatIfDecisionSession(
            $"Event: {evTitle}",
            altSeeds,
            new[] { new WhatIfCandidate("Current Deck", Array.Empty<HypotheticalMutation>(), "Baseline") },
            me.Creature.CurrentHp);
    }
}

[HarmonyPatch(typeof(NCardRewardSelectionScreen), "_Ready")]
internal static class NCardRewardSelectionScreen_WhatIfPatch
{
    private static void Postfix(NCardRewardSelectionScreen __instance)
    {
        if (!ModRuntime.Enabled) return;
        try
        {
            WhatIfUiHelper.AttachButton(__instance, "TrainModeCardRewardWhatIf",
                () => WhatIfUiHelper.BuildForCardReward(__instance));
        }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCardRewardSelectionScreen_WhatIfPatch), ex); }
    }
}

[HarmonyPatch(typeof(NRewardsScreen), "_Ready")]
internal static class NRewardsScreen_WhatIfPatch
{
    private static void Postfix(NRewardsScreen __instance)
    {
        if (!ModRuntime.Enabled) return;
        try
        {
            WhatIfUiHelper.AttachButton(__instance, "TrainModeRewardsWhatIf",
                () => WhatIfUiHelper.BuildForRewardsScreen(__instance));
        }
        catch (Exception ex) { ModRuntime.Disable(nameof(NRewardsScreen_WhatIfPatch), ex); }
    }
}

[HarmonyPatch(typeof(NMerchantInventory), "_Ready")]
internal static class NMerchantInventory_WhatIfPatch
{
    private static void Postfix(NMerchantInventory __instance)
    {
        if (!ModRuntime.Enabled) return;
        try
        {
            WhatIfUiHelper.AttachButton(__instance, "TrainModeShopWhatIf",
                () => WhatIfUiHelper.BuildForMerchant(__instance));
        }
        catch (Exception ex) { ModRuntime.Disable(nameof(NMerchantInventory_WhatIfPatch), ex); }
    }
}

[HarmonyPatch(typeof(NRestSiteRoom), "_Ready")]
internal static class NRestSiteRoom_WhatIfPatch
{
    private static void Postfix(NRestSiteRoom __instance)
    {
        if (!ModRuntime.Enabled) return;
        try
        {
            WhatIfUiHelper.AttachButton(__instance, "TrainModeRestWhatIf",
                () => WhatIfUiHelper.BuildForRestSite(__instance));
        }
        catch (Exception ex) { ModRuntime.Disable(nameof(NRestSiteRoom_WhatIfPatch), ex); }
    }
}

[HarmonyPatch(typeof(NEventRoom), "_Ready")]
internal static class NEventRoom_WhatIfPatch
{
    private static void Postfix(NEventRoom __instance)
    {
        if (!ModRuntime.Enabled) return;
        try
        {
            WhatIfUiHelper.AttachButton(__instance, "TrainModeEventWhatIf",
                () => WhatIfUiHelper.BuildForEventRoom(__instance));
        }
        catch (Exception ex) { ModRuntime.Disable(nameof(NEventRoom_WhatIfPatch), ex); }
    }
}

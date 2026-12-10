using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Bellbound.Cards;
using Bellbound.Powers;
using Bellbound.Relics;
using Bellbound.Runtime;
using Bellbound.UI;
using Godot;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.ValueProps;

namespace Bellbound.Core;

internal static class BellboundCmd
{
    internal static int ComputeIncomingPlayerPressure(Player player)
    {
        var state = BellboundCombatState.Get(player);
        if (state.Depth <= 0 || state.PlayerPressureImmuneTurns > 0 || player.Creature.HasPower<HadalPactPower>())
            return 0;

        int valvePenalty = player.Relics.OfType<CrackedPressureValve>().Count() * 1;
        int gaskets = player.Relics.OfType<CopperGaskets>().Count() * 2;
        int plating = player.Creature.GetPowerAmount<RivetedPlatingPower>();
        return Math.Max(0, state.Depth + valvePenalty - gaskets - plating);
    }

    internal static int ComputeEnemyPressureBase(Player player)
    {
        var state = BellboundCombatState.Get(player);
        if (state.Depth <= 0)
            return 0;

        int valveBonus = player.Relics.OfType<CrackedPressureValve>().Count() * 3;
        int mult = player.Creature.HasPower<BenthicPressurePower>() ? 2 : 1;
        return Math.Max(0, (state.Depth + valveBonus) * mult);
    }

    internal static int ComputeEnemyPressure(Player player, Creature enemy)
    {
        int baseDmg = ComputeEnemyPressureBase(player);
        if (baseDmg <= 0)
            return 0;
        return baseDmg + enemy.GetPowerAmount<BrinePower>();
    }

    internal static async Task Dive(PlayerChoiceContext ctx, Player player, int amount, AbstractModel? source = null)
    {
        if (amount <= 0 || player.Creature.IsDead)
            return;

        var state = BellboundCombatState.Get(player);
        state.Depth += amount;
        BellboundCombatState.NotifyDepthChanged(player);
        RefreshDynamicCosts(player);
        BellboundPatches.RefreshAllCombatHealthBars();

        BellboundCombatVfx.SpawnGaseousBurst(player.Creature, new Color("3BE8D2"));
        BellboundCombatVfx.SpawnCallout(player.Creature, $"+{amount} DEPTH", new Color("7FF8FF"));

        var undertow = player.Creature.GetPower<UndertowPower>();
        if (undertow != null && undertow.Amount > 0 && player.Creature.CombatState != null)
        {
            undertow.FlashPower();
            int totalDmg = undertow.Amount * amount;
            Creature? target = player.RunState.Rng.CombatTargets.NextItem(player.Creature.CombatState.HittableEnemies);
            if (target != null && target.IsAlive)
            {
                VfxCmd.PlayOnCreatureCenter(target, "vfx/vfx_attack_blunt");
                await CreatureCmd.Damage(ctx, target, totalDmg, ValueProp.Unpowered, player.Creature, null, null);
            }
        }

        var formation = player.Creature.GetPower<DivingBellFormationPower>();
        if (formation != null && formation.Amount > 0 && player.Creature.CombatState != null)
        {
            formation.FlashPower();
            foreach (Player ally in player.Creature.CombatState.Players.ToList())
            {
                if (ally.Creature.IsAlive)
                    await CreatureCmd.GainBlock(ally.Creature, formation.Amount, ValueProp.Unpowered, null);
            }
        }

        var gauge = player.Relics.OfType<BathymetricGauge>().FirstOrDefault();
        if (gauge != null && state.Depth >= 5 && !state.ReachedDepth5ThisCombat)
        {
            state.ReachedDepth5ThisCombat = true;
            gauge.Flash();
            await PlayerCmd.GainEnergy(1m, player);
            await CardPileCmd.Draw(ctx, 2m, player);
        }
    }

    internal static async Task<int> Rise(PlayerChoiceContext ctx, Player player, int amount, bool triggerSurfaceIfZero = false)
    {
        if (amount <= 0 || player.Creature.IsDead)
            return 0;

        var state = BellboundCombatState.Get(player);
        if (state.Depth <= 0)
            return 0;

        int prev = state.Depth;
        int lost = Math.Min(prev, amount);
        state.Depth -= lost;
        BellboundCombatState.NotifyDepthChanged(player);
        RefreshDynamicCosts(player);
        BellboundPatches.RefreshAllCombatHealthBars();

        if (triggerSurfaceIfZero && state.Depth == 0 && !player.Creature.HasPower<HadalPactPower>())
            await OnSurfaced(ctx, player, prev);
        else if (lost > 0)
            BellboundCombatVfx.SpawnCallout(player.Creature, $"-{lost} DEPTH", new Color("A8F0DF"));

        return lost;
    }

    internal static async Task<int> Surface(PlayerChoiceContext ctx, Player player, AbstractModel? source = null)
    {
        if (player.Creature.IsDead)
            return 0;
        if (player.Creature.HasPower<HadalPactPower>())
            return 0;

        var state = BellboundCombatState.Get(player);
        if (state.Depth <= 0)
            return 0;

        int lost = state.Depth;
        state.Depth = 0;
        BellboundCombatState.NotifyDepthChanged(player);
        RefreshDynamicCosts(player);
        BellboundPatches.RefreshAllCombatHealthBars();
        await OnSurfaced(ctx, player, lost);
        return lost;
    }

    private static async Task OnSurfaced(PlayerChoiceContext ctx, Player player, int depthLost)
    {
        var state = BellboundCombatState.Get(player);
        state.SurfacedThisTurn = true;
        state.LastSurfaceDepthLost = depthLost;

        BellboundPatches.TriggerSurfaceShimmer();
        BellboundCombatVfx.SpawnGaseousBurst(player.Creature, new Color("8CF8FF"));
        BellboundCombatVfx.SpawnCallout(player.Creature, "SURFACE", new Color("F0C878"));

        var abyssalBell = player.Relics.OfType<AbyssalBell>().FirstOrDefault();
        if (abyssalBell != null)
        {
            abyssalBell.Flash();
            await CreatureCmd.GainBlock(player.Creature, 5m, ValueProp.Unpowered, null);
        }
        else
        {
            var brassBell = player.Relics.OfType<BrassBell>().FirstOrDefault();
            if (brassBell != null && state.BrassBellTriggeredThisTurn == 0)
            {
                state.BrassBellTriggeredThisTurn = 1;
                brassBell.Flash();
                await CreatureCmd.GainBlock(player.Creature, 3m, ValueProp.Unpowered, null);
            }
        }

        var tidalEngine = player.Creature.GetPower<TidalEnginePower>();
        if (tidalEngine != null && tidalEngine.Amount > 0)
        {
            tidalEngine.FlashPower();
            int draws = Math.Max(1, tidalEngine.StackCount);
            await CardPileCmd.Draw(ctx, draws, player);
            await CreatureCmd.GainBlock(player.Creature, tidalEngine.Amount, ValueProp.Unpowered, null);
        }

        var dynamo = player.Creature.GetPower<TidalDynamoPower>();
        if (dynamo != null && depthLost >= 3 && player.Creature.CombatState != null)
        {
            dynamo.FlashPower();
            await PlayerCmd.GainEnergy(dynamo.StackCount, player);
            await Ballast.CreateInHand(player, dynamo.Amount, player.Creature.CombatState, player);
        }

        var lantern = player.Creature.GetPower<AbyssalLanternPower>();
        if (lantern != null && lantern.Amount > 0 && player.Creature.CombatState != null)
        {
            lantern.FlashPower();
            await PowerCmd.Apply<BrinePower>(ctx, player.Creature.CombatState.HittableEnemies.ToList(), lantern.Amount, player.Creature, null);
        }

        var formation = player.Creature.GetPower<DivingBellFormationPower>();
        if (formation != null && player.Creature.CombatState != null)
        {
            formation.FlashPower();
            foreach (Player ally in player.Creature.CombatState.Players.ToList())
            {
                if (ally.Creature.IsAlive)
                    await CardPileCmd.Draw(ctx, 1m, ally);
            }
        }
    }

    internal static async Task TriggerPressure(
        PlayerChoiceContext ctx,
        Player player,
        bool hitPlayer,
        IEnumerable<Creature>? specificEnemies = null,
        int repeatEnemyHits = 1)
    {
        var state = BellboundCombatState.Get(player);
        if (state.Depth <= 0 || player.Creature.IsDead || player.Creature.CombatState == null)
            return;

        bool hasUi = NCombatRoom.Instance != null && GodotObject.IsInstanceValid(NCombatRoom.Instance);
        BellboundPatches.PulseCombatDial();

        if (hitPlayer)
        {
            int selfDmg = ComputeIncomingPlayerPressure(player);
            if (selfDmg > 0)
            {
                bool unblocked = selfDmg > player.Creature.Block;
                Color tint = unblocked ? new Color("E86358") : new Color("4CE0CA");
                BellboundCombatVfx.SpawnCallout(player.Creature, $"PRESSURE -{selfDmg}", tint, -110f);
                BellboundCombatVfx.SpawnGaseousBurst(player.Creature, tint);
                if (hasUi)
                    await Cmd.CustomScaledWait(0.10f, 0.22f);

                await CreatureCmd.Damage(ctx, player.Creature, selfDmg, ValueProp.Unpowered, player.Creature, null, null);

                var suit = player.Creature.GetPower<PressurizedSuitPower>();
                if (suit != null && suit.Amount > 0 && player.Creature.IsAlive)
                {
                    suit.FlashPower();
                    await PowerCmd.Apply<BlockNextTurnPower>(ctx, player.Creature, selfDmg * suit.Amount, player.Creature, null);
                }

                if (hasUi)
                    await Cmd.CustomScaledWait(0.10f, 0.22f);
            }
            else if (hasUi)
            {
                BellboundCombatVfx.SpawnCallout(player.Creature, $"DEPTH {state.Depth} PRESSURE", new Color("7FF8FF"), -110f);
                await Cmd.CustomScaledWait(0.08f, 0.16f);
            }
        }

        var vent = player.Creature.GetPower<HydrothermalVentPower>();
        for (int hit = 0; hit < repeatEnemyHits; hit++)
        {
            List<Creature> targets = (specificEnemies ?? player.Creature.CombatState.HittableEnemies)
                .Where(e => e.IsAlive)
                .ToList();

            foreach (Creature enemy in targets)
            {
                if (!enemy.IsAlive)
                    continue;

                var brine = enemy.GetPower<BrinePower>();
                if (brine != null)
                    brine.FlashPower();

                int dmg = ComputeEnemyPressure(player, enemy);
                if (dmg > 0)
                {
                    Color eTint = brine != null ? new Color("54E88B") : new Color("2BD4BE");
                    BellboundCombatVfx.SpawnGaseousBurst(enemy, eTint);
                    await CreatureCmd.Damage(ctx, enemy, dmg, ValueProp.Unpowered, player.Creature, null, null);
                }
                if (vent != null && vent.Amount > 0 && enemy.IsAlive)
                {
                    vent.FlashPower();
                    await PowerCmd.Apply<BrinePower>(ctx, enemy, vent.Amount, player.Creature, null);
                }

                if (hasUi && enemy.IsAlive)
                    await Cmd.CustomScaledWait(0.06f, 0.14f);
            }
        }

        if (hasUi)
            await Cmd.CustomScaledWait(0.08f, 0.20f);
    }

    internal static async Task<IReadOnlyList<CardModel>> Salvage(
        PlayerChoiceContext ctx,
        Player player,
        int maxCount,
        LocString selectionPrompt,
        bool upTo = false,
        Func<CardModel, bool>? extraFilter = null,
        bool random = false,
        Action<CardModel>? onEachCard = null)
    {
        if (maxCount <= 0 || player.Creature.IsDead)
            return Array.Empty<CardModel>();

        var state = BellboundCombatState.Get(player);
        CardPile discard = PileType.Discard.GetPile(player);
        CardPile hand = PileType.Hand.GetPile(player);
        int handRoom = CardPile.MaxCardsInHand - hand.Cards.Count;
        if (handRoom <= 0)
            return Array.Empty<CardModel>();

        bool Filter(CardModel c) =>
            !state.SalvagedCardsThisTurn.Contains(c) && (extraFilter == null || extraFilter(c));

        List<CardModel> eligible = discard.Cards.Where(Filter).ToList();
        if (eligible.Count == 0)
            return Array.Empty<CardModel>();

        int limit = Math.Min(maxCount, Math.Min(eligible.Count, handRoom));
        List<CardModel> picked;
        if (random)
        {
            picked = new List<CardModel>();
            var pool = new List<CardModel>(eligible);
            for (int i = 0; i < limit && pool.Count > 0; i++)
            {
                CardModel? next = player.RunState.Rng.CombatCardSelection.NextItem(pool);
                if (next == null) break;
                pool.Remove(next);
                picked.Add(next);
            }
        }
        else
        {
            int minPick = upTo ? 0 : limit;
            var prefs = new CardSelectorPrefs(selectionPrompt, minPick, limit);
            picked = (await CardSelectCmd.FromCombatPile(ctx, discard, player, prefs, Filter)).ToList();
        }

        if (picked.Count == 0)
            return picked;

        foreach (CardModel card in picked)
        {
            state.SalvagedCardsThisTurn.Add(card);
            state.SalvagedCountThisTurn++;
            await CardPileCmd.Add(card, PileType.Hand);
            onEachCard?.Invoke(card);
            await OnCardSalvaged(ctx, player, card);
        }

        return picked;
    }

    private static async Task OnCardSalvaged(PlayerChoiceContext ctx, Player player, CardModel card)
    {
        var state = BellboundCombatState.Get(player);

        var gaff = player.Relics.OfType<SalvagersGaff>().FirstOrDefault();
        if (gaff != null && player.Creature.CombatState != null)
        {
            gaff.Flash();
            Creature? target = player.RunState.Rng.CombatTargets.NextItem(player.Creature.CombatState.HittableEnemies);
            if (target != null && target.IsAlive)
            {
                VfxCmd.PlayOnCreatureCenter(target, "vfx/vfx_attack_blunt");
                await CreatureCmd.Damage(ctx, target, 4m, ValueProp.Unpowered, player.Creature, null, null);
            }
        }

        var winch = player.Creature.GetPower<EndlessWinchPower>();
        if (winch != null && state.SalvagedCountThisTurn == 1 && player.Creature.CombatState != null)
        {
            winch.FlashPower();
            await CreatureCmd.GainBlock(player.Creature, winch.BlockTotal, ValueProp.Unpowered, null);
            Creature? target = player.RunState.Rng.CombatTargets.NextItem(player.Creature.CombatState.HittableEnemies);
            if (target != null && target.IsAlive)
            {
                VfxCmd.PlayOnCreatureCenter(target, "vfx/vfx_attack_blunt");
                await CreatureCmd.Damage(ctx, target, winch.DamageTotal, ValueProp.Unpowered, player.Creature, null, null);
            }
        }

        var scavenger = player.Creature.GetPower<SeafloorScavengerPower>();
        if (scavenger != null && state.SalvageScavengerTriggersThisTurn < scavenger.Amount)
        {
            state.SalvageScavengerTriggersThisTurn++;
            scavenger.FlashPower();
            await Dive(ctx, player, 1, scavenger);
            await CardPileCmd.Draw(ctx, 1m, player);
        }
    }

    internal static void RefreshDynamicCosts(Player player)
    {
        // SunkenAnchor uses TryModifyEnergyCostInCombat (CostModifiers.Global)
        // which NCard queries dynamically when displaying/updating visuals.
        foreach (CardModel card in PileType.Hand.GetPile(player).Cards)
        {
            if (card is SunkenAnchor)
                card.InvokeEnergyCostChanged();
        }
    }
}

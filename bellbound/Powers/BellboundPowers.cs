using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Bellbound.Cards;
using Bellbound.Core;
using Bellbound.Runtime;
using Bellbound.UI;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

namespace Bellbound.Powers;

public abstract class BellboundPower : PowerModel
{
    internal void FlashPower() => Flash();

    public override Task AfterApplied(Creature? applier, CardModel? cardSource)
    {
        BellboundPatches.RefreshAllCombatHealthBars();
        return Task.CompletedTask;
    }

    public override Task AfterPowerAmountChanged(PlayerChoiceContext choiceContext, PowerModel power, decimal amount, Creature? applier, CardModel? cardSource)
    {
        BellboundPatches.RefreshAllCombatHealthBars();
        return Task.CompletedTask;
    }

    public override Task AfterRemoved(Creature oldOwner)
    {
        BellboundPatches.RefreshAllCombatHealthBars();
        return Task.CompletedTask;
    }
}

public sealed class BrinePower : BellboundPower
{
    public override PowerType Type => PowerType.Debuff;

    public override PowerStackType StackType => PowerStackType.Counter;

    public override decimal ModifyDamageAdditive(Creature? target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource, CardPlay? cardPlay)
    {
        if (target != base.Owner)
            return 0m;
        if (!props.IsPoweredAttack())
            return 0m;
        return base.Amount;
    }

    public override async Task AfterSideTurnEnd(PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants)
    {
        if (side != base.Owner.Side || !base.Owner.IsAlive)
            return;

        bool condensed = base.CombatState.Players.Any(p =>
            p.Creature.IsAlive
            && p.Creature.HasPower<BrineCondenserPower>()
            && BellboundCombatState.Get(p).Depth >= 3);

        if (!condensed)
            await PowerCmd.Decrement(this);
    }

    public override Task AfterApplied(Creature? applier, CardModel? cardSource)
    {
        BellboundCombatVfx.SpawnGaseousBurst(base.Owner, new Color("54E88B"));
        BellboundPatches.RefreshAllCombatHealthBars();
        return Task.CompletedTask;
    }

    public override Task AfterPowerAmountChanged(PlayerChoiceContext choiceContext, PowerModel power, decimal amount, Creature? applier, CardModel? cardSource)
    {
        if (power == this && amount > 0)
            BellboundCombatVfx.SpawnGaseousBurst(base.Owner, new Color("54E88B"));
        BellboundPatches.RefreshAllCombatHealthBars();
        return Task.CompletedTask;
    }

    public override Task AfterRemoved(Creature oldOwner)
    {
        BellboundPatches.RefreshAllCombatHealthBars();
        return Task.CompletedTask;
    }
}

public sealed class RivetedPlatingPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;
    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[] { BellboundHoverTips.Depth };
}

public sealed class TidalEnginePower : BellboundPower
{
    public int StackCount { get; set; }

    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Draws", 1m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Surface,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    internal void RegisterStack()
    {
        StackCount += 1;
        base.DynamicVars["Draws"].BaseValue = StackCount;
    }
}

public sealed class RustAuraPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>()
    };

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player == base.Owner.Player && base.AmountOnTurnStart > 0 && base.CombatState != null)
        {
            Flash();
            await PowerCmd.Apply<BrinePower>(choiceContext, base.CombatState.HittableEnemies.ToList(), base.Amount, base.Owner, null);
        }
    }
}

public sealed class EndlessWinchPower : BellboundPower
{
    public int BlockTotal { get; set; }
    public int DamageTotal { get; set; }

    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("WinchDamage", 0m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Salvage,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    internal void AddStats(int block, int damage)
    {
        BlockTotal += block;
        DamageTotal += damage;
        base.DynamicVars["WinchDamage"].BaseValue = DamageTotal;
    }
}

public sealed class SinkingFeelingPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive
    };

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player == base.Owner.Player && base.AmountOnTurnStart > 0)
        {
            Flash();
            await BellboundCmd.Dive(choiceContext, player, base.Amount, this);
        }
    }
}

public sealed class HeavyBilgePower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromCard<Ballast>()
    };

    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (cardPlay.Card.Owner.Creature == base.Owner && cardPlay.Card is Ballast && base.CombatState != null)
        {
            Flash();
            await CreatureCmd.Damage(choiceContext, base.CombatState.HittableEnemies.ToList(), base.Amount, ValueProp.Unpowered, base.Owner);
        }
    }
}

public sealed class PressurizedSuitPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };
}

public sealed class SeafloorScavengerPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Salvage,
        BellboundHoverTips.Dive
    };
}

public sealed class BrineCondenserPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Single;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.FromPower<BrinePower>()
    };
}

public sealed class BathyspherePower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player == base.Owner.Player && base.AmountOnTurnStart > 0)
            await PowerCmd.Decrement(this);
    }
}

public sealed class AbyssalFormPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive,
        HoverTipFactory.FromCard<Ballast>(),
        BellboundHoverTips.Depth
    };

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player == base.Owner.Player && base.AmountOnTurnStart > 0 && base.CombatState != null)
        {
            Flash();
            await BellboundCmd.Dive(choiceContext, player, 2 * base.Amount, this);
            await Ballast.CreateInHand(player, base.Amount, base.CombatState, player);
        }
    }
}

public sealed class BenthicPressurePower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Single;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };
}

public sealed class TidalDynamoPower : BellboundPower
{
    public int StackCount { get; set; }

    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Surface,
        BellboundHoverTips.Depth,
        HoverTipFactory.FromCard<Ballast>()
    };

    internal void RegisterStack()
    {
        StackCount += 1;
    }
}

public sealed class BarnacleCarapacePower : BellboundPower
{
    public int Threshold { get; set; } = 4;
    public int DexGain { get; set; }

    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Threshold", 4m),
        new IntVar("DexGain", 1m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.FromPower<DexterityPower>(),
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    internal void RegisterStack(int threshold)
    {
        Threshold = Math.Min(Threshold, threshold);
        DexGain += 1;
        base.DynamicVars["Threshold"].BaseValue = Threshold;
        base.DynamicVars["DexGain"].BaseValue = DexGain;
    }

    public override async Task BeforeSideTurnEndEarly(PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants)
    {
        if (side != CombatSide.Player || !base.Owner.IsPlayer || !base.Owner.IsAlive)
            return;

        if (BellboundCombatState.Get(base.Owner.Player!).Depth >= Threshold)
        {
            Flash();
            await PowerCmd.Apply<DexterityPower>(choiceContext, base.Owner, Math.Max(1, DexGain), base.Owner, null);
            await CreatureCmd.GainBlock(base.Owner, base.Amount, ValueProp.Unpowered, null);
        }
    }
}

public sealed class HydrothermalVentPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.FromPower<BrinePower>()
    };
}

public sealed class SeafloorReliquaryPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Salvage
    };

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player == base.Owner.Player && base.AmountOnTurnStart > 0)
        {
            Flash();
            await BellboundCmd.Salvage(
                choiceContext,
                player,
                base.Amount,
                new LocString("powers", base.Id.Entry + ".title"),
                upTo: false,
                extraFilter: null,
                random: true,
                onEachCard: c => c.EnergyCost.AddThisTurnOrUntilPlayed(-1));
        }
    }
}

public sealed class AbyssalLanternPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Surface,
        HoverTipFactory.FromPower<BrinePower>()
    };

    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (cardPlay.Card.Owner.Creature == base.Owner && cardPlay.Card.Type == CardType.Power && base.CombatState != null)
        {
            Flash();
            await PowerCmd.Apply<BrinePower>(choiceContext, base.CombatState.HittableEnemies.ToList(), base.Amount, base.Owner, null);
        }
    }
}

public sealed class TitaniumBellPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    public override decimal ModifyBlockAdditive(Creature target, decimal block, ValueProp props, CardModel? cardSource, CardPlay? cardPlay)
    {
        if (cardSource == null || cardSource.Owner.Creature != base.Owner)
            return 0m;
        if (!props.IsPoweredCardOrMonsterMoveBlock())
            return 0m;

        int depth = BellboundCombatState.Get(base.Owner.Player!).Depth;
        int steps = depth / 3;
        return steps > 0 ? steps * (decimal)base.Amount : 0m;
    }
}

public sealed class UndertowPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive
    };
}

public sealed class DivingBellFormationPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive,
        BellboundHoverTips.Surface,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };
}

public sealed class HadalPactPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Single;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        BellboundHoverTips.Dive,
        BellboundHoverTips.Surface
    };

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player == base.Owner.Player && base.AmountOnTurnStart > 0)
        {
            Flash();
            await BellboundCmd.Dive(choiceContext, player, 3, this);
        }
    }
}

public sealed class SaltCrustThornsPower : BellboundPower
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>()
    };

    public override async Task AfterDamageReceived(PlayerChoiceContext choiceContext, Creature target, DamageResult _, ValueProp props, Creature? dealer, CardModel? __)
    {
        if (target == base.Owner && dealer != null && dealer != base.Owner && dealer.IsAlive && props.IsPoweredAttack())
            await PowerCmd.Apply<BrinePower>(choiceContext, dealer, base.Amount, base.Owner, null);
    }

    public override async Task AfterSideTurnEnd(PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants)
    {
        if (side != base.Owner.Side)
            await PowerCmd.Remove(this);
    }
}

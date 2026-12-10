using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Bellbound.Core;
using Bellbound.Powers;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

namespace Bellbound.Cards;

public sealed class KrakensGrasp : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new DamageVar(12m, ValueProp.Move),
        new PowerVar<BrinePower>(4m),
        new IntVar("Dive", 3m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>(),
        BellboundHoverTips.Dive
    };

    public KrakensGrasp()
        : base(2, CardType.Attack, CardRarity.Rare, TargetType.AnyEnemy)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(base.DynamicVars.Damage.BaseValue).FromCard(this, cardPlay).Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_heavy_blunt", null, "blunt_attack.mp3").Execute(choiceContext);
        await PowerCmd.Apply<BrinePower>(choiceContext, cardPlay.Target, base.DynamicVars["BrinePower"].BaseValue, base.Owner.Creature, this);
        await BellboundCmd.Dive(choiceContext, base.Owner, base.DynamicVars["Dive"].IntValue, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Damage.UpgradeValueBy(4m);
        base.DynamicVars["BrinePower"].UpgradeValueBy(2m);
    }
}

public sealed class LeviathanBreach : BellboundCard
{
    protected override bool ShouldGlowGoldInternal => CurrentDepth > 0;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new CalculationBaseVar(0m),
        new ExtraDamageVar(8m),
        new CalculatedDamageVar(ValueProp.Move).WithMultiplier((card, _) => card.Owner != null ? BellboundCombatState.Get(card.Owner).Depth : 0)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Surface,
        BellboundHoverTips.Depth
    };

    public LeviathanBreach()
        : base(2, CardType.Attack, CardRarity.Rare, TargetType.AllEnemies)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        int lost = await BellboundCmd.Surface(choiceContext, base.Owner, this);
        if (lost > 0)
        {
            decimal dmg = base.DynamicVars.CalculationExtra.BaseValue * lost;
            await DamageCmd.Attack(dmg).FromCard(this, cardPlay)
                .TargetingAllOpponents(base.CombatState!)
                .WithHitFx("vfx/vfx_giant_horizontal_slash").Execute(choiceContext);
        }
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.ExtraDamage.UpgradeValueBy(3m);
    }
}

public sealed class AbyssalCrush : BellboundCard
{
    protected override bool ShouldGlowGoldInternal => CurrentDepth > 0;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new DamageVar(20m, ValueProp.Move),
        new HitCountVar(2)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };

    public AbyssalCrush()
        : base(3, CardType.Attack, CardRarity.Rare, TargetType.AnyEnemy)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(base.DynamicVars.Damage.BaseValue).FromCard(this, cardPlay).Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_heavy_blunt", null, "blunt_attack.mp3").Execute(choiceContext);
        if (cardPlay.Target.IsAlive)
        {
            await BellboundCmd.TriggerPressure(
                choiceContext,
                base.Owner,
                hitPlayer: false,
                specificEnemies: new[] { cardPlay.Target },
                repeatEnemyHits: base.DynamicVars.HitCount.IntValue);
        }
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Damage.UpgradeValueBy(6m);
        base.DynamicVars.HitCount.UpgradeValueBy(1m);
    }
}

public sealed class Maelstrom : BellboundCard
{
    protected override bool HasEnergyCostX => true;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new DamageVar(5m, ValueProp.Move),
        new IntVar("BonusDive", 0m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive
    };

    public Maelstrom()
        : base(0, CardType.Attack, CardRarity.Rare, TargetType.AllEnemies)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        int x = ResolveEnergyXValue();
        if (x > 0)
        {
            await DamageCmd.Attack(base.DynamicVars.Damage.BaseValue)
                .WithHitCount(x)
                .FromCard(this, cardPlay)
                .TargetingAllOpponents(base.CombatState!)
                .WithHitFx("vfx/vfx_giant_horizontal_slash")
                .Execute(choiceContext);
        }
        int dive = x + base.DynamicVars["BonusDive"].IntValue;
        if (dive > 0)
            await BellboundCmd.Dive(choiceContext, base.Owner, dive, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Damage.UpgradeValueBy(2m);
        base.DynamicVars["BonusDive"].UpgradeValueBy(1m);
    }
}

public sealed class HarpoonBarrage : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new DamageVar(4m, ValueProp.Move),
        new HitCountVar(4)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>(),
        BellboundHoverTips.Dive
    };

    public HarpoonBarrage()
        : base(2, CardType.Attack, CardRarity.Rare, TargetType.AnyEnemy)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        int hits = base.DynamicVars.HitCount.IntValue;
        for (int i = 0; i < hits; i++)
        {
            if (!cardPlay.Target.IsAlive)
                break;
            bool hadBrine = cardPlay.Target.HasPower<BrinePower>();
            await DamageCmd.Attack(base.DynamicVars.Damage.BaseValue)
                .FromCard(this, cardPlay)
                .Targeting(cardPlay.Target)
                .WithHitFx("vfx/vfx_attack_slash")
                .Execute(choiceContext);
            if (hadBrine)
                await BellboundCmd.Dive(choiceContext, base.Owner, 1, this);
        }
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Damage.UpgradeValueBy(1m);
    }
}

public sealed class DeadweightDrop : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new CalculationBaseVar(12m),
        new ExtraDamageVar(4m),
        new CalculatedDamageVar(ValueProp.Move).WithMultiplier((card, _) => card.Owner != null ? BellboundCombatState.Get(card.Owner).BallastPlayedThisCombat : 0)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromCard<Ballast>()
    };

    public DeadweightDrop()
        : base(2, CardType.Attack, CardRarity.Rare, TargetType.AnyEnemy)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(base.DynamicVars.CalculatedDamage).FromCard(this, cardPlay).Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_heavy_blunt", null, "blunt_attack.mp3").Execute(choiceContext);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.CalculationBase.UpgradeValueBy(4m);
        base.DynamicVars.ExtraDamage.UpgradeValueBy(2m);
    }
}

public sealed class TheBends : BellboundCard
{
    protected override bool ShouldGlowGoldInternal => SurfacedThisTurn;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new DamageVar(8m, ValueProp.Move)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Surface,
        HoverTipFactory.FromPower<BrinePower>(),
        BellboundHoverTips.Depth
    };

    public TheBends()
        : base(1, CardType.Attack, CardRarity.Rare, TargetType.AnyEnemy)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(base.DynamicVars.Damage.BaseValue).FromCard(this, cardPlay).Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_attack_slash").Execute(choiceContext);

        var state = BellboundCombatState.Get(base.Owner);
        if (state.SurfacedThisTurn && cardPlay.Target.IsAlive)
        {
            if (state.LastSurfaceDepthLost > 0)
                await PowerCmd.Apply<BrinePower>(choiceContext, cardPlay.Target, state.LastSurfaceDepthLost, base.Owner.Creature, this);
            if (cardPlay.Target.IsAlive)
            {
                await DamageCmd.Attack(base.DynamicVars.Damage.BaseValue).FromCard(this, cardPlay).Targeting(cardPlay.Target)
                    .WithHitFx("vfx/vfx_attack_blunt", null, "blunt_attack.mp3").Execute(choiceContext);
            }
        }
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Damage.UpgradeValueBy(4m);
    }
}

public sealed class Hullbreaker : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new DamageVar(16m, ValueProp.Move),
        new PowerVar<BrinePower>(3m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>(),
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    public Hullbreaker()
        : base(2, CardType.Attack, CardRarity.Rare, TargetType.AnyEnemy)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        if (cardPlay.Target.Block > 0)
            await CreatureCmd.LoseBlock(choiceContext, cardPlay.Target, cardPlay.Target.Block, base.Owner.Creature);
        await DamageCmd.Attack(base.DynamicVars.Damage.BaseValue).FromCard(this, cardPlay).Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_heavy_blunt", null, "blunt_attack.mp3").Execute(choiceContext);
        if (cardPlay.Target.IsAlive)
            await PowerCmd.Apply<BrinePower>(choiceContext, cardPlay.Target, base.DynamicVars["BrinePower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Damage.UpgradeValueBy(6m);
        base.DynamicVars["BrinePower"].UpgradeValueBy(2m);
    }
}

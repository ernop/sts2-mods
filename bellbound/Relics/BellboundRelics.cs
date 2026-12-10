using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Bellbound.Cards;
using Bellbound.Core;
using Bellbound.Powers;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

namespace Bellbound.Relics;

public abstract class BellboundRelic : RelicModel
{
}

public sealed class BrassBell : BellboundRelic
{
    public override RelicRarity Rarity => RelicRarity.Starter;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Dive", 1m),
        new BlockVar(3m, ValueProp.Unpowered)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive,
        BellboundHoverTips.Surface,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    public override async Task BeforeCombatStart()
    {
        Flash();
        await BellboundCmd.Dive(new ThrowingPlayerChoiceContext(), base.Owner, 1, this);
    }
}

public sealed class AbyssalBell : BellboundRelic
{
    public override RelicRarity Rarity => RelicRarity.Starter;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Dive", 2m),
        new BlockVar(5m, ValueProp.Unpowered)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive,
        BellboundHoverTips.Surface,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    public override async Task BeforeCombatStart()
    {
        Flash();
        await BellboundCmd.Dive(new ThrowingPlayerChoiceContext(), base.Owner, 2, this);
    }
}

public sealed class RustyCompass : BellboundRelic
{
    public override RelicRarity Rarity => RelicRarity.Common;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<BrinePower>(2m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>()
    };

    public override async Task BeforeCombatStart()
    {
        if (base.Owner.Creature.CombatState == null)
            return;
        Flash();
        await PowerCmd.Apply<BrinePower>(
            new ThrowingPlayerChoiceContext(),
            base.Owner.Creature.CombatState.HittableEnemies.ToList(),
            base.DynamicVars["BrinePower"].BaseValue,
            base.Owner.Creature,
            null);
    }
}

public sealed class CopperGaskets : BellboundRelic
{
    public override RelicRarity Rarity => RelicRarity.Uncommon;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Reduction", 2m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };
}

public sealed class SalvagersGaff : BellboundRelic
{
    public override RelicRarity Rarity => RelicRarity.Uncommon;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new DamageVar(4m, ValueProp.Unpowered)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Salvage
    };
}

public sealed class BathymetricGauge : BellboundRelic
{
    public override RelicRarity Rarity => RelicRarity.Rare;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Threshold", 5m),
        new EnergyVar(1),
        new CardsVar(2)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.ForEnergy(this)
    };
}

public sealed class BioluminescentLure : BellboundRelic
{
    private Dictionary<Creature, int> _brineOnDying = new();

    public override RelicRarity Rarity => RelicRarity.Rare;

    protected override void AfterCloned()
    {
        base.AfterCloned();
        _brineOnDying = new Dictionary<Creature, int>();
    }

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>()
    };

    public override Task BeforeDeath(Creature creature)
    {
        if (creature.IsEnemy)
        {
            int amt = creature.GetPowerAmount<BrinePower>();
            if (amt > 0)
                _brineOnDying[creature] = amt;
        }
        return Task.CompletedTask;
    }

    public override async Task AfterDeath(PlayerChoiceContext choiceContext, Creature creature, CardModel? source, bool wasRemovalPrevented, float deathAnimLength)
    {
        if (!_brineOnDying.Remove(creature, out int amt) || wasRemovalPrevented || amt <= 0)
            return;
        if (base.Owner.Creature.CombatState == null)
            return;

        Creature? nextTarget = base.Owner.RunState.Rng.CombatTargets.NextItem(
            base.Owner.Creature.CombatState.HittableEnemies.Where(e => e != creature && e.IsAlive));
        if (nextTarget != null)
        {
            Flash();
            await PowerCmd.Apply<BrinePower>(choiceContext, nextTarget, amt, base.Owner.Creature, null);
        }
    }
}

public sealed class LeadBallastBelt : BellboundRelic
{
    public override RelicRarity Rarity => RelicRarity.Rare;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new CardsVar(1)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.FromCard<Ballast>()
    };

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player == base.Owner && BellboundCombatState.Get(player).Depth == 0 && player.Creature.CombatState != null)
        {
            Flash();
            await Ballast.CreateInHand(player, 1, player.Creature.CombatState, player);
        }
    }
}

public sealed class CrackedPressureValve : BellboundRelic
{
    public override RelicRarity Rarity => RelicRarity.Shop;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("EnemyBonus", 3m),
        new IntVar("SelfPenalty", 1m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };
}

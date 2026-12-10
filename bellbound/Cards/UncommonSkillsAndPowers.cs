using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Bellbound.Core;
using Bellbound.Powers;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

namespace Bellbound.Cards;

// ---- Uncommon Solo Skills (14) ----

public sealed class BallastTank : BellboundCard
{
    public override bool GainsBlock => true;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new BlockVar(6m, ValueProp.Move),
        new CardsVar(2)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromCard<Ballast>()
    };

    public BallastTank()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.GainBlock(base.Owner.Creature, base.DynamicVars.Block, cardPlay);
        await Ballast.CreateInHand(base.Owner, base.DynamicVars.Cards.IntValue, base.CombatState!, base.Owner);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Block.UpgradeValueBy(3m);
    }
}

public sealed class Jettison : BellboundCard
{
    public override bool GainsBlock => true;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new BlockVar(5m, ValueProp.Move),
        new IntVar("Rise", 1m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Rise,
        BellboundHoverTips.Surface
    };

    public Jettison()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        int handCount = PileType.Hand.GetPile(base.Owner).Cards.Count;
        var chosen = (await CardSelectCmd.FromHand(
            choiceContext,
            base.Owner,
            new CardSelectorPrefs(base.SelectionScreenPrompt, 0, handCount),
            null,
            this)).ToList();

        foreach (CardModel c in chosen)
            await CardCmd.Exhaust(choiceContext, c);

        if (chosen.Count > 0)
        {
            await CreatureCmd.GainBlock(base.Owner.Creature, base.DynamicVars.Block.BaseValue * chosen.Count, ValueProp.Move, cardPlay);
            await BellboundCmd.Rise(choiceContext, base.Owner, chosen.Count, triggerSurfaceIfZero: true);
        }
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Block.UpgradeValueBy(2m);
    }
}

public sealed class DeepHaul : BellboundCard
{
    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new CardsVar(2)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Salvage
    };

    public DeepHaul()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await BellboundCmd.Salvage(
            choiceContext,
            base.Owner,
            base.DynamicVars.Cards.IntValue,
            base.SelectionScreenPrompt,
            upTo: true,
            onEachCard: c => c.EnergyCost.AddThisTurnOrUntilPlayed(-1));
    }

    protected override void OnUpgrade()
    {
        base.EnergyCost.UpgradeBy(-1);
    }
}

public sealed class CorrosiveBilge : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<BrinePower>(4m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>()
    };

    public CorrosiveBilge()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.AnyEnemy)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await PowerCmd.Apply<BrinePower>(choiceContext, cardPlay.Target, base.DynamicVars["BrinePower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["BrinePower"].UpgradeValueBy(2m);
    }
}

public sealed class Airlock : BellboundCard
{
    public override bool GainsBlock => true;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new BlockVar(15m, ValueProp.Move)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };

    public Airlock()
        : base(2, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.GainBlock(base.Owner.Creature, base.DynamicVars.Block, cardPlay);
        var state = BellboundCombatState.Get(base.Owner);
        if (state.PlayerPressureImmuneTurns < 1)
            state.PlayerPressureImmuneTurns = 1;
        await PowerCmd.Apply<BathyspherePower>(choiceContext, base.Owner.Creature, 1m, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Block.UpgradeValueBy(5m);
    }
}

public sealed class SiphonDepth : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Dive", 3m),
        new CardsVar(1)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive
    };

    public SiphonDepth()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await BellboundCmd.Dive(choiceContext, base.Owner, base.DynamicVars["Dive"].IntValue, this);
        await CardPileCmd.Draw(choiceContext, base.DynamicVars.Cards.BaseValue, base.Owner);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["Dive"].UpgradeValueBy(1m);
    }
}

public sealed class Thermocline : BellboundCard
{
    private int Step => base.IsUpgraded ? 2 : 3;
    private int MaxEnergyGain => base.IsUpgraded ? 4 : 3;

    protected override bool ShouldGlowGoldInternal => CurrentDepth >= Step;

    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Step", 3m),
        new IntVar("MaxEnergy", 3m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Surface,
        BellboundHoverTips.Depth,
        base.EnergyHoverTip
    };

    public Thermocline()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        int lost = await BellboundCmd.Surface(choiceContext, base.Owner, this);
        int gain = Math.Min(MaxEnergyGain, lost / Step);
        if (gain > 0)
            await PlayerCmd.GainEnergy(gain, base.Owner);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["Step"].UpgradeValueBy(-1m);
        base.DynamicVars["MaxEnergy"].UpgradeValueBy(1m);
    }
}

public sealed class ReinforceSeam : BellboundCard
{
    public override bool GainsBlock => true;

    protected override bool ShouldGlowGoldInternal => CurrentDepth >= 3;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new BlockVar(8m, ValueProp.Move),
        new BlockVar("BonusBlock", 4m, ValueProp.Move)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };

    public ReinforceSeam()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.GainBlock(base.Owner.Creature, base.DynamicVars.Block, cardPlay);
        if (CurrentDepth >= 3)
            await CreatureCmd.GainBlock(base.Owner.Creature, base.DynamicVars["BonusBlock"].BaseValue, ValueProp.Move, cardPlay);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Block.UpgradeValueBy(3m);
        base.DynamicVars["BonusBlock"].UpgradeValueBy(2m);
    }
}

public sealed class SunkenCache : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new CardsVar(2),
        new IntVar("Dive", 2m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive
    };

    public SunkenCache()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CardPileCmd.Draw(choiceContext, base.DynamicVars.Cards.BaseValue, base.Owner);
        var discarded = (await CardSelectCmd.FromHandForDiscard(
            choiceContext,
            base.Owner,
            new CardSelectorPrefs(CardSelectorPrefs.DiscardSelectionPrompt, 1),
            null,
            this)).ToList();
        await CardCmd.Discard(choiceContext, discarded);

        bool dive = discarded.Any(c => !c.EnergyCost.CostsX && c.EnergyCost.GetWithModifiers(CostModifiers.All) >= 1);
        if (dive)
            await BellboundCmd.Dive(choiceContext, base.Owner, base.DynamicVars["Dive"].IntValue, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Cards.UpgradeValueBy(1m);
    }
}

public sealed class HydrostaticLock : BellboundCard
{
    protected override bool ShouldGlowGoldInternal => CurrentDepth >= 3;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<WeakPower>(2m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.FromPower<WeakPower>()
    };

    public HydrostaticLock()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.AnyEnemy)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        if (CurrentDepth >= 3 && base.CombatState != null)
            await PowerCmd.Apply<WeakPower>(choiceContext, base.CombatState.HittableEnemies, base.DynamicVars["WeakPower"].BaseValue, base.Owner.Creature, this);
        else
            await PowerCmd.Apply<WeakPower>(choiceContext, cardPlay.Target, base.DynamicVars["WeakPower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["WeakPower"].UpgradeValueBy(1m);
    }
}

public sealed class SaltCrust : BellboundCard
{
    public override bool GainsBlock => true;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new BlockVar(5m, ValueProp.Move),
        new PowerVar<BrinePower>(2m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>()
    };

    public SaltCrust()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.GainBlock(base.Owner.Creature, base.DynamicVars.Block, cardPlay);
        await PowerCmd.Apply<SaltCrustThornsPower>(choiceContext, base.Owner.Creature, base.DynamicVars["BrinePower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Block.UpgradeValueBy(2m);
        base.DynamicVars["BrinePower"].UpgradeValueBy(1m);
    }
}

public sealed class TetherLine : BellboundCard
{
    public override bool GainsBlock => true;

    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new BlockVar(4m, ValueProp.Move)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Salvage
    };

    public TetherLine()
        : base(0, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await BellboundCmd.Salvage(choiceContext, base.Owner, 1, base.SelectionScreenPrompt);
        await CreatureCmd.GainBlock(base.Owner.Creature, base.DynamicVars.Block, cardPlay);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Block.UpgradeValueBy(3m);
    }
}

public sealed class SoundingLead : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Dive", 2m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive
    };

    public SoundingLead()
        : base(0, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await BellboundCmd.Dive(choiceContext, base.Owner, base.DynamicVars["Dive"].IntValue, this);
        var discarded = await CardSelectCmd.FromHandForDiscard(
            choiceContext,
            base.Owner,
            new CardSelectorPrefs(CardSelectorPrefs.DiscardSelectionPrompt, 1),
            null,
            this);
        await CardCmd.Discard(choiceContext, discarded);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["Dive"].UpgradeValueBy(1m);
    }
}

public sealed class Equalize : BellboundCard
{
    public override bool GainsBlock => true;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new CalculationBaseVar(4m),
        new CalculationExtraVar(2m),
        new CalculatedBlockVar(ValueProp.Move).WithMultiplier((card, _) => card.Owner != null ? BellboundCombatState.Get(card.Owner).Depth : 0)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };

    public Equalize()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.GainBlock(base.Owner.Creature, base.DynamicVars.CalculatedBlock.Calculate(null), ValueProp.Move, cardPlay);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.CalculationBase.UpgradeValueBy(2m);
        base.DynamicVars.CalculationExtra.UpgradeValueBy(1m);
    }
}

// ---- Uncommon Co-op Skills (3) ----

public sealed class DiveBuddy : BellboundCard
{
    public override CardMultiplayerConstraint MultiplayerConstraint => CardMultiplayerConstraint.MultiplayerOnly;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new CalculationBaseVar(8m),
        new CalculationExtraVar(2m),
        new CalculatedBlockVar(ValueProp.Move).WithMultiplier((card, _) => card.Owner != null ? BellboundCombatState.Get(card.Owner).Depth : 0)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    public DiveBuddy()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.AnyAlly)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        decimal blk = base.DynamicVars.CalculationBase.BaseValue + base.DynamicVars.CalculationExtra.BaseValue * CurrentDepth;
        await CreatureCmd.GainBlock(cardPlay.Target, blk, ValueProp.Move, cardPlay);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.CalculationBase.UpgradeValueBy(4m);
        base.DynamicVars.CalculationExtra.UpgradeValueBy(1m);
    }
}

public sealed class ShareOxygen : BellboundCard
{
    public override CardMultiplayerConstraint MultiplayerConstraint => CardMultiplayerConstraint.MultiplayerOnly;

    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    protected override bool ShouldGlowGoldInternal => CurrentDepth > 0;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("DepthReq", 3m),
        new CardsVar(1),
        new EnergyVar(1)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Surface,
        BellboundHoverTips.Depth,
        base.EnergyHoverTip
    };

    public ShareOxygen()
        : base(0, CardType.Skill, CardRarity.Uncommon, TargetType.AnyAlly)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        var ally = cardPlay.Target.Player;
        if (ally == null)
            return;
        int lost = await BellboundCmd.Surface(choiceContext, base.Owner, this);
        int draws = lost >= base.DynamicVars["DepthReq"].IntValue ? 2 : 1;
        await CardPileCmd.Draw(choiceContext, draws, ally);
        await PlayerCmd.GainEnergy(1m, ally);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["DepthReq"].UpgradeValueBy(-1m);
    }
}

public sealed class SignalFlare : BellboundCard
{
    public override CardMultiplayerConstraint MultiplayerConstraint => CardMultiplayerConstraint.MultiplayerOnly;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<BrinePower>(3m),
        new CardsVar(1)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>()
    };

    public SignalFlare()
        : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.AllAllies)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await PowerCmd.Apply<BrinePower>(choiceContext, base.CombatState?.HittableEnemies, base.DynamicVars["BrinePower"].BaseValue, base.Owner.Creature, this);
        if (base.CombatState != null)
        {
            foreach (var ally in base.CombatState.Players.ToList())
            {
                if (ally.Creature.IsAlive)
                    await CardPileCmd.Draw(choiceContext, base.DynamicVars.Cards.BaseValue, ally);
            }
        }
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["BrinePower"].UpgradeValueBy(2m);
    }
}

// ---- Uncommon Powers (9) ----

public sealed class RivetedPlating : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<RivetedPlatingPower>(3m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };

    public RivetedPlating()
        : base(1, CardType.Power, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<RivetedPlatingPower>(choiceContext, base.Owner.Creature, base.DynamicVars["RivetedPlatingPower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["RivetedPlatingPower"].UpgradeValueBy(2m);
    }
}

public sealed class TidalEngine : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<TidalEnginePower>(4m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Surface,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    public TidalEngine()
        : base(1, CardType.Power, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        var p = await PowerCmd.Apply<TidalEnginePower>(choiceContext, base.Owner.Creature, base.DynamicVars["TidalEnginePower"].BaseValue, base.Owner.Creature, this);
        p?.RegisterStack();
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["TidalEnginePower"].UpgradeValueBy(3m);
    }
}

public sealed class RustAura : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<RustAuraPower>(1m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>()
    };

    public RustAura()
        : base(1, CardType.Power, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<RustAuraPower>(choiceContext, base.Owner.Creature, base.DynamicVars["RustAuraPower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["RustAuraPower"].UpgradeValueBy(1m);
    }
}

public sealed class EndlessWinch : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new BlockVar(5m, ValueProp.Unpowered),
        new DamageVar(4m, ValueProp.Unpowered)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Salvage
    };

    public EndlessWinch()
        : base(1, CardType.Power, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        int blk = base.DynamicVars.Block.IntValue;
        int dmg = base.DynamicVars.Damage.IntValue;
        var p = await PowerCmd.Apply<EndlessWinchPower>(choiceContext, base.Owner.Creature, blk, base.Owner.Creature, this);
        p?.AddStats(blk, dmg);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Block.UpgradeValueBy(3m);
        base.DynamicVars.Damage.UpgradeValueBy(2m);
    }
}

public sealed class SinkingFeeling : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<SinkingFeelingPower>(1m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive
    };

    public SinkingFeeling()
        : base(1, CardType.Power, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<SinkingFeelingPower>(choiceContext, base.Owner.Creature, base.DynamicVars["SinkingFeelingPower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["SinkingFeelingPower"].UpgradeValueBy(1m);
    }
}

public sealed class HeavyBilge : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<HeavyBilgePower>(3m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromCard<Ballast>()
    };

    public HeavyBilge()
        : base(1, CardType.Power, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<HeavyBilgePower>(choiceContext, base.Owner.Creature, base.DynamicVars["HeavyBilgePower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["HeavyBilgePower"].UpgradeValueBy(2m);
    }
}

public sealed class PressurizedSuit : BellboundCard
{
    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    public PressurizedSuit()
        : base(2, CardType.Power, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<PressurizedSuitPower>(choiceContext, base.Owner.Creature, 1m, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.EnergyCost.UpgradeBy(-1);
    }
}

public sealed class SeafloorScavenger : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<SeafloorScavengerPower>(1m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Salvage,
        BellboundHoverTips.Dive
    };

    public SeafloorScavenger()
        : base(1, CardType.Power, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<SeafloorScavengerPower>(choiceContext, base.Owner.Creature, base.DynamicVars["SeafloorScavengerPower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["SeafloorScavengerPower"].UpgradeValueBy(1m);
    }
}

public sealed class BrineCondenser : BellboundCard
{
    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.FromPower<BrinePower>()
    };

    public BrineCondenser()
        : base(2, CardType.Power, CardRarity.Uncommon, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<BrineCondenserPower>(choiceContext, base.Owner.Creature, 1m, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.EnergyCost.UpgradeBy(-1);
    }
}

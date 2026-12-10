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

// ---- Rare Solo Skills (8) ----

public sealed class Bathysphere : BellboundCard
{
    public override bool GainsBlock => true;

    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new BlockVar(20m, ValueProp.Move),
        new IntVar("Turns", 2m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };

    public Bathysphere()
        : base(2, CardType.Skill, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.GainBlock(base.Owner.Creature, base.DynamicVars.Block, cardPlay);
        int turns = base.DynamicVars["Turns"].IntValue;
        BellboundCombatState.Get(base.Owner).PlayerPressureImmuneTurns += turns;
        await PowerCmd.Apply<BathyspherePower>(choiceContext, base.Owner.Creature, turns, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Block.UpgradeValueBy(8m);
    }
}

public sealed class Saturate : BellboundCard
{
    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Mult", 2m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>()
    };

    public Saturate()
        : base(1, CardType.Skill, CardRarity.Rare, TargetType.AnyEnemy)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        int current = cardPlay.Target.GetPowerAmount<BrinePower>();
        int mult = base.DynamicVars["Mult"].IntValue;
        if (current > 0 && mult > 1)
            await PowerCmd.Apply<BrinePower>(choiceContext, cardPlay.Target, current * (mult - 1), base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["Mult"].UpgradeValueBy(1m);
    }
}

public sealed class DivingProtocol : BellboundCard
{
    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Dive", 5m),
        new CardsVar(2)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive
    };

    public DivingProtocol()
        : base(0, CardType.Skill, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await BellboundCmd.Dive(choiceContext, base.Owner, base.DynamicVars["Dive"].IntValue, this);
        await CardPileCmd.Draw(choiceContext, base.DynamicVars.Cards.BaseValue, base.Owner);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["Dive"].UpgradeValueBy(2m);
    }
}

public sealed class EmergencyAscent : BellboundCard
{
    public override bool GainsBlock => true;

    protected override bool ShouldGlowGoldInternal => CurrentDepth > 0;

    public override IEnumerable<CardKeyword> CanonicalKeywords => new[]
    {
        CardKeyword.Retain,
        CardKeyword.Exhaust
    };

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new BlockVar(12m, ValueProp.Move),
        new EnergyVar(2)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Surface,
        base.EnergyHoverTip
    };

    public EmergencyAscent()
        : base(0, CardType.Skill, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await BellboundCmd.Surface(choiceContext, base.Owner, this);
        await CreatureCmd.GainBlock(base.Owner.Creature, base.DynamicVars.Block, cardPlay);
        await PlayerCmd.GainEnergy(base.DynamicVars.Energy.BaseValue, base.Owner);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Block.UpgradeValueBy(6m);
        base.DynamicVars.Energy.UpgradeValueBy(1m);
    }
}

public sealed class SunkenVault : BellboundCard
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

    public SunkenVault()
        : base(2, CardType.Skill, CardRarity.Rare, TargetType.Self)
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
            onEachCard: c => c.EnergyCost.SetThisTurnOrUntilPlayed(0));
    }

    protected override void OnUpgrade()
    {
        base.EnergyCost.UpgradeBy(-1);
        base.DynamicVars.Cards.UpgradeValueBy(1m);
    }
}

public sealed class FullFlood : BellboundCard
{
    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    protected override bool ShouldGlowGoldInternal => CurrentDepth > 0;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Cap", 8m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };

    public FullFlood()
        : base(1, CardType.Skill, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        int gain = Math.Min(base.DynamicVars["Cap"].IntValue, CurrentDepth);
        if (gain > 0)
            await BellboundCmd.Dive(choiceContext, base.Owner, gain, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["Cap"].UpgradeValueBy(4m);
    }
}

public sealed class BallastAvalanche : BellboundCard
{
    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new CardsVar(5)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromCard<Ballast>()
    };

    public BallastAvalanche()
        : base(2, CardType.Skill, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await Ballast.CreateInHand(base.Owner, base.DynamicVars.Cards.IntValue, base.CombatState!, base.Owner);
    }

    protected override void OnUpgrade()
    {
        base.EnergyCost.UpgradeBy(-1);
        base.DynamicVars.Cards.UpgradeValueBy(2m);
    }
}

public sealed class EchoSounder : BellboundCard
{
    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new CardsVar(1)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Salvage
    };

    public EchoSounder()
        : base(1, CardType.Skill, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        var salvaged = await BellboundCmd.Salvage(choiceContext, base.Owner, 1, base.SelectionScreenPrompt);
        foreach (CardModel card in salvaged)
        {
            CardModel clone = card.CreateClone();
            CardCmd.ApplyKeyword(clone, CardKeyword.Exhaust);
            await CardPileCmd.AddGeneratedCardToCombat(clone, PileType.Hand, base.Owner);
        }
    }

    protected override void OnUpgrade()
    {
        base.EnergyCost.UpgradeBy(-1);
    }
}

// ---- Rare Co-op Skill (1) ----

public sealed class TowCable : BellboundCard
{
    public override CardMultiplayerConstraint MultiplayerConstraint => CardMultiplayerConstraint.MultiplayerOnly;

    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new CardsVar(2)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Salvage
    };

    public TowCable()
        : base(1, CardType.Skill, CardRarity.Rare, TargetType.AnyAlly)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        var ally = cardPlay.Target.Player;
        if (ally == null)
            return;
        await BellboundCmd.Salvage(
            choiceContext,
            ally,
            base.DynamicVars.Cards.IntValue,
            base.SelectionScreenPrompt,
            upTo: true,
            onEachCard: c => c.EnergyCost.AddThisTurnOrUntilPlayed(-1));
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars.Cards.UpgradeValueBy(1m);
    }
}

// ---- Rare Solo Powers (9) ----

public sealed class AbyssalForm : BellboundCard
{
    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Ethereal };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive,
        HoverTipFactory.FromCard<Ballast>(),
        BellboundHoverTips.Depth
    };

    public AbyssalForm()
        : base(3, CardType.Power, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<AbyssalFormPower>(choiceContext, base.Owner.Creature, 1m, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        RemoveKeyword(CardKeyword.Ethereal);
    }
}

public sealed class BenthicPressure : BellboundCard
{
    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth
    };

    public BenthicPressure()
        : base(2, CardType.Power, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<BenthicPressurePower>(choiceContext, base.Owner.Creature, 1m, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.EnergyCost.UpgradeBy(-1);
    }
}

public sealed class TidalDynamo : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<TidalDynamoPower>(1m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Surface,
        BellboundHoverTips.Depth,
        base.EnergyHoverTip,
        HoverTipFactory.FromCard<Ballast>()
    };

    public TidalDynamo()
        : base(2, CardType.Power, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        var p = await PowerCmd.Apply<TidalDynamoPower>(choiceContext, base.Owner.Creature, base.DynamicVars["TidalDynamoPower"].BaseValue, base.Owner.Creature, this);
        p?.RegisterStack();
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["TidalDynamoPower"].UpgradeValueBy(1m);
    }
}

public sealed class BarnacleCarapace : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("DepthReq", 4m),
        new BlockVar(4m, ValueProp.Unpowered)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.FromPower<MegaCrit.Sts2.Core.Models.Powers.DexterityPower>()
    };

    public BarnacleCarapace()
        : base(2, CardType.Power, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        var p = await PowerCmd.Apply<BarnacleCarapacePower>(choiceContext, base.Owner.Creature, base.DynamicVars.Block.BaseValue, base.Owner.Creature, this);
        p?.RegisterStack(base.DynamicVars["DepthReq"].IntValue);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["DepthReq"].UpgradeValueBy(-1m);
        base.DynamicVars.Block.UpgradeValueBy(2m);
    }
}

public sealed class HydrothermalVent : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<HydrothermalVentPower>(1m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.FromPower<BrinePower>()
    };

    public HydrothermalVent()
        : base(1, CardType.Power, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<HydrothermalVentPower>(choiceContext, base.Owner.Creature, base.DynamicVars["HydrothermalVentPower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["HydrothermalVentPower"].UpgradeValueBy(1m);
    }
}

public sealed class SeafloorReliquary : BellboundCard
{
    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Salvage
    };

    public SeafloorReliquary()
        : base(2, CardType.Power, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<SeafloorReliquaryPower>(choiceContext, base.Owner.Creature, 1m, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.EnergyCost.UpgradeBy(-1);
    }
}

public sealed class AbyssalLantern : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<AbyssalLanternPower>(2m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Surface,
        HoverTipFactory.FromPower<BrinePower>()
    };

    public AbyssalLantern()
        : base(1, CardType.Power, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<AbyssalLanternPower>(choiceContext, base.Owner.Creature, base.DynamicVars["AbyssalLanternPower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["AbyssalLanternPower"].UpgradeValueBy(1m);
    }
}

public sealed class TitaniumBell : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<TitaniumBellPower>(1m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Depth,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    public TitaniumBell()
        : base(2, CardType.Power, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<TitaniumBellPower>(choiceContext, base.Owner.Creature, base.DynamicVars["TitaniumBellPower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["TitaniumBellPower"].UpgradeValueBy(1m);
    }
}

public sealed class Undertow : BellboundCard
{
    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<UndertowPower>(2m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive
    };

    public Undertow()
        : base(1, CardType.Power, CardRarity.Rare, TargetType.Self)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<UndertowPower>(choiceContext, base.Owner.Creature, base.DynamicVars["UndertowPower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.DynamicVars["UndertowPower"].UpgradeValueBy(1m);
    }
}

// ---- Rare Co-op Power (1) ----

public sealed class DivingBellFormation : BellboundCard
{
    public override CardMultiplayerConstraint MultiplayerConstraint => CardMultiplayerConstraint.MultiplayerOnly;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<DivingBellFormationPower>(2m)
    };

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive,
        BellboundHoverTips.Surface,
        HoverTipFactory.Static(StaticHoverTip.Block)
    };

    public DivingBellFormation()
        : base(2, CardType.Power, CardRarity.Rare, TargetType.AllAllies)
    {
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(base.Owner.Creature, "PowerUp", base.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<DivingBellFormationPower>(choiceContext, base.Owner.Creature, base.DynamicVars["DivingBellFormationPower"].BaseValue, base.Owner.Creature, this);
    }

    protected override void OnUpgrade()
    {
        base.EnergyCost.UpgradeBy(-1);
        base.DynamicVars["DivingBellFormationPower"].UpgradeValueBy(1m);
    }
}

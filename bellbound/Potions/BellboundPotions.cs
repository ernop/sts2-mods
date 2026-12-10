using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Bellbound.Cards;
using Bellbound.Core;
using Bellbound.Powers;
using Godot;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;

namespace Bellbound.Potions;

public abstract class BellboundPotion : PotionModel
{
}

public sealed class BrineVial : BellboundPotion
{
    public override PotionRarity Rarity => PotionRarity.Common;

    public override PotionUsage Usage => PotionUsage.CombatOnly;

    public override TargetType TargetType => TargetType.AnyEnemy;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new PowerVar<BrinePower>(5m)
    };

    public override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromPower<BrinePower>()
    };

    protected override async Task OnUse(PlayerChoiceContext choiceContext, Creature? target)
    {
        PotionModel.AssertValidForTargetedPotion(target);
        NCreature? node = NCombatRoom.Instance?.GetCreatureNode(target);
        if (node != null)
        {
            NGaseousImpactVfx? vfx = NGaseousImpactVfx.Create(node.VfxSpawnPosition, new Color("76E886"));
            if (vfx != null)
                NCombatRoom.Instance!.CombatVfxContainer.AddChildSafely(vfx);
        }
        await PowerCmd.Apply<BrinePower>(choiceContext, target!, base.DynamicVars["BrinePower"].BaseValue, base.Owner.Creature, null);
    }
}

public sealed class BallastDraught : BellboundPotion
{
    public override PotionRarity Rarity => PotionRarity.Uncommon;

    public override PotionUsage Usage => PotionUsage.CombatOnly;

    public override TargetType TargetType => TargetType.AnyPlayer;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new CardsVar(3)
    };

    public override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        HoverTipFactory.FromCard<Ballast>(upgrade: true),
        BellboundHoverTips.Dive
    };

    protected override async Task OnUse(PlayerChoiceContext choiceContext, Creature? target)
    {
        PotionModel.AssertValidForTargetedPotion(target);
        if (target?.Player is not Player player)
            return;
        foreach (CardModel card in await Ballast.CreateInHand(player, base.DynamicVars.Cards.IntValue, target.CombatState!, base.Owner))
            CardCmd.Upgrade(card);
    }
}

public sealed class BottledAbyss : BellboundPotion
{
    public override PotionRarity Rarity => PotionRarity.Rare;

    public override PotionUsage Usage => PotionUsage.CombatOnly;

    public override TargetType TargetType => TargetType.Self;

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new IntVar("Depth", 4m)
    };

    public override IEnumerable<IHoverTip> ExtraHoverTips => new IHoverTip[]
    {
        BellboundHoverTips.Dive,
        BellboundHoverTips.Depth
    };

    protected override async Task OnUse(PlayerChoiceContext choiceContext, Creature? target)
    {
        Player player = base.Owner;
        await BellboundCmd.Dive(choiceContext, player, base.DynamicVars["Depth"].IntValue, null);
        await BellboundCmd.TriggerPressure(choiceContext, player, hitPlayer: false, repeatEnemyHits: 2);
    }
}

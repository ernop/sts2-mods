using System.Collections.Generic;
using Bellbound.Core;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;

namespace Bellbound.Cards;

public abstract class BellboundCard : CardModel
{
    protected BellboundCard(int canonicalEnergyCost, CardType type, CardRarity rarity, TargetType targetType, bool shouldShowInCardLibrary = true)
        : base(canonicalEnergyCost, type, rarity, targetType, shouldShowInCardLibrary)
    {
    }

    public override string PortraitPath => ImageHelper.GetImagePath("atlases/card_atlas.sprites/beta.tres");
    public override string BetaPortraitPath => ImageHelper.GetImagePath("atlases/card_atlas.sprites/beta.tres");
    protected override string PortraitPngPath => ImageHelper.GetImagePath("atlases/card_atlas.sprites/beta.tres");
    public override IEnumerable<string> AllPortraitPaths => new[] { PortraitPath };

    protected int CurrentDepth =>
        base.IsMutable && base.Owner != null ? BellboundCombatState.Get(base.Owner).Depth : 0;

    protected bool SurfacedThisTurn =>
        base.IsMutable && base.Owner != null && BellboundCombatState.Get(base.Owner).SurfacedThisTurn;

    protected int SalvagedThisTurn =>
        base.IsMutable && base.Owner != null ? BellboundCombatState.Get(base.Owner).SalvagedCountThisTurn : 0;
}

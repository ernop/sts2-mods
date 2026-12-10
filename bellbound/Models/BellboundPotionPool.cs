using System.Collections.Generic;
using Bellbound.Potions;
using Godot;
using MegaCrit.Sts2.Core.Models;

namespace Bellbound.Models;

public sealed class BellboundPotionPool : PotionPoolModel
{
    public override string EnergyColorName => "defect";

    public override Color LabOutlineColor => new("1EA896");

    protected override IEnumerable<PotionModel> GenerateAllPotions() => new PotionModel[]
    {
        ModelDb.Potion<BrineVial>(),
        ModelDb.Potion<BallastDraught>(),
        ModelDb.Potion<BottledAbyss>()
    };
}

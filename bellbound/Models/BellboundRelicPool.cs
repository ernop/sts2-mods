using System.Collections.Generic;
using Bellbound.Relics;
using Godot;
using MegaCrit.Sts2.Core.Models;

namespace Bellbound.Models;

public sealed class BellboundRelicPool : RelicPoolModel
{
    public override string EnergyColorName => "defect";

    public override Color LabOutlineColor => new("1EA896");

    protected override IEnumerable<RelicModel> GenerateAllRelics() => new RelicModel[]
    {
        ModelDb.Relic<BrassBell>(),
        ModelDb.Relic<RustyCompass>(),
        ModelDb.Relic<CopperGaskets>(),
        ModelDb.Relic<SalvagersGaff>(),
        ModelDb.Relic<BathymetricGauge>(),
        ModelDb.Relic<BioluminescentLure>(),
        ModelDb.Relic<LeadBallastBelt>(),
        ModelDb.Relic<CrackedPressureValve>()
    };
}

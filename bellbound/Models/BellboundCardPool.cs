using Bellbound.Cards;
using Godot;
using MegaCrit.Sts2.Core.Models;

namespace Bellbound.Models;

public sealed class BellboundCardPool : CardPoolModel
{
    public override string Title => "bellbound";

    public override string EnergyColorName => "defect";

    public override string CardFrameMaterialPath => "card_frame_blue";

    public override Color DeckEntryCardColor => new("1EA896");

    public override Color EnergyOutlineColor => new("0A3C38");

    public override bool IsColorless => false;

    protected override CardModel[] GenerateAllCards() => new CardModel[]
    {
        // Basic (4)
        ModelDb.Card<StrikeBellbound>(),
        ModelDb.Card<DefendBellbound>(),
        ModelDb.Card<Plunge>(),
        ModelDb.Card<VentValve>(),

        // Common Attacks (11)
        ModelDb.Card<Harpoon>(),
        ModelDb.Card<LeadSwing>(),
        ModelDb.Card<SoundingShot>(),
        ModelDb.Card<ChainHook>(),
        ModelDb.Card<TwinFluke>(),
        ModelDb.Card<BreachingBlow>(),
        ModelDb.Card<SiltSweep>(),
        ModelDb.Card<CrushingWeight>(),
        ModelDb.Card<Keelhaul>(),
        ModelDb.Card<BarnacleBash>(),
        ModelDb.Card<FlotsamToss>(),

        // Common Skills (9)
        ModelDb.Card<Bulkhead>(),
        ModelDb.Card<BlowTheTanks>(),
        ModelDb.Card<SaltSpray>(),
        ModelDb.Card<Winch>(),
        ModelDb.Card<TakeOnBallast>(),
        ModelDb.Card<Periscope>(),
        ModelDb.Card<CopperSeal>(),
        ModelDb.Card<BrineFlask>(),
        ModelDb.Card<Updraft>(),

        // Uncommon Attacks (12)
        ModelDb.Card<BenthicHammer>(),
        ModelDb.Card<TridentVolley>(),
        ModelDb.Card<DepthCharge>(),
        ModelDb.Card<SunkenAnchor>(),
        ModelDb.Card<Decompression>(),
        ModelDb.Card<TrawlDrag>(),
        ModelDb.Card<SaltburnStrike>(),
        ModelDb.Card<JetPropulsion>(),
        ModelDb.Card<PressureSpike>(),
        ModelDb.Card<ChainWhip>(),
        ModelDb.Card<AbyssalBite>(),
        ModelDb.Card<SubmergedAmbush>(),

        // Uncommon Solo Skills (14)
        ModelDb.Card<BallastTank>(),
        ModelDb.Card<Jettison>(),
        ModelDb.Card<DeepHaul>(),
        ModelDb.Card<CorrosiveBilge>(),
        ModelDb.Card<Airlock>(),
        ModelDb.Card<SiphonDepth>(),
        ModelDb.Card<Thermocline>(),
        ModelDb.Card<ReinforceSeam>(),
        ModelDb.Card<SunkenCache>(),
        ModelDb.Card<HydrostaticLock>(),
        ModelDb.Card<SaltCrust>(),
        ModelDb.Card<TetherLine>(),
        ModelDb.Card<SoundingLead>(),
        ModelDb.Card<Equalize>(),

        // Uncommon Co-op Skills (3)
        ModelDb.Card<DiveBuddy>(),
        ModelDb.Card<ShareOxygen>(),
        ModelDb.Card<SignalFlare>(),

        // Uncommon Powers (9)
        ModelDb.Card<RivetedPlating>(),
        ModelDb.Card<TidalEngine>(),
        ModelDb.Card<RustAura>(),
        ModelDb.Card<EndlessWinch>(),
        ModelDb.Card<SinkingFeeling>(),
        ModelDb.Card<HeavyBilge>(),
        ModelDb.Card<PressurizedSuit>(),
        ModelDb.Card<SeafloorScavenger>(),
        ModelDb.Card<BrineCondenser>(),

        // Rare Attacks (8)
        ModelDb.Card<KrakensGrasp>(),
        ModelDb.Card<LeviathanBreach>(),
        ModelDb.Card<AbyssalCrush>(),
        ModelDb.Card<Maelstrom>(),
        ModelDb.Card<HarpoonBarrage>(),
        ModelDb.Card<DeadweightDrop>(),
        ModelDb.Card<TheBends>(),
        ModelDb.Card<Hullbreaker>(),

        // Rare Solo Skills (8)
        ModelDb.Card<Bathysphere>(),
        ModelDb.Card<Saturate>(),
        ModelDb.Card<DivingProtocol>(),
        ModelDb.Card<EmergencyAscent>(),
        ModelDb.Card<SunkenVault>(),
        ModelDb.Card<FullFlood>(),
        ModelDb.Card<BallastAvalanche>(),
        ModelDb.Card<EchoSounder>(),

        // Rare Co-op Skill (1)
        ModelDb.Card<TowCable>(),

        // Rare Solo Powers (9)
        ModelDb.Card<AbyssalForm>(),
        ModelDb.Card<BenthicPressure>(),
        ModelDb.Card<TidalDynamo>(),
        ModelDb.Card<BarnacleCarapace>(),
        ModelDb.Card<HydrothermalVent>(),
        ModelDb.Card<SeafloorReliquary>(),
        ModelDb.Card<AbyssalLantern>(),
        ModelDb.Card<TitaniumBell>(),
        ModelDb.Card<Undertow>(),

        // Rare Co-op Power (1)
        ModelDb.Card<DivingBellFormation>(),

        // Ancient (2)
        ModelDb.Card<MarianaPlunge>(),
        ModelDb.Card<HadalPact>()
    };
}

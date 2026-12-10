using System.Collections.Generic;
using Bellbound.Cards;
using Bellbound.Relics;
using Godot;
using MegaCrit.Sts2.Core.Entities.Characters;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Vfx;

namespace Bellbound.Models;

public sealed class Bellbound : CharacterModel
{
    public override Color NameColor => new("1EA896");

    public override CharacterGender Gender => CharacterGender.Neutral;

    protected override CharacterModel? UnlocksAfterRunAs => null;

    public override int StartingHp => 76;

    public override int StartingGold => 99;

    public override CardPoolModel CardPool => ModelDb.CardPool<BellboundCardPool>();

    public override RelicPoolModel RelicPool => ModelDb.RelicPool<BellboundRelicPool>();

    public override PotionPoolModel PotionPool => ModelDb.PotionPool<BellboundPotionPool>();

    public override IEnumerable<CardModel> StartingDeck => new CardModel[]
    {
        ModelDb.Card<StrikeBellbound>(),
        ModelDb.Card<StrikeBellbound>(),
        ModelDb.Card<StrikeBellbound>(),
        ModelDb.Card<StrikeBellbound>(),
        ModelDb.Card<DefendBellbound>(),
        ModelDb.Card<DefendBellbound>(),
        ModelDb.Card<DefendBellbound>(),
        ModelDb.Card<DefendBellbound>(),
        ModelDb.Card<Plunge>(),
        ModelDb.Card<VentValve>()
    };

    public override IReadOnlyList<RelicModel> StartingRelics => new RelicModel[]
    {
        ModelDb.Relic<BrassBell>()
    };

    public override float AttackAnimDelay => 0.15f;

    public override float CastAnimDelay => 0.25f;

    public override float PowerUpAnimDelay => 0.4f;

    public override Color EnergyLabelOutlineColor => new("0A3C38FF");

    public override Color DialogueColor => new("124B48");

    public override VfxColor SpeechBubbleColor => VfxColor.Cyan;

    public override Color MapDrawingColor => new("1EA896");

    public override Color RemoteTargetingLineColor => new("80F8FFFF");

    public override Color RemoteTargetingLineOutline => new("0A3C38FF");

    public override float DreadBgBrightness => 0.5f;

    public override float DreadBgContrast => 1.3f;

    public override Color DreadNameColor => new("4CE0CAC0");

    public override string CharacterSelectSfx => "event:/sfx/characters/defect/defect_select";

    public override string DeathSfx => "event:/sfx/characters/defect/defect_die";

    public override string CharacterTransitionSfx => "event:/sfx/ui/wipe_ironclad";

    public override List<string> GetArchitectAttackVfx() => new()
    {
        "vfx/vfx_attack_blunt",
        "vfx/vfx_heavy_blunt",
        "vfx/vfx_attack_slash",
        "vfx/vfx_bite",
        "vfx/vfx_chain"
    };
}

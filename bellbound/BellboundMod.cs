using System;
using Bellbound.Cards;
using Bellbound.Core;
using Bellbound.Relics;
using Bellbound.Runtime;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.RelicPools;

namespace Bellbound;

[ModInitializer(nameof(Init))]
public static class BellboundMod
{
    internal const string TestedGameVersion = "v0.114.0";

    public static void Init()
    {
        if (!ModRuntime.TryEnable(typeof(BellboundMod).Assembly))
            return;

        ModHelper.AddModelToPool<TokenCardPool, Ballast>();
        ModHelper.AddModelToPool<EventRelicPool, AbyssalBell>();
        ModHelper.SubscribeForCombatStateHooks("bellbound", _ =>
            new AbstractModel[] { ModelDb.GetById<BellboundCombatHookListener>(ModelDb.GetId<BellboundCombatHookListener>()) });

        Log.Info($"[Bellbound] Initialized The Bellbound character mod (tested {TestedGameVersion}).");
    }
}

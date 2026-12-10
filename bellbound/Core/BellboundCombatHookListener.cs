using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Bellbound.Powers;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;

namespace Bellbound.Core;

public sealed class BellboundCombatHookListener : AbstractModel
{
    public override bool ShouldReceiveCombatHooks => true;

    public override Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        BellboundCombatState.ResetForTurnStart(player);
        return Task.CompletedTask;
    }

    public override async Task BeforeSideTurnEnd(PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants)
    {
        if (side != CombatSide.Player)
            return;

        foreach (Creature creature in participants.ToList())
        {
            if (!creature.IsPlayer || creature.IsDead || creature.Player is not Player player)
                continue;

            var state = BellboundCombatState.Get(player);
            if (state.Depth <= 0)
                continue;

            int repeatHits = creature.HasPower<AbyssalFormPower>() ? 2 : 1;
            await BellboundCmd.TriggerPressure(choiceContext, player, hitPlayer: true, repeatEnemyHits: repeatHits);
        }
    }

    public override Task AfterCombatEnd(CombatRoom room)
    {
        foreach (Player p in room.CombatState.Players)
            BellboundCombatState.ResetForCombat(p);
        return Task.CompletedTask;
    }
}

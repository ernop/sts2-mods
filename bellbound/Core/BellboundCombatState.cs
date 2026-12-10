using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace Bellbound.Core;

internal sealed class BellboundCombatState
{
    private static readonly ConditionalWeakTable<Player, BellboundCombatState> _states = new();

    internal static event Action<Player>? OnDepthChanged;

    internal int Depth { get; set; }
    internal bool SurfacedThisTurn { get; set; }
    internal int LastSurfaceDepthLost { get; set; }
    internal bool ReachedDepth5ThisCombat { get; set; }
    internal int BallastPlayedThisCombat { get; set; }
    internal HashSet<CardModel> SalvagedCardsThisTurn { get; } = new();
    internal int SalvagedCountThisTurn { get; set; }
    internal int SalvageScavengerTriggersThisTurn { get; set; }
    internal int BrassBellTriggeredThisTurn { get; set; }
    internal int PlayerPressureImmuneTurns { get; set; }

    internal static BellboundCombatState Get(Player player) =>
        _states.GetOrCreateValue(player);

    internal static void ResetForCombat(Player player)
    {
        var s = Get(player);
        s.Depth = 0;
        s.SurfacedThisTurn = false;
        s.LastSurfaceDepthLost = 0;
        s.ReachedDepth5ThisCombat = false;
        s.BallastPlayedThisCombat = 0;
        s.SalvagedCardsThisTurn.Clear();
        s.SalvagedCountThisTurn = 0;
        s.SalvageScavengerTriggersThisTurn = 0;
        s.BrassBellTriggeredThisTurn = 0;
        s.PlayerPressureImmuneTurns = 0;
        NotifyDepthChanged(player);
    }

    internal static void ResetForTurnStart(Player player)
    {
        var s = Get(player);
        s.SurfacedThisTurn = false;
        s.LastSurfaceDepthLost = 0;
        s.SalvagedCardsThisTurn.Clear();
        s.SalvagedCountThisTurn = 0;
        s.SalvageScavengerTriggersThisTurn = 0;
        s.BrassBellTriggeredThisTurn = 0;
        if (s.PlayerPressureImmuneTurns > 0)
            s.PlayerPressureImmuneTurns--;
    }

    internal static void NotifyDepthChanged(Player player)
    {
        OnDepthChanged?.Invoke(player);
    }
}

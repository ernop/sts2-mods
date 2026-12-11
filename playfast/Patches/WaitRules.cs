using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Orbs;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace PlayFast;

/// <summary>
/// Declarative inventory of every async Cmd.Wait / Cmd.CustomScaledWait replacement across the
/// three Play Fast pillars. Each replacement dynamically checks its Settings toggle so turning a
/// pillar off restores exact vanilla timing immediately.
/// </summary>
internal static class WaitRules
{
    private static MethodInfo M(string name) =>
        typeof(WaitRules).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new MissingMethodException(nameof(WaitRules), name);

    internal static readonly IReadOnlyList<WaitRule> All = new[]
    {
        // --- Pillar 1: Combat & End Turn ----------------------------------------------------
        // Strip dead-air pauses at combat start (0.5s/1.0s) and turn switches (0.5s/0.8s each).
        new WaitRule(typeof(CombatManager), "StartCombatInternal", null,
            expectedCustomCount: 1, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatZeroCustom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(CombatManager), "StartTurn", null,
            expectedCustomCount: 1, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatZeroCustom)), wait2Replacement: null, wait3Replacement: null),

        // Scale end-of-turn hand card stagger delay (e.g. Burn / Regret / Decay) to 25%.
        new WaitRule(typeof(CombatManager), "DoTurnEndCards", null,
            expectedCustomCount: 0, expectedWaitCount: 1,
            customReplacement: null,
            wait2Replacement: M(nameof(CombatScale25Wait2)),
            wait3Replacement: M(nameof(CombatScale25Wait3))),

        // Trim per-enemy wrapper padding while leaving MonsterModel's inner MoveState.PerformMove
        // (actual attack/cast animations) untouched so enemy actions stay readable.
        new WaitRule(typeof(NCreature), "PerformIntent", Type.EmptyTypes,
            expectedCustomCount: 1, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatTiny04Custom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(MonsterModel), "PerformMove", Type.EmptyTypes,
            expectedCustomCount: 2, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatTiny02Custom)), wait2Replacement: null, wait3Replacement: null),

        // Fast shuffle stagger (up to 0.8s unscaled + 0.2/0.5s post-wait -> ~0.12s + 0.04s).
        new WaitRule(typeof(CardPileCmd), "Shuffle", new[] { typeof(PlayerChoiceContext), typeof(Player) },
            expectedCustomCount: 1, expectedWaitCount: 1,
            customReplacement: M(nameof(CombatTiny04Custom)),
            wait2Replacement: M(nameof(CombatScale15Wait2)),
            wait3Replacement: M(nameof(CombatScale15Wait3))),

        // Snappier card play floor, auto-play pause, power fly, and potion throw.
        new WaitRule(typeof(CardModel), "OnPlayWrapper", null,
            expectedCustomCount: 2, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatCardPlayCustom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(CardModel), "PlayPowerCardFlyVfx", Type.EmptyTypes,
            expectedCustomCount: 2, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatPowerFlyCustom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(PotionModel), "OnUseWrapper", null,
            expectedCustomCount: 0, expectedWaitCount: 1,
            customReplacement: null,
            wait2Replacement: M(nameof(CombatCap12Wait2)),
            wait3Replacement: M(nameof(CombatCap12Wait3))),

        // Player-turn damage pause compressed (enemy-turn damage kept vanilla for readability);
        // block, heal, powers, and orbs tightened.
        new WaitRule(typeof(CreatureCmd), "Damage",
            new[]
            {
                typeof(PlayerChoiceContext), typeof(IEnumerable<DamageTargetData>), typeof(decimal),
                typeof(ValueProp), typeof(Creature), typeof(CardModel), typeof(CardPlay), typeof(ModifyDamageHookType)
            },
            expectedCustomCount: 1, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatPlayerTurnDamageCustom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(CreatureCmd), "GainBlock",
            new[] { typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(CardPlay), typeof(bool) },
            expectedCustomCount: 2, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatScale30Cap04Custom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(CreatureCmd), "Heal",
            new[] { typeof(Creature), typeof(decimal), typeof(bool) },
            expectedCustomCount: 1, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatTiny04Custom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(PowerCmd), "Apply",
            new[]
            {
                typeof(PlayerChoiceContext), typeof(PowerModel), typeof(Creature), typeof(decimal),
                typeof(Creature), typeof(CardModel), typeof(bool)
            },
            expectedCustomCount: 1, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatTiny04Custom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(PowerCmd), "ModifyAmount", null,
            expectedCustomCount: 1, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatTiny04Custom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(PowerCmd), "Remove", new[] { typeof(PowerModel) },
            expectedCustomCount: 1, expectedWaitCount: 0,
            customReplacement: M(nameof(CombatTiny04Custom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(OrbQueue), "SmallWait", Type.EmptyTypes,
            expectedCustomCount: 1, expectedWaitCount: 1,
            customReplacement: M(nameof(CombatTiny03Custom)),
            wait2Replacement: M(nameof(CombatCap02Wait2)),
            wait3Replacement: M(nameof(CombatCap02Wait3))),
        new WaitRule(typeof(OrbModel), "TriggerPassive", null,
            expectedCustomCount: 1, expectedWaitCount: 1,
            customReplacement: M(nameof(CombatTiny03Custom)),
            wait2Replacement: M(nameof(CombatCap02Wait2)),
            wait3Replacement: M(nameof(CombatCap02Wait3))),

        // --- Pillar 2: Game Over & Post-Run -------------------------------------------------
        new WaitRule(typeof(RunManager), "GuaranteeKillAllPlayers", Type.EmptyTypes,
            expectedCustomCount: 1, expectedWaitCount: 0,
            customReplacement: M(nameof(GameOverTiny03Custom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(NGameOverScreen), "AnimateScoreLines", Type.EmptyTypes,
            expectedCustomCount: 0, expectedWaitCount: 1,
            customReplacement: null,
            wait2Replacement: M(nameof(GameOverCap03Wait2)),
            wait3Replacement: M(nameof(GameOverCap03Wait3))),
        new WaitRule(typeof(NGameOverScreen), "AnimateBadges", Type.EmptyTypes,
            expectedCustomCount: 0, expectedWaitCount: 2,
            customReplacement: null,
            wait2Replacement: M(nameof(GameOverCap03Wait2)),
            wait3Replacement: M(nameof(GameOverCap03Wait3))),
        new WaitRule(typeof(NGameOverScreen), "AnimateInQuote", Type.EmptyTypes,
            expectedCustomCount: 0, expectedWaitCount: 1,
            customReplacement: null,
            wait2Replacement: M(nameof(GameOverCap03Wait2)),
            wait3Replacement: M(nameof(GameOverCap03Wait3))),

        // --- Pillar 3: Rooms, Rewards & Transitions -----------------------------------------
        // Post-combat rewards delay (leaves NCardRewardSelectionScreen's 0.35s guard untouched).
        new WaitRule(typeof(NCombatUi), "ShowRewards", null,
            expectedCustomCount: 2, expectedWaitCount: 0,
            customReplacement: M(nameof(RoomsCap12Custom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(NCombatUi), "ProceedWithoutRewards", Type.EmptyTypes,
            expectedCustomCount: 0, expectedWaitCount: 1,
            customReplacement: null,
            wait2Replacement: M(nameof(RoomsCap12Wait2)),
            wait3Replacement: M(nameof(RoomsCap12Wait3))),

        // Campfire Rest / Smith post-select VFX waits (1.5-2.5s / 1.0-2.0s -> 0.20s).
        new WaitRule(typeof(HealRestSiteOption), "DoLocalPostSelectVfx", null,
            expectedCustomCount: 1, expectedWaitCount: 0,
            customReplacement: M(nameof(RoomsCap20Custom)), wait2Replacement: null, wait3Replacement: null),
        new WaitRule(typeof(SmithRestSiteOption), "DoLocalPostSelectVfx", null,
            expectedCustomCount: 1, expectedWaitCount: 0,
            customReplacement: M(nameof(RoomsCap20Custom)), wait2Replacement: null, wait3Replacement: null),

        // Shop open welcome delay (0.75s -> 0.10s).
        new WaitRule(typeof(NMerchantInventory), "ShowOpenInventory", Type.EmptyTypes,
            expectedCustomCount: 0, expectedWaitCount: 1,
            customReplacement: null,
            wait2Replacement: M(nameof(RoomsCap10Wait2)),
            wait3Replacement: M(nameof(RoomsCap10Wait3))),

        // Events setup (0.2s -> 0.02s) and option click confirmation pause (0.5s -> 0.04s).
        new WaitRule(typeof(NEventRoom), "SetupLayout", Type.EmptyTypes,
            expectedCustomCount: 0, expectedWaitCount: 1,
            customReplacement: null,
            wait2Replacement: M(nameof(RoomsCap02Wait2)),
            wait3Replacement: M(nameof(RoomsCap02Wait3))),
        new WaitRule(typeof(NEventOptionButton), "FlashConfirmation", Type.EmptyTypes,
            expectedCustomCount: 0, expectedWaitCount: 1,
            customReplacement: null,
            wait2Replacement: M(nameof(RoomsCap04Wait2)),
            wait3Replacement: M(nameof(RoomsCap04Wait3))),

        // Map travel path dots (0.3-0.8s -> 20% = 0.06-0.16s).
        new WaitRule(typeof(NMapScreen), "TravelToMapCoord", null,
            expectedCustomCount: 0, expectedWaitCount: 1,
            customReplacement: null,
            wait2Replacement: M(nameof(RoomsScale20Wait2)),
            wait3Replacement: M(nameof(RoomsScale20Wait3))),

        // Treasure chest relic awards (2.45s of Cmd.Wait -> 15% = ~0.37s).
        new WaitRule(typeof(NTreasureRoomRelicCollection), "AnimateRelicAwards", null,
            expectedCustomCount: 0, expectedWaitCount: 4,
            customReplacement: null,
            wait2Replacement: M(nameof(RoomsScale15Wait2)),
            wait3Replacement: M(nameof(RoomsScale15Wait3))),
    };

    // --- Combat replacements ----------------------------------------------------------------

    private static Task CombatZeroCustom(float fastSeconds, float standardSeconds, bool ignoreCombatEnd, CancellationToken ct) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Task.CompletedTask
            : Cmd.CustomScaledWait(fastSeconds, standardSeconds, ignoreCombatEnd, ct);

    private static Task CombatTiny02Custom(float fastSeconds, float standardSeconds, bool ignoreCombatEnd, CancellationToken ct) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(Math.Min(Math.Max(fastSeconds, 0f), 0.02f), ct, ignoreCombatEnd)
            : Cmd.CustomScaledWait(fastSeconds, standardSeconds, ignoreCombatEnd, ct);

    private static Task CombatTiny03Custom(float fastSeconds, float standardSeconds, bool ignoreCombatEnd, CancellationToken ct) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(Math.Min(Math.Max(fastSeconds, 0f), 0.03f), ct, ignoreCombatEnd)
            : Cmd.CustomScaledWait(fastSeconds, standardSeconds, ignoreCombatEnd, ct);

    private static Task CombatTiny04Custom(float fastSeconds, float standardSeconds, bool ignoreCombatEnd, CancellationToken ct) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(Math.Min(Math.Max(fastSeconds, 0f), 0.04f), ct, ignoreCombatEnd)
            : Cmd.CustomScaledWait(fastSeconds, standardSeconds, ignoreCombatEnd, ct);

    private static Task CombatScale30Cap04Custom(float fastSeconds, float standardSeconds, bool ignoreCombatEnd, CancellationToken ct) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(fastSeconds <= 0f ? 0f : Math.Min(fastSeconds * 0.3f, 0.04f), ct, ignoreCombatEnd)
            : Cmd.CustomScaledWait(fastSeconds, standardSeconds, ignoreCombatEnd, ct);

    private static Task CombatCardPlayCustom(float fastSeconds, float standardSeconds, bool ignoreCombatEnd, CancellationToken ct) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(fastSeconds <= 0f ? 0f : Math.Min(fastSeconds * 0.3f, 0.08f), ct, ignoreCombatEnd)
            : Cmd.CustomScaledWait(fastSeconds, standardSeconds, ignoreCombatEnd, ct);

    private static Task CombatPowerFlyCustom(float fastSeconds, float standardSeconds, bool ignoreCombatEnd, CancellationToken ct) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(fastSeconds <= 0f ? 0f : Math.Min(fastSeconds * 0.4f, 0.08f), ct, ignoreCombatEnd)
            : Cmd.CustomScaledWait(fastSeconds, standardSeconds, ignoreCombatEnd, ct);

    private static Task CombatPlayerTurnDamageCustom(float fastSeconds, float standardSeconds, bool ignoreCombatEnd, CancellationToken ct) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat && CombatManager.Instance?.IsEnemyTurnStarted != true
            ? Cmd.Wait(Math.Min(Math.Max(fastSeconds, 0f), 0.03f), ct, ignoreCombatEnd)
            : Cmd.CustomScaledWait(fastSeconds, standardSeconds, ignoreCombatEnd, ct);

    private static Task CombatScale25Wait2(float seconds, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(seconds * 0.25f, ignoreCombatEnd)
            : Cmd.Wait(seconds, ignoreCombatEnd);

    private static Task CombatScale25Wait3(float seconds, CancellationToken ct, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(seconds * 0.25f, ct, ignoreCombatEnd)
            : Cmd.Wait(seconds, ct, ignoreCombatEnd);

    private static Task CombatScale15Wait2(float seconds, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(seconds * 0.15f, ignoreCombatEnd)
            : Cmd.Wait(seconds, ignoreCombatEnd);

    private static Task CombatScale15Wait3(float seconds, CancellationToken ct, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(seconds * 0.15f, ct, ignoreCombatEnd)
            : Cmd.Wait(seconds, ct, ignoreCombatEnd);

    private static Task CombatCap12Wait2(float seconds, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(Math.Min(seconds, 0.12f), ignoreCombatEnd)
            : Cmd.Wait(seconds, ignoreCombatEnd);

    private static Task CombatCap12Wait3(float seconds, CancellationToken ct, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(Math.Min(seconds, 0.12f), ct, ignoreCombatEnd)
            : Cmd.Wait(seconds, ct, ignoreCombatEnd);

    private static Task CombatCap02Wait2(float seconds, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(Math.Min(seconds, 0.02f), ignoreCombatEnd)
            : Cmd.Wait(seconds, ignoreCombatEnd);

    private static Task CombatCap02Wait3(float seconds, CancellationToken ct, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastCombat
            ? Cmd.Wait(Math.Min(seconds, 0.02f), ct, ignoreCombatEnd)
            : Cmd.Wait(seconds, ct, ignoreCombatEnd);

    // --- Game Over replacements -------------------------------------------------------------

    private static Task GameOverTiny03Custom(float fastSeconds, float standardSeconds, bool ignoreCombatEnd, CancellationToken ct) =>
        ModRuntime.Enabled && PlayFastConfig.FastGameOver
            ? Cmd.Wait(Math.Min(Math.Max(fastSeconds, 0f), 0.03f), ct, ignoreCombatEnd)
            : Cmd.CustomScaledWait(fastSeconds, standardSeconds, ignoreCombatEnd, ct);

    private static Task GameOverCap03Wait2(float seconds, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastGameOver
            ? Cmd.Wait(Math.Min(seconds, 0.03f), ignoreCombatEnd)
            : Cmd.Wait(seconds, ignoreCombatEnd);

    private static Task GameOverCap03Wait3(float seconds, CancellationToken ct, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastGameOver
            ? Cmd.Wait(Math.Min(seconds, 0.03f), ct, ignoreCombatEnd)
            : Cmd.Wait(seconds, ct, ignoreCombatEnd);

    // --- Rooms, Rewards & Transitions replacements ------------------------------------------

    private static Task RoomsCap12Custom(float fastSeconds, float standardSeconds, bool ignoreCombatEnd, CancellationToken ct) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(Math.Min(Math.Max(fastSeconds, 0f), 0.12f), ct, ignoreCombatEnd)
            : Cmd.CustomScaledWait(fastSeconds, standardSeconds, ignoreCombatEnd, ct);

    private static Task RoomsCap20Custom(float fastSeconds, float standardSeconds, bool ignoreCombatEnd, CancellationToken ct) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(Math.Min(Math.Max(fastSeconds, 0f), 0.20f), ct, ignoreCombatEnd)
            : Cmd.CustomScaledWait(fastSeconds, standardSeconds, ignoreCombatEnd, ct);

    private static Task RoomsCap12Wait2(float seconds, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(Math.Min(seconds, 0.12f), ignoreCombatEnd)
            : Cmd.Wait(seconds, ignoreCombatEnd);

    private static Task RoomsCap12Wait3(float seconds, CancellationToken ct, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(Math.Min(seconds, 0.12f), ct, ignoreCombatEnd)
            : Cmd.Wait(seconds, ct, ignoreCombatEnd);

    private static Task RoomsCap10Wait2(float seconds, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(Math.Min(seconds, 0.10f), ignoreCombatEnd)
            : Cmd.Wait(seconds, ignoreCombatEnd);

    private static Task RoomsCap10Wait3(float seconds, CancellationToken ct, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(Math.Min(seconds, 0.10f), ct, ignoreCombatEnd)
            : Cmd.Wait(seconds, ct, ignoreCombatEnd);

    private static Task RoomsCap04Wait2(float seconds, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(Math.Min(seconds, 0.04f), ignoreCombatEnd)
            : Cmd.Wait(seconds, ignoreCombatEnd);

    private static Task RoomsCap04Wait3(float seconds, CancellationToken ct, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(Math.Min(seconds, 0.04f), ct, ignoreCombatEnd)
            : Cmd.Wait(seconds, ct, ignoreCombatEnd);

    private static Task RoomsCap02Wait2(float seconds, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(Math.Min(seconds, 0.02f), ignoreCombatEnd)
            : Cmd.Wait(seconds, ignoreCombatEnd);

    private static Task RoomsCap02Wait3(float seconds, CancellationToken ct, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(Math.Min(seconds, 0.02f), ct, ignoreCombatEnd)
            : Cmd.Wait(seconds, ct, ignoreCombatEnd);

    private static Task RoomsScale20Wait2(float seconds, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(seconds * 0.20f, ignoreCombatEnd)
            : Cmd.Wait(seconds, ignoreCombatEnd);

    private static Task RoomsScale20Wait3(float seconds, CancellationToken ct, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(seconds * 0.20f, ct, ignoreCombatEnd)
            : Cmd.Wait(seconds, ct, ignoreCombatEnd);

    private static Task RoomsScale15Wait2(float seconds, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(seconds * 0.15f, ignoreCombatEnd)
            : Cmd.Wait(seconds, ignoreCombatEnd);

    private static Task RoomsScale15Wait3(float seconds, CancellationToken ct, bool ignoreCombatEnd) =>
        ModRuntime.Enabled && PlayFastConfig.FastRooms
            ? Cmd.Wait(seconds * 0.15f, ct, ignoreCombatEnd)
            : Cmd.Wait(seconds, ct, ignoreCombatEnd);
}

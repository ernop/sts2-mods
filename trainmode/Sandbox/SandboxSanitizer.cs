using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves;

namespace TrainMode.Sandbox;

internal sealed record SandboxPreparedState(
    RunState SandboxState,
    SerializableRun ClonedSave,
    Player SandboxPlayer,
    EncounterModel? PreparedEncounter,
    EventModel? PreparedEvent,
    IReadOnlyList<string> AppliedMutationNotes,
    int PreStartHp,
    int PreStartMaxHp,
    int PreStartGold,
    IReadOnlyList<string> PreStartPotions,
    IReadOnlyDictionary<string, int> PreStartDeckCounts,
    IReadOnlyDictionary<string, int> PreStartRelicAmounts,
    int PreStartRemovedCardsCount = 0,
    int PreStartStolenLoot = 0)
{
    public SandboxPreparedState WithPostMutationBaseline(IReadOnlyList<string> notes)
    {
        PlayerMapPointHistoryEntry? hist = SandboxSanitizer.TryGetPlayerHistoryEntry(SandboxState, SandboxPlayer);
        return this with
        {
            AppliedMutationNotes = notes,
            PreStartHp = SandboxPlayer.Creature.CurrentHp,
            PreStartMaxHp = SandboxPlayer.Creature.MaxHp,
            PreStartGold = SandboxPlayer.Gold,
            PreStartPotions = SandboxPlayer.PotionSlots.Where(p => p != null).Select(p => p!.Id.Entry).ToList(),
            PreStartDeckCounts = SandboxSanitizer.CountDeckEntries(SandboxPlayer),
            PreStartRelicAmounts = SandboxSanitizer.CaptureRelicAmounts(SandboxPlayer),
            PreStartRemovedCardsCount = hist?.CardsRemoved.Count ?? 0,
            PreStartStolenLoot = hist?.StolenLoot ?? 0,
        };
    }
}

/// <summary>
/// Builds a completely isolated sandbox RunState from an in-memory SerializableRun snapshot,
/// sanitizes all 6 real-seed sources with the fresh altSeed, and applies any What-If mutations.
/// Never reads or mutates the real RunState or writes to disk.
/// </summary>
internal static class SandboxSanitizer
{
    private static readonly FieldInfo RunStateRngField =
        Reflect.Field(typeof(RunState), "<Rng>k__BackingField");

    private static readonly FieldInfo PlayerRngField =
        Reflect.Field(typeof(Player), "<PlayerRng>k__BackingField");

    private static readonly FieldInfo PlayerOddsField =
        Reflect.Field(typeof(Player), "<PlayerOdds>k__BackingField");

    private static readonly FieldInfo GrabBagDequesField =
        Reflect.Field(typeof(RelicGrabBag), "_deques");

    private static readonly FieldInfo ActRoomsField =
        Reflect.Field(typeof(ActModel), "_rooms");

    internal static SandboxPreparedState Prepare(SandboxScenario scenario)
    {
        if (string.IsNullOrWhiteSpace(scenario.AltSeed))
            throw new ArgumentException("SandboxScenario.AltSeed must be set.");

        ReadSaveResult<SerializableRun> cloned;
        if (!string.IsNullOrEmpty(scenario.BaseSaveJsonOverride))
        {
            cloned = SaveManager.FromJson<SerializableRun>(scenario.BaseSaveJsonOverride);
        }
        else
        {
            SerializableRun rawSnapshot = RunManager.Instance.ToSave(null);
            cloned = SaveManager.FromJson<SerializableRun>(SaveManager.ToJson(rawSnapshot));
        }
        if (!cloned.Success || cloned.SaveData == null)
            throw new InvalidOperationException($"Failed to deep-clone SerializableRun snapshot: {cloned.Status} ({cloned.ErrorMessage})");
        RunState sandboxState = RunState.FromSerializable(cloned.SaveData);
        RunState? realState = RunManager.Instance.DebugOnlyGetState();
        if (realState?.Map != null && realState.Map is not NullActMap)
            sandboxState.Map = realState.Map;
        string altSeed = scenario.AltSeed;

        if (!scenario.PreserveRealSeed)
        {
            // 1. Replace RunRngSet (all 12 Xoshiro256** streams + Seed + StringSeed).
            var newRunRng = new RunRngSet(altSeed);
            RunStateRngField.SetValue(sandboxState, newRunRng);

            // 2. Replace each Player's PlayerRngSet (all 4 streams) while keeping public odds floats intact.
            foreach (Player p in sandboxState.Players)
            {
                float savedCardOffset = p.PlayerOdds.CardRarity.CurrentValue;
                float savedPotionOdds = p.PlayerOdds.PotionReward.CurrentValue;
                int slotIndex = sandboxState.GetPlayerSlotIndex(p);
                ulong playerSeed = StringHelper.GetDeterministicHashCode(altSeed) + (ulong)slotIndex;
                var newPlayerRng = new PlayerRngSet(playerSeed);
                PlayerRngField.SetValue(p, newPlayerRng);
                var newOdds = new PlayerOddsSet(newPlayerRng);
                newOdds.CardRarity.OverrideCurrentValue(savedCardOffset);
                newOdds.PotionReward.OverrideCurrentValue(savedPotionOdds);
                PlayerOddsField.SetValue(p, newOdds);
            }

            // 3. Re-shuffle SharedRelicGrabBag and every Player.RelicGrabBag using altSeed UpFront RNG
            // after sorting by ModelId so the result is completely independent of real-seed ordering.
            ReshuffleGrabBag(sandboxState.SharedRelicGrabBag, sandboxState.Rng.UpFront);
            foreach (Player p in sandboxState.Players)
                ReshuffleGrabBag(p.RelicGrabBag, sandboxState.Rng.UpFront);

            // 4. Re-generate every Act's RoomSet queues using altSeed UpFront RNG while preserving
            // public Boss / SecondBoss / Ancient and already-visited counts.
            foreach (ActModel act in sandboxState.Acts)
                RegenerateActRooms(act, sandboxState);
        }

        Player me = LocalContext.GetMe(sandboxState) ?? sandboxState.Players[0];

        // Ensure CurrentMapPointHistoryEntry has a room entry before StartCombat logs MonsterIds.
        EnsureHistoryRoomEntry(sandboxState, scenario);

        // 5. Prepare EncounterModel / EventModel with alt-seed RNG (or preserve real seed RNG if requested).
        EncounterModel? preparedEncounter = null;
        if (scenario.RoomKind == SandboxRoomKind.Combat)
        {
            if (scenario.CanonicalEncounter == null)
                throw new InvalidOperationException("Combat sandbox scenario requires CanonicalEncounter.");
            preparedEncounter = scenario.CanonicalEncounter.CanonicalInstance.ToMutable();
            if (!scenario.PreserveRealSeed)
            {
                ulong encSeed = StringHelper.GetDeterministicHashCode(altSeed + ":" + preparedEncounter.Id.Entry);
                preparedEncounter.DebugSetRng(encSeed);
            }
        }

        EventModel? preparedEvent = null;
        if (scenario.RoomKind == SandboxRoomKind.Event)
        {
            if (scenario.CanonicalEvent == null)
                throw new InvalidOperationException("Event sandbox scenario requires CanonicalEvent.");
            preparedEvent = scenario.CanonicalEvent.CanonicalInstance;
        }

        var emptyNotes = Array.Empty<string>();
        var prePotions = me.PotionSlots.Where(p => p != null).Select(p => p!.Id.Entry).ToList();
        var preDeckCounts = CountDeckEntries(me);
        var preRelics = CaptureRelicAmounts(me);
        PlayerMapPointHistoryEntry? hist = TryGetPlayerHistoryEntry(sandboxState, me);

        return new SandboxPreparedState(
            sandboxState,
            cloned.SaveData,
            me,
            preparedEncounter,
            preparedEvent,
            emptyNotes,
            me.Creature.CurrentHp,
            me.Creature.MaxHp,
            me.Gold,
            prePotions,
            preDeckCounts,
            preRelics,
            hist?.CardsRemoved.Count ?? 0,
            hist?.StolenLoot ?? 0);
    }

    /// <summary>
    /// Executes hypothetical What-If mutations inside the already-swapped isolated sandbox using
    /// STS2's real Cmd pipelines (RelicCmd, CardPileCmd, CardCmd, PotionCmd, PlayerCmd, CreatureCmd)
    /// so obtain hooks, Max HP gains (e.g. Strawberry), Eggs, and counters trigger accurately.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> ApplyMutationsAsync(
        RunState sandboxState,
        Player player,
        SandboxScenario scenario)
    {
        var notes = new List<string>();
        foreach (HypotheticalMutation mut in scenario.Mutations)
        {
            await ApplyCmdMutationAsync(sandboxState, player, mut, notes);
        }

        if (scenario.OverrideStartHp.HasValue)
        {
            int targetHp = Math.Clamp(scenario.OverrideStartHp.Value, 1, player.Creature.MaxHp);
            player.Creature.SetCurrentHpInternal(targetHp);
            notes.Add($"HP set to {targetHp}/{player.Creature.MaxHp}");
        }

        return notes;
    }

    private static void ReshuffleGrabBag(RelicGrabBag bag, Rng rng)
    {
        if (GrabBagDequesField.GetValue(bag) is not Dictionary<RelicRarity, List<RelicModel>> deques)
            return;
        foreach (List<RelicModel> bucket in deques.Values)
        {
            if (bucket.Count <= 1) continue;
            bucket.Sort((a, b) => string.Compare(a.Id.Entry, b.Id.Entry, StringComparison.Ordinal));
            bucket.UnstableShuffle(rng);
        }
    }

    private static void RegenerateActRooms(ActModel act, RunState sandboxState)
    {
        var oldRooms = ActRoomsField.GetValue(act) as RoomSet;
        if (oldRooms == null)
            return;

        EncounterModel oldBoss = oldRooms.Boss;
        EncounterModel? oldSecondBoss = oldRooms.SecondBoss;
        AncientEventModel? oldAncient = oldRooms.HasAncient ? oldRooms.Ancient : null;
        int evVisited = oldRooms.eventsVisited;
        int normVisited = oldRooms.normalEncountersVisited;
        int eliteVisited = oldRooms.eliteEncountersVisited;
        int bossVisited = oldRooms.bossEncountersVisited;

        var fresh = new RoomSet();
        act.SetRooms(fresh);
        act.GenerateRooms(sandboxState);

        fresh.Boss = oldBoss;
        fresh.SecondBoss = oldSecondBoss;
        if (oldAncient != null)
            fresh.Ancient = oldAncient;
        fresh.eventsVisited = evVisited;
        fresh.normalEncountersVisited = normVisited;
        fresh.eliteEncountersVisited = eliteVisited;
        fresh.bossEncountersVisited = bossVisited;
    }

    private static async Task ApplyCmdMutationAsync(
        RunState sandboxState,
        Player player,
        HypotheticalMutation mut,
        List<string> notes)
    {
        switch (mut.Kind)
        {
            case HypotheticalMutationKind.AddCard when mut.Card != null:
            {
                CardModel card = sandboxState.CreateCard(mut.Card.CanonicalInstance, player);
                await CardPileCmd.Add(card, PileType.Deck, CardPilePosition.Bottom, null, skipVisuals: true);
                int targetUpgrades = Math.Max(mut.Upgraded ? 1 : 0, mut.Card.CurrentUpgradeLevel);
                for (int u = 0; u < targetUpgrades && card.IsUpgradable; u++)
                    CardCmd.Upgrade(card, CardPreviewStyle.None);
                if (mut.Card.Enchantment != null)
                {
                    EnchantmentModel ench = mut.Card.Enchantment.CanonicalInstance.ToMutable();
                    if (ench.CanEnchant(card))
                        CardCmd.Enchant(ench, card, mut.Card.Enchantment.Amount);
                }
                notes.Add($"+Card: {card.Title}");
                break;
            }
            case HypotheticalMutationKind.UpgradeDeckCard when mut.DeckCardIndex >= 0 && mut.DeckCardIndex < player.Deck.Cards.Count:
            {
                CardModel card = player.Deck.Cards[mut.DeckCardIndex];
                if (card.IsUpgradable)
                {
                    CardCmd.Upgrade(card, CardPreviewStyle.None);
                    notes.Add($"Upgrade: {card.Title}");
                }
                break;
            }
            case HypotheticalMutationKind.RemoveDeckCard when mut.DeckCardIndex >= 0 && mut.DeckCardIndex < player.Deck.Cards.Count:
            {
                CardModel card = player.Deck.Cards[mut.DeckCardIndex];
                string title = card.Title;
                await CardPileCmd.RemoveFromDeck(card, showPreview: false);
                notes.Add($"-Card: {title}");
                break;
            }
            case HypotheticalMutationKind.ObtainRelic when mut.Relic != null:
            {
                RelicModel relic = mut.Relic.CanonicalInstance.ToMutable();
                await RelicCmd.Obtain(relic, player);
                notes.Add($"+Relic: {relic.Title}");
                break;
            }
            case HypotheticalMutationKind.ProcurePotion when mut.Potion != null:
            {
                PotionModel potion = mut.Potion.CanonicalInstance.ToMutable();
                await PotionCmd.TryToProcure(potion, player);
                notes.Add($"+Potion: {potion.Title}");
                break;
            }
            case HypotheticalMutationKind.SpendGold when mut.Amount > 0:
            {
                await PlayerCmd.LoseGold(mut.Amount, player);
                notes.Add($"-{mut.Amount}g");
                break;
            }
            case HypotheticalMutationKind.HealHp when mut.Amount > 0:
            {
                int before = player.Creature.CurrentHp;
                await CreatureCmd.Heal(player.Creature, mut.Amount, playAnim: false);
                notes.Add($"Heal +{player.Creature.CurrentHp - before} -> {player.Creature.CurrentHp}/{player.Creature.MaxHp}");
                break;
            }
            case HypotheticalMutationKind.SetHp:
            {
                int newHp = Math.Clamp(mut.Amount, 1, player.Creature.MaxHp);
                player.Creature.SetCurrentHpInternal(newHp);
                notes.Add($"HP={newHp}");
                break;
            }
        }
    }

    private static void EnsureHistoryRoomEntry(RunState sandboxState, SandboxScenario scenario)
    {
        RoomType rt = scenario.RoomKind switch
        {
            SandboxRoomKind.Combat => scenario.CanonicalEncounter?.RoomType ?? RoomType.Monster,
            SandboxRoomKind.Event => RoomType.Event,
            _ => RoomType.Monster,
        };
        ModelId? modelId = scenario.RoomKind switch
        {
            SandboxRoomKind.Combat => scenario.CanonicalEncounter?.Id,
            SandboxRoomKind.Event => scenario.CanonicalEvent?.Id,
            _ => null,
        };

        MapPointHistoryEntry? currentEntry = sandboxState.CurrentMapPointHistoryEntry;
        if (currentEntry == null)
        {
            sandboxState.AppendToMapPointHistory(MegaCrit.Sts2.Core.Map.MapPointType.Monster, rt, modelId);
        }
        else if (currentEntry.Rooms.Count == 0 || currentEntry.Rooms.Last().RoomType != rt || currentEntry.Rooms.Last().ModelId != modelId)
        {
            currentEntry.Rooms.Add(new MapPointRoomHistoryEntry
            {
                RoomType = rt,
                ModelId = modelId,
            });
        }
    }

    internal static PlayerMapPointHistoryEntry? TryGetPlayerHistoryEntry(RunState? state, Player player) =>
        state?.CurrentMapPointHistoryEntry?.PlayerStats?.FirstOrDefault(e => e.PlayerId == player.NetId);

    internal static Dictionary<string, int> CountDeckEntries(Player player)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (CardModel card in player.Deck.Cards)
        {
            string key = $"{card.Title} (u{card.CurrentUpgradeLevel})";
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        return counts;
    }

    internal static Dictionary<string, int> CaptureRelicAmounts(Player player)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (RelicModel r in player.Relics)
        {
            string title = r.Title.Exists() ? r.Title.GetFormattedText() : r.Id.Entry;
            map[title] = r.ShowCounter ? r.DisplayAmount : (r.Status == MegaCrit.Sts2.Core.Entities.Relics.RelicStatus.Disabled ? -1 : 0);
        }
        return map;
    }
}

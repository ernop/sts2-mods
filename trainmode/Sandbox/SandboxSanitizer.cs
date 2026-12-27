using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Gold;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Unlocks;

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
    int PreStartStolenLoot = 0,
    IReadOnlyList<MultiEncounterGroup>? MultiEncounterGroups = null)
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
/// Reconstruct the map and bind odds to the correct RNG streams before applying any choices.
/// </summary>
internal static class SandboxSanitizer
{
    private static readonly FieldInfo GrabBagDequesField =
        Reflect.Field(typeof(RelicGrabBag), "_deques");

    private static readonly FieldInfo ActRoomsField =
        Reflect.Field(typeof(ActModel), "_rooms");

    private static readonly FieldInfo EncounterMonstersWithSlotsField =
        Reflect.Field(typeof(EncounterModel), "_monstersWithSlots");

    internal static SandboxPreparedState Prepare(SandboxScenario scenario)
    {
        if (string.IsNullOrWhiteSpace(scenario.AltSeed))
            throw new ArgumentException("SandboxScenario.AltSeed must be set.");

        string json = scenario.Historical?.SaveJson ?? scenario.BaseSaveJsonOverride
            ?? SaveManager.ToJson(RunManager.Instance.ToSave(null));
        var cloned = SaveManager.FromJson<SerializableRun>(json);
        if (!cloned.Success || cloned.SaveData == null)
            throw new InvalidOperationException($"Failed to deep-clone SerializableRun snapshot: {cloned.Status} ({cloned.ErrorMessage})");
        SerializableRun save = cloned.SaveData;
        if (save.Players.Count != 1 || save.DailyTime.HasValue ||
            (scenario.Historical == null && (!RunManager.Instance.IsSingleplayerOrFakeMultiplayer || RunManager.Instance.DailyTime.HasValue)))
            throw new InvalidOperationException("Practice is available only in single-player runs outside the Daily Challenge.");

        string altSeed = scenario.AltSeed;
        if (!scenario.PreserveRealSeed)
        {
            if (scenario.PreserveWorldState)
            {
                // Fresh-seed Stats Mode combat: RunRngSet owns all combat RNG streams
                // (Shuffle, CombatCardGeneration, CombatPotionGeneration, CombatCardSelection,
                // CombatEnergyCosts, CombatTargets, MonsterAi, Niche, CombatOrbs).
                // Keep world-generation state (Acts room queues, relic grab bags, PlayerRngSet)
                // untouched, and restore pre-combat SerializableRng on commit.
                save.SerializableRng = new RunRngSet(altSeed).ToSerializable();
            }
            else
            {
                // FromSerializable binds each odds object to its RNG. Replacing streams later
                // would leave the unknown-room roll on the original seed.
                save.SerializableRng = new RunRngSet(altSeed).ToSerializable();
                save.Players[0].Rng = new PlayerRngSet(StringHelper.GetDeterministicHashCode(altSeed)).ToSerializable();
            }
        }

        // Player sets IsActiveForHooks in its constructor. Healing after load alone leaves a dead player's hooks off.
        if (save.Players[0].CurrentHp <= 0)
            save.Players[0].CurrentHp = save.Players[0].MaxHp;
        save.WinTime = 0;
        bool crossAct = scenario.TargetAct is { } owner && save.Acts[save.CurrentActIndex].Id != owner.Id;
        if (crossAct)
        {
            if (scenario.TargetAct!.Index < 0)
                throw new InvalidOperationException($"Target act {scenario.TargetAct.Id.Entry} has no valid act index.");
            Rng actRng = new RunRngSet(altSeed).UpFront;
            // The challenge map is synthetic even when this act is still locked.
            UnlockState unlocks = UnlockState.all;
            bool isBlitz = save.GameMode == GameMode.Blitz;
            if (save.Acts.Count <= scenario.TargetAct.Index)
            {
                IReadOnlyList<ActModel> defaults = ActModel.GetDefaultList();
                while (save.Acts.Count <= scenario.TargetAct.Index)
                {
                    ActModel filler = defaults[Math.Min(save.Acts.Count, defaults.Count - 1)].ToMutable();
                    filler.GenerateRooms(actRng, unlocks, isMultiplayer: false, isBlitz: isBlitz);
                    save.Acts.Add(filler.ToSave());
                }
            }
            ActModel target = scenario.TargetAct.ToMutable();
            target.GenerateRooms(actRng, unlocks, isMultiplayer: false, isBlitz: isBlitz);
            save.Acts[target.Index] = target.ToSave();
            save.CurrentActIndex = target.Index;
            save.VisitedMapCoords.Clear();
            save.MapDrawings = null;
        }
        RunState sandboxState = RunState.FromSerializable(save);
        if (scenario.Historical != null || crossAct)
        {
            if (scenario.CanonicalEncounter is { RoomType: RoomType.Boss } boss)
                sandboxState.Act.SetBossEncounter(boss.CanonicalInstance);
            sandboxState.Map = sandboxState.GameMode == GameMode.Blitz
                ? new BlitzActMap(sandboxState)
                : sandboxState.Act.CreateMap(sandboxState, replaceTreasureWithElites: false);
        }
        else
        {
            var map = save.Acts[save.CurrentActIndex].SavedMap
                ?? throw new InvalidOperationException("Cannot practice without a saved map.");
            sandboxState.Map = sandboxState.GameMode == GameMode.Blitz
                ? new BlitzActMap(map, sandboxState)
                : new SavedActMap(map);
        }

        if (!scenario.PreserveRealSeed && !scenario.PreserveWorldState)
        {
            // Re-shuffle SharedRelicGrabBag and every Player.RelicGrabBag using altSeed UpFront RNG
            // after sorting by ModelId so the result is completely independent of real-seed ordering.
            ReshuffleGrabBag(sandboxState.SharedRelicGrabBag, sandboxState.Rng.UpFront);
            foreach (Player p in sandboxState.Players)
                ReshuffleGrabBag(p.RelicGrabBag, sandboxState.Rng.UpFront);

            // Re-generate every Act's RoomSet queues using altSeed UpFront RNG while preserving
            // public Boss / SecondBoss / Ancient and already-visited counts.
            foreach (ActModel act in sandboxState.Acts)
                RegenerateActRooms(act, sandboxState);
        }

        Player me = sandboxState.Players.Single();

        var emptyNotes = Array.Empty<string>();
        var prePotions = me.PotionSlots.Where(p => p != null).Select(p => p!.Id.Entry).ToList();
        var preDeckCounts = CountDeckEntries(me);
        var preRelics = CaptureRelicAmounts(me);
        PlayerMapPointHistoryEntry? hist = TryGetPlayerHistoryEntry(sandboxState, me);

        return new SandboxPreparedState(
            sandboxState,
            cloned.SaveData,
            me,
            PreparedEncounter: null,
            PreparedEvent: null,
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

    // Monster generation consults RunManager.Instance for ascension and Dread.
    // It must see the detached run, including when the host is the main menu.
    internal static SandboxPreparedState PrepareRoom(SandboxPreparedState source, SandboxScenario scenario)
    {
        RunState sandboxState = source.SandboxState;
        string altSeed = scenario.AltSeed;
        // Prepare EncounterModel / EventModel with alt-seed RNG (or preserve real seed RNG if requested).
        EncounterModel? preparedEncounter = null;
        IReadOnlyList<MultiEncounterGroup>? multiEncounterGroups = null;
        if (scenario.RoomKind == SandboxRoomKind.Combat)
        {
            if (scenario.CanonicalEncounter == null)
                throw new InvalidOperationException("Combat sandbox scenario requires CanonicalEncounter.");

            if (scenario.IsMultiEncounter)
            {
                (preparedEncounter, multiEncounterGroups) = PrepareMultiEncounter(scenario, sandboxState, altSeed);
            }
            else
            {
                preparedEncounter = scenario.CanonicalEncounter.CanonicalInstance.ToMutable();
                if (scenario.CombatRoomDescriptor?.EncounterState != null)
                    preparedEncounter.LoadCustomState(scenario.CombatRoomDescriptor.EncounterState);
                if (!scenario.PreserveRealSeed)
                {
                    ulong encSeed = StringHelper.GetDeterministicHashCode(altSeed + ":" + preparedEncounter.Id.Entry);
                    preparedEncounter.DebugSetRng(encSeed);
                }
            }
        }

        EventModel? preparedEvent = null;
        if (scenario.RoomKind == SandboxRoomKind.Event)
        {
            if (scenario.CanonicalEvent == null)
                throw new InvalidOperationException("Event sandbox scenario requires CanonicalEvent.");
            preparedEvent = scenario.CanonicalEvent.CanonicalInstance;
        }

        EnsureHistoryRoomEntry(sandboxState, scenario, preparedEncounter);
        return source with
        {
            PreparedEncounter = preparedEncounter,
            PreparedEvent = preparedEvent,
            MultiEncounterGroups = multiEncounterGroups,
        };
    }

    private static (EncounterModel Host, IReadOnlyList<MultiEncounterGroup> Groups) PrepareMultiEncounter(
        SandboxScenario scenario,
        RunState sandboxState,
        string altSeed)
    {
        var components = new List<EncounterModel>(1 + scenario.AdditionalCanonicalEncounters.Count)
        {
            scenario.CanonicalEncounter!.CanonicalInstance,
        };
        foreach (EncounterModel extra in scenario.AdditionalCanonicalEncounters)
            components.Add(extra.CanonicalInstance);

        if (components.Any(c => c.RoomType != RoomType.Elite))
            throw new InvalidOperationException("Only elite encounters can be combined.");

        // Use the same order for every locale and seed. Each act has at most
        // one elite scene. A scene-less host inherits the base Slots getter.
        var ordered = components.OrderBy(c => c.HasScene).ThenBy(c => c.Id.Entry, StringComparer.Ordinal).ToList();
        EncounterModel host = ordered.First(c => !c.HasScene).ToMutable();

        var combined = new List<(MonsterModel, string?)>();
        var groups = new List<MultiEncounterGroup>(ordered.Count);
        var usedSlots = new HashSet<string>(StringComparer.Ordinal);

        for (int idx = 0; idx < ordered.Count; idx++)
        {
            EncounterModel canonicalComp = ordered[idx];
            EncounterModel comp = canonicalComp.ToMutable();
            if (!scenario.PreserveRealSeed)
                comp.DebugSetRng(StringHelper.GetDeterministicHashCode($"{altSeed}:{canonicalComp.Id.Entry}"));

            comp.GenerateMonstersWithSlots(sandboxState);
            var members = new List<MultiEncounterSlotEntry>(comp.MonstersWithSlots.Count);
            var componentUsedSlots = new HashSet<string>(StringComparer.Ordinal);

            foreach (var (monster, origSlot) in comp.MonstersWithSlots)
            {
                if (canonicalComp.HasScene != (origSlot != null))
                    throw new InvalidOperationException($"Inconsistent elite slot template: {canonicalComp.Id.Entry}");
                string assignedSlot = origSlot ?? $"tm_{idx}_{members.Count}";
                if (assignedSlot.Length == 0 || !usedSlots.Add(assignedSlot))
                    throw new InvalidOperationException($"Invalid or duplicate elite slot: {assignedSlot}");
                componentUsedSlots.Add(assignedSlot);
                combined.Add((monster, assignedSlot));
                members.Add(new MultiEncounterSlotEntry(assignedSlot, origSlot));
            }

            var extraSummonSlots = new List<string>();
            foreach (string declaredSlot in canonicalComp.Slots)
            {
                if (componentUsedSlots.Contains(declaredSlot))
                    continue;
                if (!canonicalComp.HasScene || string.IsNullOrWhiteSpace(declaredSlot) || !usedSlots.Add(declaredSlot))
                    throw new InvalidOperationException($"Invalid or duplicate elite summon slot: {declaredSlot}");
                extraSummonSlots.Add(declaredSlot);
            }

            groups.Add(new MultiEncounterGroup(canonicalComp, members, extraSummonSlots));
        }

        EncounterMonstersWithSlotsField.SetValue(host, (IReadOnlyList<(MonsterModel, string?)>)combined);
        return (host, groups);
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
        if (scenario.OverrideStartHp.HasValue)
        {
            int targetHp = Math.Clamp(scenario.OverrideStartHp.Value, 1, player.Creature.MaxHp);
            player.Creature.SetCurrentHpInternal(targetHp);
            notes.Add($"HP before choice {targetHp}/{player.Creature.MaxHp}");
        }

        // Bind deck choices before a purchase can insert, remove or transform a card.
        CardModel[] originalDeck = player.Deck.Cards.ToArray();
        foreach (HypotheticalMutation mut in scenario.Mutations)
        {
            if (!SandboxSession.IsCurrent)
                throw new InvalidOperationException("Practice ended. Reopen the decision screen.");
            if (mut.MerchantBaseCost.HasValue)
                await PurchaseAsync(sandboxState, player, originalDeck, mut, notes);
            else
                await ApplyCmdMutationAsync(sandboxState, player, originalDeck, mut, notes);
        }
        return notes;
    }

    private static void ReshuffleGrabBag(RelicGrabBag bag, Rng rng)
    {
        if (GrabBagDequesField.GetValue(bag) is not Dictionary<RelicRarity, List<RelicModel>> deques)
            throw new InvalidOperationException("Cannot separate practice relics from the original seed.");
        foreach (List<RelicModel> bucket in deques.OrderBy(pair => pair.Key).Select(pair => pair.Value))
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

    private static readonly FieldInfo MerchantCostField = Reflect.Field(typeof(MerchantEntry), "_cost");
    private static readonly MethodInfo SetMerchantCard = Reflect.PropertySetter(typeof(MerchantCardEntry), "CreationResult");

    internal static int MerchantBaseCost(MerchantEntry entry) =>
        (int)(MerchantCostField.GetValue(entry) ?? throw new InvalidOperationException("Missing shop price."));

    private static CardModel ChosenCard(Player player, CardModel[] originalDeck, HypotheticalMutation mut)
    {
        if ((uint)mut.DeckCardIndex >= (uint)originalDeck.Length)
            throw new InvalidOperationException("The selected card is missing. Refresh the deck.");
        CardModel card = originalDeck[mut.DeckCardIndex];
        if (mut.Card == null || card.Id != mut.Card.Id || card.FloorAddedToDeck != mut.Card.FloorAddedToDeck ||
            !player.Deck.Cards.Any(c => ReferenceEquals(c, card)))
            throw new InvalidOperationException("The selected copy changed. Select the card again.");
        return card;
    }

    private static MerchantCardEntry MakeCardEntry(RunState state, Player player, CardModel offer)
    {
        // Populate() would roll new stock. Keep the displayed enchantment, props and upgrade count.
        CardModel card = state.LoadCard(offer.ToSerializable(), player);
        var entry = new MerchantCardEntry(player, new[] { card.CanonicalInstance }, card.Type);
        var creation = new CardCreationResult(card);
        Hook.ModifyMerchantCardCreationResults(state, player, new List<CardCreationResult> { creation });
        SetMerchantCard.Invoke(entry, new object[] { creation });
        return entry;
    }

    private static async Task PurchaseAsync(
        RunState state, Player player, CardModel[] originalDeck, HypotheticalMutation mut, List<string> notes)
    {
        MerchantEntry entry = mut.Kind switch
        {
            HypotheticalMutationKind.AddCard when mut.Card != null => MakeCardEntry(state, player, mut.Card),
            HypotheticalMutationKind.ObtainRelic when mut.Relic != null =>
                new MerchantRelicEntry(mut.Relic.CanonicalInstance.ToMutable(), player),
            HypotheticalMutationKind.ProcurePotion when mut.Potion != null =>
                new MerchantPotionEntry(mut.Potion.CanonicalInstance.ToMutable(), player),
            HypotheticalMutationKind.RemoveDeckCard => new MerchantCardRemovalEntry(player),
            _ => throw new InvalidOperationException("Unsupported shop purchase. Select a different item."),
        };

        // There is no live shop in the detached run. Vanilla only applies price hooks
        // inside MerchantRoom, so freeze the current quote on this disposable entry.
        int price = (int)Hook.ModifyMerchantPrice(state, player, entry, mut.MerchantBaseCost!.Value);
        if (price != mut.Amount || price < 0 || price > player.Gold)
            throw new InvalidOperationException($"{mut.Description} costs {price}g in this order. Clear and rebuild the package.");
        MerchantCostField.SetValue(entry, price);
        if (entry.Cost != price)
            throw new InvalidOperationException("The shop price changed. Reopen the shop simulator.");

        if (entry is MerchantCardRemovalEntry removal)
        {
            // Vanilla's removal entry prompts for a card. Use the already selected copy.
            CardModel card = ChosenCard(player, originalDeck, mut);
            if (!card.IsRemovable)
                throw new InvalidOperationException("This card cannot be removed. Choose a different card.");
            await CardPileCmd.RemoveFromDeck(card, showPreview: false);
            player.ExtraFields.CardShopRemovalsUsed++;
            await PlayerCmd.LoseGold(price, player, GoldLossType.Spent);
            removal.SetUsed();
            await Hook.AfterItemPurchased(state, player, removal, price);
        }
        else if (!await entry.OnTryPurchaseUnsynchronized(null))
        {
            throw new InvalidOperationException($"Cannot buy {mut.Description}. Check purchase order, available slots and relics.");
        }
        notes.Add($"{mut.Description} ({price}g)");
    }

    private static async Task ApplyCmdMutationAsync(
        RunState sandboxState, Player player, CardModel[] originalDeck, HypotheticalMutation mut, List<string> notes)
    {
        switch (mut.Kind)
        {
            case HypotheticalMutationKind.AddCard when mut.Card != null:
            {
                CardModel card = sandboxState.LoadCard(mut.Card.ToSerializable(), player);
                var result = await CardPileCmd.Add(card, PileType.Deck, CardPilePosition.Bottom, null, skipVisuals: true);
                if (!result.success)
                    throw new InvalidOperationException($"Could not add {mut.Description}. Check deck restrictions or skip the card.");
                notes.Add($"+Card: {result.cardAdded.Title}");
                break;
            }
            case HypotheticalMutationKind.UpgradeDeckCard:
            {
                CardModel card = ChosenCard(player, originalDeck, mut);
                if (!card.IsUpgradable)
                    throw new InvalidOperationException("This card cannot be upgraded. Select another copy.");
                CardCmd.Upgrade(card, CardPreviewStyle.None);
                await Hook.AfterRestSiteSmith(sandboxState, player);
                notes.Add($"Upgrade: {card.Title}");
                break;
            }
            case HypotheticalMutationKind.RemoveDeckCard:
            {
                CardModel card = ChosenCard(player, originalDeck, mut);
                string title = card.Title;
                await CardPileCmd.RemoveFromDeck(card, showPreview: false);
                notes.Add($"-Card: {title}");
                break;
            }
            case HypotheticalMutationKind.ObtainRelic when mut.Relic != null:
            {
                RelicModel relic = mut.Relic.CanonicalInstance.ToMutable();
                await RelicCmd.Obtain(relic, player);
                notes.Add($"+Relic: {mut.Description}");
                break;
            }
            case HypotheticalMutationKind.ProcurePotion when mut.Potion != null:
            {
                PotionModel potion = mut.Potion.CanonicalInstance.ToMutable();
                var result = await PotionCmd.TryToProcure(potion, player);
                if (!result.success)
                    throw new InvalidOperationException($"Cannot take {mut.Description} ({result.failureReason}). Check slots and relics or skip it.");
                notes.Add($"+Potion: {mut.Description}");
                break;
            }
            case HypotheticalMutationKind.Rest:
            {
                int before = player.Creature.CurrentHp;
                await HealRestSiteOption.ExecuteRestSiteHeal(player, isMimicked: false);
                notes.Add($"Rest: {before} → {player.Creature.CurrentHp}/{player.Creature.MaxHp}");
                break;
            }
            default:
                throw new InvalidOperationException("Unsupported choice. Refresh the decision screen.");
        }
    }

    private static void EnsureHistoryRoomEntry(RunState sandboxState, SandboxScenario scenario, EncounterModel? preparedEncounter)
    {
        RoomType rt = scenario.RoomKind switch
        {
            SandboxRoomKind.Combat => preparedEncounter!.RoomType,
            SandboxRoomKind.Event => RoomType.Event,
            _ => RoomType.Monster,
        };
        ModelId? modelId = scenario.RoomKind switch
        {
            SandboxRoomKind.Combat => preparedEncounter!.Id,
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

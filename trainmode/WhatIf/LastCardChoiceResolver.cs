using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using TrainMode.Core;
using TrainMode.Sandbox;

namespace TrainMode.WhatIf;

internal sealed record LastCardChoiceContext(
    int Floor,
    string SummaryTooltip,
    IReadOnlyList<WhatIfCandidate> Candidates);

/// <summary>
/// Resolves the player's most recent card reward / card choice from public MapPointHistory so
/// staged combats can test counterfactual picks ("What if I had taken X instead?").
/// </summary>
internal static class LastCardChoiceResolver
{
    private static readonly ConditionalWeakTable<PlayerMapPointHistoryEntry, ObservedReward> Offers = new();

    internal static void Observe(RunState state, Player player, IReadOnlyList<CardCreationResult> options)
    {
        PlayerMapPointHistoryEntry? entry = SandboxSanitizer.TryGetPlayerHistoryEntry(state, player);
        if (entry == null || options.Count == 0)
            return;
        Offers.AddOrUpdate(entry, new ObservedReward(entry.CardChoices.Count,
            options.Select(o => (o.Card.Id.Entry, o.Card.CurrentUpgradeLevel)).ToArray()));
    }

    internal static LastCardChoiceContext? TryResolve(RunState state, Player player, out string? unavailableReason)
    {
        unavailableReason = null;
        var flattened = new List<(int Floor, PlayerMapPointHistoryEntry PlayerStats)>();
        int floor = 1;
        foreach (IReadOnlyList<MapPointHistoryEntry> actHist in state.MapPointHistory)
        {
            foreach (MapPointHistoryEntry entry in actHist)
            {
                PlayerMapPointHistoryEntry? ps =
                    entry.PlayerStats.FirstOrDefault(p => p.PlayerId == player.NetId);
                if (ps != null)
                    flattened.Add((floor, ps));
                floor++;
            }
        }

        for (int i = flattened.Count - 1; i >= 0; i--)
        {
            (int choiceFloor, PlayerMapPointHistoryEntry ps) = flattened[i];
            if (ps.CardChoices.Count == 0)
                continue;
            if (!Offers.TryGetValue(ps, out var observed))
            {
                unavailableReason = "Last offer was not seen this session. Compare after your next card reward.";
                return null;
            }

            var allSpecs = new List<CardChoiceOptionSpec>(ps.CardChoices.Count);
            for (int idx = 0; idx < ps.CardChoices.Count; idx++)
            {
                CardChoiceHistoryEntry raw = ps.CardChoices[idx];
                CardModel? preview = TryModelFromSerializable(raw);
                string cardId = raw.Card.Id?.Entry ?? preview?.Id.Entry ?? "";
                string title = preview?.Title ?? cardId;
                allSpecs.Add(new CardChoiceOptionSpec(
                    cardId,
                    title,
                    raw.Card.CurrentUpgradeLevel,
                    raw.wasPicked,
                    idx));
            }

            IReadOnlyList<CardChoiceOptionSpec> slice = LastCardChoiceLogic.ExtractLastRewardSlice(allSpecs, observed);
            if (slice.Count == 0)
            {
                unavailableReason = "Last offer could not be matched to one choice. Compare after your next reward.";
                return null;
            }

            CardChoiceOptionSpec? picked = slice.FirstOrDefault(x => x.WasPicked);
            var candidates = new List<WhatIfCandidate>(slice.Count + 2);
            if (picked != null)
            {
                var deckSpecs = new List<DeckCardSpec>(player.Deck.Cards.Count);
                for (int d = 0; d < player.Deck.Cards.Count; d++)
                {
                    CardModel dc = player.Deck.Cards[d];
                    deckSpecs.Add(new DeckCardSpec(d, dc.Id.Entry, dc.CurrentUpgradeLevel, dc.FloorAddedToDeck));
                }
                var (matchedDeckIdx, upgradedSince) = LastCardChoiceLogic.MatchPickedDeckIndex(deckSpecs, picked, choiceFloor);
                if (!matchedDeckIdx.HasValue || flattened.Skip(i).Any(f => f.PlayerStats.CardsRemoved.Any(
                        c => c.Id?.Entry == picked.CardId && c.FloorAddedToDeck == choiceFloor)))
                {
                    unavailableReason = "The picked copy is missing or ambiguous. Compare after your next reward.";
                    return null;
                }
                CardModel pickedModel = player.Deck.Cards[matchedDeckIdx.Value];
                var remove = new HypotheticalMutation(HypotheticalMutationKind.RemoveDeckCard,
                    pickedModel.Title, Card: pickedModel, DeckCardIndex: matchedDeckIdx.Value);
                candidates.Add(new WhatIfCandidate(
                    $"Current Deck (+{pickedModel.Title} F{choiceFloor})",
                    Array.Empty<HypotheticalMutation>(),
                    "Actual pick",
                    pickedModel));

                foreach (CardChoiceOptionSpec alt in slice)
                {
                    if (alt.OptionIndex == picked.OptionIndex)
                        continue;
                    CardModel? altModel = TryModelFromSerializable(ps.CardChoices[alt.OptionIndex]);
                    if (altModel == null)
                        continue;

                    candidates.Add(new WhatIfCandidate(
                        $"Swap for {altModel.Title}",
                        new[] { remove, new HypotheticalMutation(HypotheticalMutationKind.AddCard,
                            altModel.Title, Card: altModel, Upgraded: altModel.IsUpgraded) },
                        $"Replace {pickedModel.Title} in today’s deck",
                        altModel));
                }

                candidates.Add(new WhatIfCandidate(
                    $"Skip (drop {pickedModel.Title})",
                    new[] { remove },
                    upgradedSince ? "Also loses the later upgrade" : "Remove this pick from today’s deck"));
            }
            else
            {
                candidates.Add(new WhatIfCandidate(
                    $"Current Deck (Skipped F{choiceFloor})",
                    Array.Empty<HypotheticalMutation>(),
                    "Actual skip"));

                foreach (CardChoiceOptionSpec alt in slice)
                {
                    CardModel? altModel = TryModelFromSerializable(ps.CardChoices[alt.OptionIndex]);
                    if (altModel == null)
                        continue;
                    candidates.Add(new WhatIfCandidate(
                        $"Add {altModel.Title}",
                        new[] { new HypotheticalMutation(HypotheticalMutationKind.AddCard, altModel.Title, Card: altModel, Upgraded: altModel.IsUpgraded) },
                        "Add to today’s deck",
                        altModel));
                }
            }

            if (candidates.Count <= 1)
            {
                unavailableReason = "No alternative card was available. Compare after your next reward.";
                return null;
            }

            string offeredTitles = string.Join(", ", slice.Select(o => o.Title));
            string actionSummary = picked != null ? $"picked {picked.Title}" : "skipped all";
            return new LastCardChoiceContext(
                choiceFloor,
                $"Floor {choiceFloor} · {actionSummary} · {offeredTitles}. Swap in today’s deck, keeping later choices.",
                candidates);
        }

        return null;
    }

    private static CardModel? TryModelFromSerializable(CardChoiceHistoryEntry entry)
    {
        if (entry.Card.Id == null)
            return null;
        return CardModel.FromSerializable(entry.Card);
    }
}

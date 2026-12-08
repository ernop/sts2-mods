using System;
using System.Collections.Generic;
using System.Linq;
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
    internal static LastCardChoiceContext? TryResolve(RunState state, Player player)
    {
        var flattened = new List<(int Floor, PlayerMapPointHistoryEntry PlayerStats)>();
        int floor = 1;
        foreach (IReadOnlyList<MapPointHistoryEntry> actHist in state.MapPointHistory)
        {
            foreach (MapPointHistoryEntry entry in actHist)
            {
                PlayerMapPointHistoryEntry? ps =
                    entry.PlayerStats.FirstOrDefault(p => p.PlayerId == player.NetId) ??
                    entry.PlayerStats.FirstOrDefault();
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

            IReadOnlyList<CardChoiceOptionSpec> slice = LastCardChoiceLogic.ExtractLastRewardSlice(allSpecs);
            if (slice.Count == 0)
                continue;

            CardChoiceOptionSpec? picked = slice.FirstOrDefault(x => x.WasPicked);
            int? matchedDeckIdx = null;
            bool upgradedSince = false;
            if (picked != null)
            {
                var deckSpecs = new List<DeckCardSpec>(player.Deck.Cards.Count);
                for (int d = 0; d < player.Deck.Cards.Count; d++)
                {
                    CardModel dc = player.Deck.Cards[d];
                    deckSpecs.Add(new DeckCardSpec(d, dc.Id.Entry, dc.CurrentUpgradeLevel, dc.FloorAddedToDeck));
                }
                (matchedDeckIdx, upgradedSince) = LastCardChoiceLogic.MatchPickedDeckIndex(deckSpecs, picked, choiceFloor);
            }

            var candidates = new List<WhatIfCandidate>(slice.Count + 2);
            if (picked != null)
            {
                CardModel? pickedModel = TryModelFromSerializable(ps.CardChoices[picked.OptionIndex]);
                candidates.Add(new WhatIfCandidate(
                    $"Current Deck (+{picked.Title} F{choiceFloor})",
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

                    var muts = new List<HypotheticalMutation>(2);
                    if (matchedDeckIdx.HasValue)
                        muts.Add(new HypotheticalMutation(HypotheticalMutationKind.RemoveDeckCard, picked.Title, DeckCardIndex: matchedDeckIdx.Value));
                    muts.Add(new HypotheticalMutation(HypotheticalMutationKind.AddCard, altModel.Title, Card: altModel, Upgraded: altModel.IsUpgraded));

                    string note = matchedDeckIdx.HasValue
                        ? (upgradedSince ? $"drop upgraded {picked.Title}" : $"drop {picked.Title}")
                        : $"{picked.Title} no longer in deck";
                    candidates.Add(new WhatIfCandidate(
                        $"Instead: +{altModel.Title}",
                        muts,
                        note,
                        altModel));
                }

                if (matchedDeckIdx.HasValue)
                {
                    candidates.Add(new WhatIfCandidate(
                        $"Instead: Skip (drop {picked.Title})",
                        new[] { new HypotheticalMutation(HypotheticalMutationKind.RemoveDeckCard, picked.Title, DeckCardIndex: matchedDeckIdx.Value) },
                        upgradedSince ? $"drop upgraded {picked.Title}" : "Skipped reward"));
                }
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
                        $"Instead: +{altModel.Title}",
                        new[] { new HypotheticalMutation(HypotheticalMutationKind.AddCard, altModel.Title, Card: altModel, Upgraded: altModel.IsUpgraded) },
                        "What if taken",
                        altModel));
                }
            }

            if (candidates.Count <= 1)
                return null;

            string offeredTitles = string.Join(", ", slice.Select(o => o.Title));
            string actionSummary = picked != null ? $"picked {picked.Title}" : "skipped all";
            return new LastCardChoiceContext(
                choiceFloor,
                $"Floor {choiceFloor} Card Choice ({actionSummary}; offered: {offeredTitles})",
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

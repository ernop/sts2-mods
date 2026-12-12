using System;
using System.Linq;
using TrainMode.Core;

internal static class TrainChoicesRegression
{
    internal static void RunAll(Action<bool, string> expect)
    {
        var pick = new CardChoiceOptionSpec("FEAR", "Fear", 0, true, 0);
        var other = new CardChoiceOptionSpec("SOW", "Sow", 0, false, 1);
        var extra = new CardChoiceOptionSpec("POKE", "Poke", 0, false, 2);
        var old = new DeckCardSpec(3, pick.CardId, 0, 2);
        var current = new DeckCardSpec(7, pick.CardId, 1, 14);
        expect(LastCardChoiceLogic.MatchPickedDeckIndex(new[] { old }, pick, 14).MatchedDeckIndex == null,
            "A removed reward never drops an older duplicate");
        expect(LastCardChoiceLogic.MatchPickedDeckIndex(new[] { old with { FloorAddedToDeck = null } }, pick, 14).MatchedDeckIndex == null,
            "A missing acquisition floor cannot prove card identity");
        expect(LastCardChoiceLogic.MatchPickedDeckIndex(new[] { old, current }, pick, 14) == (7, true),
            "A later upgrade keeps the unique matching pick");
        expect(LastCardChoiceLogic.MatchPickedDeckIndex(new[] { current, old with { FloorAddedToDeck = 14 } }, pick, 14).MatchedDeckIndex == null,
            "A same-floor duplicate remains ambiguous even if only one copy was upgraded");
        var single = new ObservedReward(0, new[] { ("FEAR", 0), ("SOW", 0), ("POKE", 0) });
        expect(LastCardChoiceLogic.ExtractLastRewardSlice(new[] { pick, other, extra }).Count == 0,
            "An unwitnessed triple could be a two-card reward followed by a one-card reward");
        expect(LastCardChoiceLogic.ExtractLastRewardSlice(new[] { pick, other with { WasPicked = true }, extra }, single).Count == 0,
            "Two picks cannot be treated as one replacement decision");
        var repeated = new ObservedReward(0, new[] { ("FEAR", 0), ("SOW", 0), ("POKE", 0), ("SOW", 0) });
        expect(LastCardChoiceLogic.ExtractLastRewardSlice(new[] { pick, other, extra, other with { OptionIndex = 3 } }, repeated).Count == 0,
            "Duplicate IDs do not prove a single offer");
        var offer = new ObservedReward(3, new[] { ("SOW", 0), ("POKE", 0), ("HANG", 0), ("FEAR", 0) });
        var multi = new[] { pick, other, extra, pick with { OptionIndex = 3 }, other with { OptionIndex = 4 },
            extra with { OptionIndex = 5 }, other with { CardId = "HANG", OptionIndex = 6 } };
        var lastOffer = LastCardChoiceLogic.ExtractLastRewardSlice(multi, offer);
        expect(lastOffer.Count == 4 && lastOffer[0].OptionIndex == 3,
            "A witnessed four-card reward on a multi-reward floor keeps the original indexes and chosen-first order");
        expect(LastCardChoiceLogic.ExtractLastRewardSlice(multi, offer with { HistoryStart = 2 }).Count == 0,
            "Changed reward boundary blocks a stale choice");
        expect(LastCardChoiceLogic.ExtractLastRewardSlice(multi, offer with
            { Options = new[] { ("SOW", 1), ("POKE", 0), ("HANG", 0), ("FEAR", 0) } }).Count == 0,
            "A stale visible offer cannot authorize swapping a different upgrade");

        var membership = new ShopCartItemSpec("m", "Relic", "Membership Card", 100, false, NextPriceFactor: 0.5m);
        var card = new ShopCartItemSpec("c", "Card", "Fear", 51, false);
        var belt = new ShopCartItemSpec("b", "Relic", "Potion Belt", 80, false, ExtraPotionSlots: 2);
        var potion = new ShopCartItemSpec("p", "Potion", "Attack Potion", 40, true);
        var first = ShopPackageLogic.EvaluateCart(125, 0, 3, new[] { membership, card }, null, 0);
        var last = ShopPackageLogic.EvaluateCart(125, 0, 3, new[] { card, membership }, null, 0);
        expect(first.LegalOrder && first.TotalCost == 125 && first.Purchases[1].Cost == 25 &&
               !last.LegalOrder && last.TotalCost == 151 && first.PackageKey != last.PackageKey,
            "Membership Card changes only later prices, including rounding down odd costs");
        var before = ShopPackageLogic.EvaluateCart(180, 0, 3, new[] { membership, card }, "Strike", 75, removalIndex: 0);
        var after = ShopPackageLogic.EvaluateCart(180, 0, 3, new[] { membership, card }, "Strike", 75, removalIndex: 1);
        expect(!before.LegalOrder && before.TotalCost == 200 && after.LegalOrder && after.TotalCost == 162 &&
               after.Purchases.Select(p => p.Kind).SequenceEqual(new[] { "Relic", "Remove", "Card" }),
            "Removal retains its position and quoted price");
        var full = ShopPackageLogic.EvaluateCart(130, 3, 3, new[] { potion, belt }, null, 0);
        var expanded = ShopPackageLogic.EvaluateCart(130, 3, 3, new[] { belt, potion }, null, 0);
        expect(!full.LegalOrder && expanded.LegalOrder && expanded.PotionSlots == 5,
            "Potion Belt cannot retroactively legalize a purchase with full slots");
        expect(!ShopPackageLogic.CanAppend(expanded, 3, potion),
            "A free potion slot does not waive the gold requirement");
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using TrainMode.Core;

internal static class TrainModeTests
{
    private static readonly HashSet<string> EmptyTags = new(StringComparer.Ordinal);

    private static EncounterSpec Enc(string id, bool isWeak = false, params string[] tags) =>
        new(id, id, new HashSet<string>(tags, StringComparer.Ordinal), isWeak);

    public static void RunAll(Action<bool, string> expect)
    {
        Console.WriteLine("=== TrainMode pure math & alt-seed tests ===");

        // 1. Elite grab-bag exact progression: C -> 50% {A,B} -> B -> 100% A -> refill minus A -> 50% {B,C}
        var elitePool = new[] { Enc("A"), Enc("B"), Enc("C") };

        var e0 = PublicDistributionMath.ComputeGrabBagNextDistribution(elitePool, Array.Empty<string>(), null, null);
        expect(e0.Count == 3 && e0.All(x => Math.Abs(x.Probability - 1.0 / 3.0) < 1e-6),
            "0 prior elites -> 1/3 each");

        var e1 = PublicDistributionMath.ComputeGrabBagNextDistribution(elitePool, new[] { "C" }, "C", EmptyTags);
        expect(e1.Count == 2 && e1.All(x => Math.Abs(x.Probability - 0.5) < 1e-6 && x.Id != "C"),
            "1 prior elite (C) -> 50/50 {A, B}");

        var e2 = PublicDistributionMath.ComputeGrabBagNextDistribution(elitePool, new[] { "C", "B" }, "B", EmptyTags);
        expect(e2.Count == 1 && e2[0].Id == "A" && Math.Abs(e2[0].Probability - 1.0) < 1e-6,
            "2 prior elites (C, B) -> 100% A");

        var e3 = PublicDistributionMath.ComputeGrabBagNextDistribution(elitePool, new[] { "C", "B", "A" }, "A", EmptyTags);
        expect(e3.Count == 3, "3 prior elites -> bag refills");
        var e3Active = e3.Where(x => x.Probability > 0.0).ToList();
        var e3Blocked = e3.Where(x => x.ExcludedByLastTag).ToList();
        expect(e3Active.Count == 2 && e3Active.All(x => Math.Abs(x.Probability - 0.5) < 1e-6 && x.Id != "A"),
            "after full cycle C->B->A, A is blocked from immediate repeat -> 50/50 {B, C}");
        expect(e3Blocked.Count == 1 && e3Blocked[0].Id == "A", "A marked ExcludedByLastTag after refill");

        // 2. Weak -> Regular cross-pool tag exclusion (SlimesWeak blocks SlimesNormal)
        var regularPool = new[]
        {
            Enc("SLIMES_NORMAL", false, "Slimes"),
            Enc("FOGMOG_NORMAL", false),
            Enc("MAWLER_NORMAL", false),
        };
        var slimeTags = new HashSet<string>(StringComparer.Ordinal) { "Slimes" };
        var rAfterSlimes = PublicDistributionMath.ComputeGrabBagNextDistribution(
            regularPool, Array.Empty<string>(), "SLIMES_WEAK", slimeTags);
        var slimesEntry = rAfterSlimes.Single(x => x.Id == "SLIMES_NORMAL");
        expect(slimesEntry.ExcludedByLastTag && slimesEntry.Probability == 0.0,
            "SlimesWeak excludes SlimesNormal via shared Slimes tag");
        expect(rAfterSlimes.Where(x => !x.ExcludedByLastTag).All(x => Math.Abs(x.Probability - 0.5) < 1e-6),
            "remaining 2 regular encounters get 50% each");

        // Fallback when every remaining bag item shares a tag: vanilla AddWithoutRepeatingTags picks uniformly from remaining bag.
        var allSameTagPool = new[] { Enc("X1", false, "T"), Enc("X2", false, "T") };
        var tTags = new HashSet<string>(StringComparer.Ordinal) { "T" };
        var fallbackDist = PublicDistributionMath.ComputeGrabBagNextDistribution(allSameTagPool, Array.Empty<string>(), "X0", tTags);
        expect(fallbackDist.Count == 2 && fallbackDist.All(x => Math.Abs(x.Probability - 0.5) < 1e-6),
            "if all remaining entries share tag, fallback distributes uniformly");

        // 3. UnknownMapPointOdds with Shop blacklist and Dowsing hook restriction
        var noBlacklist = new HashSet<string>(StringComparer.Ordinal);
        var baseUnknown = PublicDistributionMath.ComputeUnknownRoomTypeOdds(0.10f, -1f, 0.02f, 0.03f, noBlacklist, false, 0);
        expect(Math.Abs(baseUnknown.Monster - 0.10) < 1e-6 &&
               Math.Abs(baseUnknown.Elite - 0.0) < 1e-6 &&
               Math.Abs(baseUnknown.Treasure - 0.02) < 1e-6 &&
               Math.Abs(baseUnknown.Shop - 0.03) < 1e-6 &&
               Math.Abs(baseUnknown.Event - 0.85) < 1e-6,
            "base unknown room odds: 10% Monster, 0% Elite, 2% Treasure, 3% Shop, 85% Event");

        var shopBlacklist = new HashSet<string>(StringComparer.Ordinal) { "Shop" };
        var afterShop = PublicDistributionMath.ComputeUnknownRoomTypeOdds(0.10f, -1f, 0.02f, 0.06f, shopBlacklist, false, 3);
        expect(afterShop.Shop == 0.0 && Math.Abs(afterShop.Event - 0.88) < 1e-6,
            "Shop blacklist zeros Shop (6%) and Event absorbs remainder (88%)");

        var dowsingAllowed = new HashSet<string>(StringComparer.Ordinal) { "Event", "Shop", "Treasure" };
        var dowsingUnknown = PublicDistributionMath.ComputeUnknownRoomTypeOdds(0.20f, -1f, 0.02f, 0.03f, noBlacklist, false, 4, dowsingAllowed);
        expect(dowsingUnknown.Monster == 0.0 && dowsingUnknown.Elite == 0.0 && Math.Abs(dowsingUnknown.Event - 0.95) < 1e-6,
            "Dowsing hook removes Monster & Elite -> Event absorbs Monster %");

        // 4. Multi-hop Monte Carlo simulation sanity check (Monster node 2 hops out via an Unknown node)
        var weakPool = new[] { Enc("W1", true), Enc("W2", true), Enc("W3", true) };
        var paths = new[] { new[] { new MapPathStep { NodeKey = "2,2", MapPointType = "Unknown" } } };
        var target = new MapPathStep { NodeKey = "3,2", MapPointType = "Monster" };
        var sim = PublicDistributionMath.SimulateMultiHopDistribution(
            paths, target, false, weakPool, regularPool, 3, elitePool,
            new[] { "W1", "W2" }, Array.Empty<string>(), "W2", EmptyTags, null, null,
            null, 0.10f, -1f, 0.02f, 0.03f, false, 0, null, trials: 1000, seed: 12345UL);
        double simSum = sim.ExpectedMonsterDistribution.Sum(x => x.Probability);
        expect(Math.Abs(simSum - 1.0) < 1e-4, $"multi-hop monster distribution sums to 1.0 (got {simSum:F4})");
        expect(sim.ExpectedMonsterDistribution.Any(x => x.Id == "W3" && x.Probability > 0.8),
            "at 2/3 weak fights before an Unknown node (90% non-fight), W3 dominates (~90%)");

        // 5. AltSeedSession uniqueness & real-seed exclusion
        const string realSeed = "C7W41TXFEA3Z";
        var session = new AltSeedSession(realSeed);
        var seen = new HashSet<string>(StringComparer.Ordinal) { realSeed };
        for (int i = 0; i < 1000; i++)
        {
            string s = session.NextFreshSeed();
            expect(s.Length == AltSeedSession.DefaultSeedLength, "alt seed length 12");
            expect(s.All(ch => AltSeedSession.SeedAlphabet.Contains(ch)), "alt seed uses valid STS2 alphabet");
            expect(seen.Add(s), $"alt seed {s} is distinct from real seed and prior alt seeds");
        }

        // 6. FormatPercent formatting (guards against C# ":0.1" literal-"1" bug, e.g. 251%)
        expect(PublicDistributionMath.FormatPercent(0.25) == "25%",
            $"FormatPercent(0.25) expected 25%, got {PublicDistributionMath.FormatPercent(0.25)}");
        expect(PublicDistributionMath.FormatPercent(1.0 / 3.0) == "33.3%",
            $"FormatPercent(1/3) expected 33.3%, got {PublicDistributionMath.FormatPercent(1.0 / 3.0)}");
        expect(PublicDistributionMath.FormatPercent(0.0) == "0%",
            $"FormatPercent(0) expected 0%, got {PublicDistributionMath.FormatPercent(0.0)}");
        expect(PublicDistributionMath.FormatPercent(1.0) == "100%",
            $"FormatPercent(1) expected 100%, got {PublicDistributionMath.FormatPercent(1.0)}");
        expect(PublicDistributionMath.FormatPercent(1.0 / 6.0) == "16.7%",
            $"FormatPercent(1/6) expected 16.7%, got {PublicDistributionMath.FormatPercent(1.0 / 6.0)}");

        // 7. SandboxBannerFormatter compact contextual strings (never leaks raw seed hash)
        string stText = SandboxBannerFormatter.Format(
            isWhatIf: false, targetName: "Jaw Worm", targetContextTag: null,
            candidateLabel: "Current State", hasMutations: false, overrideStartHp: null, originFloor: 2);
        expect(stText == "Training: alt seed", $"Staging banner expected 'Training: alt seed', got '{stText}'");

        string wfCardBoss = SandboxBannerFormatter.Format(
            isWhatIf: true, targetName: "The Guardian", targetContextTag: "Boss",
            candidateLabel: "+Pommel Strike", hasMutations: true, overrideStartHp: null, originFloor: 6);
        expect(wfCardBoss == "Sim vs The Guardian (Boss) · if +Pommel Strike (F6)",
            $"What-If Boss banner unexpected: '{wfCardBoss}'");

        string wfBase = SandboxBannerFormatter.Format(
            isWhatIf: true, targetName: "Lagavulin", targetContextTag: null,
            candidateLabel: "Skip (Current Deck)", hasMutations: false, overrideStartHp: null, originFloor: 8);
        expect(wfBase == "Sim vs Lagavulin · current deck (F8)",
            $"What-If baseline banner unexpected: '{wfBase}'");

        string wfHp = SandboxBannerFormatter.Format(
            isWhatIf: true, targetName: "Gremlin Nob", targetContextTag: null,
            candidateLabel: "Current State", hasMutations: false, overrideStartHp: 35, originFloor: 5);
        expect(wfHp == "Sim vs Gremlin Nob · at 35 HP (F5)",
            $"What-If custom HP banner unexpected: '{wfHp}'");

        // 8. OutcomeRangeStats (odd & even counts) & TrialTableLogic sort/formatters
        SandboxRunSummary MkTrial(
            string seed,
            string cand,
            SandboxOutcome outcome,
            int startHp,
            int endHp,
            int turns,
            string[]? potUsed = null,
            string[]? potGained = null,
            int goldDelta = 0,
            string[]? deckChanges = null) => new(
                seed, cand, "Jaw Worm", outcome, turns,
                startHp, 80, endHp, endHp, 80, goldDelta,
                potUsed ?? Array.Empty<string>(),
                potGained ?? Array.Empty<string>(),
                deckChanges ?? Array.Empty<string>(),
                Array.Empty<string>(),
                outcome == SandboxOutcome.Victory ? "" : "Jaw Worm (12/42)");

        var histSession = new AltSeedSession("REALSEED1234");
        var t1 = MkTrial("ALT111", "Baseline", SandboxOutcome.Victory, 60, 48, 4, potUsed: new[] { "FIRE_POTION" }); // -12 HP
        var t2 = MkTrial("ALT222", "+Anger", SandboxOutcome.Victory, 60, 60, 3); // 0 HP
        var t3 = MkTrial("ALT333", "+Anger", SandboxOutcome.Victory, 60, 64, 5, goldDelta: 15); // +4 HP
        histSession.RecordSummary(t1);
        histSession.RecordSummary(t2);
        histSession.RecordSummary(t3);

        OutcomeRangeStats oddStats = histSession.GetOutcomeRangeStats();
        expect(oddStats.Trials == 3 && oddStats.Wins == 3 && oddStats.Defeats == 0, "odd stats win/loss counts");
        expect(oddStats.MinHpLost == 0 && Math.Abs(oddStats.MedianHpLost - 0.0) < 1e-6 && oddStats.MaxHpLost == 12,
            $"odd HP lost range expected 0/0/12, got {oddStats.MinHpLost}/{oddStats.MedianHpLost}/{oddStats.MaxHpLost}");
        expect(oddStats.BestNetHpDelta == 4 && oddStats.WorstNetHpDelta == -12 && Math.Abs(oddStats.MedianNetHpDelta - 0.0) < 1e-6,
            "odd net HP range expected -12..+4 med 0");
        expect(oddStats.MinTurns == 3 && oddStats.MaxTurns == 5 && oddStats.TotalPotionsUsed == 1 && oddStats.TrialsUsingPotions == 1,
            "odd turns/potions stats");

        var t4 = MkTrial("ALT444", "Baseline", SandboxOutcome.Defeat, 60, 0, 7, potUsed: new[] { "BLOCK_POTION", "STRENGTH_POTION" }); // -60 HP
        histSession.RecordSummary(t4);
        OutcomeRangeStats evenStats = histSession.GetOutcomeRangeStats();
        expect(evenStats.Trials == 4 && evenStats.Defeats == 1 && evenStats.MinHpLost == 0 && evenStats.MaxHpLost == 60,
            "even stats with defeat");
        expect(Math.Abs(evenStats.MedianHpLost - 6.0) < 1e-6, $"even median HP lost expected 6, got {evenStats.MedianHpLost}");
        expect(evenStats.TotalPotionsUsed == 3 && evenStats.TrialsUsingPotions == 2, "even potion totals");

        List<IndexedTrial> defSort = TrialTableLogic.Sort(histSession.History, TrialSortColumn.TrialNumber, descending: true);
        expect(defSort.Select(x => x.TrialNumber).SequenceEqual(new[] { 4, 3, 2, 1 }), "default sort newest-first 4,3,2,1");
        List<IndexedTrial> hpDesc = TrialTableLogic.Sort(histSession.History, TrialSortColumn.HpLost, descending: true);
        expect(hpDesc.Select(x => x.TrialNumber).SequenceEqual(new[] { 4, 1, 2, 3 }), "HpLost desc puts -60 then -12 then 0 then +4");
        List<IndexedTrial> resAsc = TrialTableLogic.Sort(histSession.History, TrialSortColumn.Result, descending: false);
        expect(resAsc[^1].TrialNumber == 4, "Result asc puts Victory before Defeat");

        expect(TrialTableLogic.FormatPotionDelta(t2) == "—", "no potion delta -> em dash");
        expect(TrialTableLogic.FormatPotionDelta(t1) == "-1 Fire", $"1 potion used expected '-1 Fire', got '{TrialTableLogic.FormatPotionDelta(t1)}'");
        expect(TrialTableLogic.FormatPotionDelta(t4) == "-2 pot", "2 potions used -> '-2 pot'");
        expect(TrialTableLogic.FormatOtherChanges(t3).Contains("+15g", StringComparison.Ordinal), "gold delta in Changes");
        expect(TrialTableLogic.FormatOtherChanges(t2) == "—", "no extra changes -> em dash");

        Console.WriteLine("  grab-bag pools, unknown odds, multi-hop Monte Carlo, alt-seed uniqueness, percent, banner & trial table: ok");
    }
}

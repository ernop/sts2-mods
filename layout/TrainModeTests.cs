using System;
using System.Collections.Generic;
using System.IO;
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

        TrainMapRegression.RunAll(expect);
        TrainChoicesRegression.RunAll(expect);
        TrainComparisonRegression.RunAll(expect);
        TrainGuidesRegression.RunAll(expect);
        TrainSpecialFightsRegression.RunAll(expect);
        TrainStatsModeRegression.RunAll(expect);
        TrainSimulatorRegression.RunAll(expect);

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
            paths, target,
            new PublicEncounterPool(regularPool, new[] { "W1", "W2" }, Array.Empty<string>(), weakPool, 3),
            new PublicEncounterPool(elitePool, Array.Empty<string>(), Array.Empty<string>()),
            new PublicRoomState(0.10f, -1f, 0.02f, 0.03f, false, 0, false),
            new UnknownRollRules(-1f, 0.10f, -1f, 0.02f, 0.03f,
                (_, _) => new HashSet<string> { "Event", "Monster", "Elite", "Treasure", "Shop" }),
            trials: 1000, seed: 12345UL);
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
        expect(evenStats.Trials == 4 && evenStats.Defeats == 1 && evenStats.MinHpLost == 0 && evenStats.MaxHpLost == 12,
            "defeat counts separately from winning HP losses");
        expect(Math.Abs(evenStats.MedianHpLost - 0.0) < 1e-6, $"winning median HP lost expected 0, got {evenStats.MedianHpLost}");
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

        // Cross-run StateSnapshotHasher invariance & sensitivity
        var modsA = new List<ModStamp>
        {
            new("trainmode", "0.1.0", AffectsGameplay: false),
            new("balmod", "1.2.0", AffectsGameplay: true),
        };
        var modsB = new List<ModStamp>
        {
            new("flatmap", "0.9.0", AffectsGameplay: false), // non-gameplay mod ignored
            new("balmod", "1.2.0", AffectsGameplay: true),
        };
        string gpHashA = StateSnapshotHasher.ComputeGameplayModsHash(modsA);
        string gpHashB = StateSnapshotHasher.ComputeGameplayModsHash(modsB);
        expect(gpHashA == gpHashB, "ComputeGameplayModsHash ignores non-gameplay mods");

        var gvBase = new GameVersionStamp("v0.114.0", "abc123", "2026-12-01T00:00:00Z", "main", 424242, modsA.Where(m => m.AffectsGameplay).ToList(), gpHashA);
        var gvDiffNonGp = new GameVersionStamp("v0.114.0", "abc123", "2026-12-01T00:00:00Z", "main", 424242, modsB.Where(m => m.AffectsGameplay).ToList(), gpHashB);

        var cStrike1 = new CardStamp("STRIKE_IRONCLAD", 0, null, 0, new List<string>(), 0);
        var cDefend1 = new CardStamp("DEFEND_IRONCLAD", 0, null, 0, new List<string>(), 1);
        var cBash = new CardStamp("BASH", 0, null, 0, new List<string> { "b=1", "a=2" }, 2);
        var relicBag = new RelicStamp("BURNING_BLOOD", new List<string> { "k=1" }, 0);
        var relicVajra = new RelicStamp("VAJRA", new List<string>(), 3);

        StateSnapshot snap1 = StateSnapshotHasher.CreateWithHashes(
            gvBase, "IRONCLAD", 20, "Standard", new[] { "MOD_A", "MOD_B" },
            60, 80, 3, 0, 3,
            new[] { cStrike1, cDefend1, cBash },
            new[] { relicBag, relicVajra },
            new[] { new PotionStamp("FIRE_POTION", 0), new PotionStamp("BLOCK_POTION", 2) },
            firstSeenUtc: "2026-12-01T01:00:00Z");

        // Permute deck order, FloorAddedToDeck, potion slot index, modifier order, props order, timestamp, non-gameplay mod
        StateSnapshot snapInvariant = StateSnapshotHasher.CreateWithHashes(
            gvDiffNonGp, "IRONCLAD", 20, "Standard", new[] { "MOD_B", "MOD_A" },
            60, 80, 3, 0, 3,
            new[]
            {
                cBash with { FloorAddedToDeck = 99, Props = new List<string> { "a=2", "b=1" } },
                cDefend1 with { FloorAddedToDeck = 12 },
                cStrike1 with { FloorAddedToDeck = 7 },
            },
            new[] { relicBag with { FloorAddedToDeck = 1 }, relicVajra with { FloorAddedToDeck = 9 } },
            new[] { new PotionStamp("BLOCK_POTION", 1), new PotionStamp("FIRE_POTION", 0) },
            firstSeenUtc: "2026-12-08T12:00:00Z");

        expect(snap1.CombatStateHash == snapInvariant.CombatStateHash,
            "CombatStateHash invariant to pickup order, floors, potion slots, props order, timestamp, and non-gameplay mods");

        // Sensitivity checks
        StateSnapshot snapHp55 = StateSnapshotHasher.PreviewMutatedState(snap1, overrideHp: 55);
        StateSnapshot snapHp54 = StateSnapshotHasher.PreviewMutatedState(snap1, overrideHp: 54);
        StateSnapshot snapUpgraded = StateSnapshotHasher.PreviewMutatedState(snap1, deckOps: new[] { (0, false) });
        StateSnapshot snapRemoved = StateSnapshotHasher.PreviewMutatedState(snap1, deckOps: new[] { (0, true) });
        StateSnapshot snapEnchanted = StateSnapshotHasher.CreateWithHashes(
            gvBase, "IRONCLAD", 20, "Standard", new[] { "MOD_A", "MOD_B" },
            60, 80, 3, 0, 3,
            new[] { cStrike1 with { EnchantmentId = "SHARP", EnchantmentAmount = 2 }, cDefend1, cBash },
            new[] { relicBag, relicVajra },
            new[] { new PotionStamp("FIRE_POTION", 0), new PotionStamp("BLOCK_POTION", 2) });
        StateSnapshot snapRelicReordered = StateSnapshotHasher.CreateWithHashes(
            gvBase, "IRONCLAD", 20, "Standard", new[] { "MOD_A", "MOD_B" },
            60, 80, 3, 0, 3,
            new[] { cStrike1, cDefend1, cBash },
            new[] { relicVajra, relicBag },
            new[] { new PotionStamp("FIRE_POTION", 0), new PotionStamp("BLOCK_POTION", 2) });
        StateSnapshot snapRelicProp = StateSnapshotHasher.CreateWithHashes(
            gvBase, "IRONCLAD", 20, "Standard", new[] { "MOD_A", "MOD_B" },
            60, 80, 3, 0, 3,
            new[] { cStrike1, cDefend1, cBash },
            new[] { relicBag with { Props = new List<string> { "k=2" } }, relicVajra },
            new[] { new PotionStamp("FIRE_POTION", 0), new PotionStamp("BLOCK_POTION", 2) });
        var gvDiffBuild = gvBase with { MainAssemblyHash = 999999 };
        var gvDiffGpMod = gvBase with { GameplayModsHash = "deadbeef00000001" };
        StateSnapshot snapBuildDiff = StateSnapshotHasher.CreateWithHashes(
            gvDiffBuild, "IRONCLAD", 20, "Standard", new[] { "MOD_A", "MOD_B" },
            60, 80, 3, 0, 3,
            new[] { cStrike1, cDefend1, cBash },
            new[] { relicBag, relicVajra },
            new[] { new PotionStamp("FIRE_POTION", 0), new PotionStamp("BLOCK_POTION", 2) });
        StateSnapshot snapGpModDiff = StateSnapshotHasher.CreateWithHashes(
            gvDiffGpMod, "IRONCLAD", 20, "Standard", new[] { "MOD_A", "MOD_B" },
            60, 80, 3, 0, 3,
            new[] { cStrike1, cDefend1, cBash },
            new[] { relicBag, relicVajra },
            new[] { new PotionStamp("FIRE_POTION", 0), new PotionStamp("BLOCK_POTION", 2) });
        StateSnapshot snapPotionDiff = StateSnapshotHasher.CreateWithHashes(
            gvBase, "IRONCLAD", 20, "Standard", new[] { "MOD_A", "MOD_B" },
            60, 80, 3, 0, 3,
            new[] { cStrike1, cDefend1, cBash },
            new[] { relicBag, relicVajra },
            new[] { new PotionStamp("FIRE_POTION", 0) });

        expect(snap1.CombatStateHash != snapHp55.CombatStateHash, "HP delta changes CombatStateHash");
        expect(snap1.LoadoutHash == snapHp55.LoadoutHash, "HP delta preserves LoadoutHash");
        expect(snap1.LoadoutHash != snapPotionDiff.LoadoutHash, "Potion difference changes LoadoutHash");
        expect(snap1.DeckRelicHash == snapPotionDiff.DeckRelicHash && snap1.DeckRelicHash == snapHp55.DeckRelicHash,
            "DeckRelicHash ignores both HP and potions");
        expect(snap1.CombatStateHash != snapUpgraded.CombatStateHash, "Upgrade changes CombatStateHash");
        expect(snap1.CombatStateHash != snapRemoved.CombatStateHash, "Card removal changes CombatStateHash");
        expect(snap1.CombatStateHash != snapEnchanted.CombatStateHash, "Enchantment changes CombatStateHash");
        expect(snap1.CombatStateHash != snapRelicReordered.CombatStateHash, "Relic trigger order changes CombatStateHash");
        expect(snap1.CombatStateHash != snapRelicProp.CombatStateHash, "Relic counter prop changes CombatStateHash");
        expect(snap1.CombatStateHash != snapBuildDiff.CombatStateHash, "MainAssemblyHash changes CombatStateHash");
        expect(snap1.CombatStateHash != snapGpModDiff.CombatStateHash, "GameplayModsHash changes CombatStateHash");

        // Symmetric multiset diff
        expect(StateSnapshotHasher.ComputeDeckSymmetricDiff(snap1.Deck, snapInvariant.Deck) == 0,
            "Permuted identical deck has symmetric diff 0");
        expect(StateSnapshotHasher.ComputeDeckSymmetricDiff(snap1.Deck, snapUpgraded.Deck) == 2,
            "Upgrading 1 card changes 1 old + 1 new entry (symmetric diff = 2)");
        expect(StateSnapshotHasher.ComputeDeckSymmetricDiff(snap1.Deck, snapRemoved.Deck) == 1,
            "Removing 1 card has symmetric diff = 1");

        // StateTrialStore persistence, dedup, corrupt trailing line tolerance, exact vs ±5 HP boundary
        string tempStoreDir = Path.Combine(Path.GetTempPath(), $"trainmode_unit_store_{Guid.NewGuid():N}");
        try
        {
            static TrialRecord MakeTrial(
                string id, string ts, bool isReal, TrialSourceKind kind, StateSnapshot st,
                string encId, string encName, string candLabel, string seed, bool hasOutcome,
                int hpAfter, int turns) =>
                new(
                    StateSnapshotHasher.CurrentSchemaVersion,
                    id, ts, isReal, kind, st.StateId, st.StateId,
                    new List<string>(), "run_test", "REALSEED1", "OVERGROWTH", 0, 5, 5, 100,
                    "Combat", encId, encName, candLabel, seed, hasOutcome,
                    hasOutcome ? SandboxOutcome.Victory : SandboxOutcome.Completed,
                    turns, st.CurrentHp, st.MaxHp, hpAfter, hpAfter, st.MaxHp, 15,
                    new List<string>(), new List<string>(), new List<string>(), new List<string>(), "");

            var store = new StateTrialStore(tempStoreDir);
            store.RecordState(snap1);
            store.RecordState(snapInvariant); // identical StateId -> deduplicated
            expect(store.StateCount == 1, $"Identical states deduplicate to 1, got {store.StateCount}");

            var trReal = MakeTrial("tr_real_1", "2026-12-08T01:00:00Z", true, TrialSourceKind.RealCombat,
                snap1, "JAW_WORM_WEAK", "Jaw Worm", "Real Play", "REALSEED1", true, 54, 4);
            var trSimExact = MakeTrial("tr_sim_1", "2026-12-08T02:00:00Z", false, TrialSourceKind.WhatIfSim,
                snap1, "JAW_WORM_WEAK", "Jaw Worm", "Skip", "ALTSEED1", true, 57, 3);
            var trSimNear5 = MakeTrial("tr_sim_hp55", "2026-12-08T03:00:00Z", false, TrialSourceKind.StagingPractice,
                snapHp55, "JAW_WORM_WEAK", "Jaw Worm", "Practice", "ALTSEED2", true, 49, 4);
            var trSimTooFar6 = MakeTrial("tr_sim_hp54", "2026-12-08T04:00:00Z", false, TrialSourceKind.StagingPractice,
                snapHp54, "JAW_WORM_WEAK", "Jaw Worm", "Practice", "ALTSEED3", true, 44, 5);
            var trRoomOnly = MakeTrial("tr_room_1", "2026-12-08T00:30:00Z", true, TrialSourceKind.RealRoomEntry,
                snap1, "JAW_WORM_WEAK", "Jaw Worm", "Real Play", "REALSEED1", false, 60, 0);
            var trOtherBoss = MakeTrial("tr_boss_1", "2026-12-08T05:00:00Z", false, TrialSourceKind.WhatIfSim,
                snap1, "THE_QUEEN_BOSS", "The Queen", "Skip", "ALTSEED4", true, 30, 8);

            store.RecordTrial(snap1, trReal);
            store.RecordTrial(snap1, trSimExact);
            store.RecordTrial(snapHp55, trSimNear5);
            store.RecordTrial(snapHp54, trSimTooFar6);
            store.RecordTrial(snap1, trRoomOnly);
            store.RecordTrial(snap1, trOtherBoss);

            // Duplicate TrialId ignored
            store.RecordTrial(snap1, trReal);
            expect(store.TrialCount == 6, $"Expected 6 unique trials recorded, got {store.TrialCount}");

            // Simulate crash-truncated trailing line before reloading from disk
            File.AppendAllText(Path.Combine(tempStoreDir, "trials.jsonl"), "{\"schemaVersion\":1,\"trialId\":\"trunc\n");
            var reloaded = new StateTrialStore(tempStoreDir);
            expect(reloaded.LoadedSkippedLines == 1, $"Expected 1 skipped corrupt line on reload, got {reloaded.LoadedSkippedLines}");
            expect(reloaded.TrialCount == 6 && reloaded.StateCount == 3,
                $"Reloaded counts expected 6 trials / 3 states, got {reloaded.TrialCount} / {reloaded.StateCount}");

            List<MatchedTrial> exactRes = reloaded.QueryMatchingTrials(snap1, "JAW_WORM_WEAK", StateMatchScope.ExactState);
            expect(exactRes.Count == 2, $"ExactState should match 2 combat trials (excluding RealRoomEntry & other boss), got {exactRes.Count}");
            expect(exactRes.Any(m => m.Trial.IsReal && m.Trial.TrialId == "tr_real_1") &&
                   exactRes.Any(m => !m.Trial.IsReal && m.Trial.TrialId == "tr_sim_1"),
                "ExactState preserves both Real and Sim provenance");

            List<MatchedTrial> nearRes = reloaded.QueryMatchingTrials(snap1, "JAW_WORM_WEAK", StateMatchScope.SameLoadoutWithinHp, maxHpDiff: 5);
            expect(nearRes.Count == 3, $"SameLoadoutWithinHp(+-5) should include hp=55 (-5 diff) and exclude hp=54 (-6 diff), got {nearRes.Count}");
            MatchedTrial? near5 = nearRes.FirstOrDefault(m => m.Trial.TrialId == "tr_sim_hp55");
            expect(near5 != null && near5.HpDiffFromQuery == -5, $"HpDiffFromQuery expected -5, got {near5?.HpDiffFromQuery}");

            // MergeWithMatches deduplicates overlapping TrialIds and appends cross-run matches
            SandboxRunSummary sessionReal = StateTrialStore.ToSandboxRunSummary(exactRes.First(m => m.Trial.TrialId == "tr_real_1"), isCurrentSession: true);
            List<SandboxRunSummary> nearSummaries = nearRes.Select(m => StateTrialStore.ToSandboxRunSummary(m)).ToList();
            List<SandboxRunSummary> merged = TrialTableLogic.MergeWithMatches(new[] { sessionReal }, nearSummaries);
            expect(merged.Count == 3, $"MergeWithMatches should dedup tr_real_1 -> 3 total, got {merged.Count}");
            expect(merged[0].TrialId == "tr_real_1" && !merged[0].IsCrossRun, "Current session entry stays non-cross-run during dedup");
            expect(TrialTableLogic.FormatSourceBadge(merged[0]) == "Real", "IsReal=true formats as 'Real'");
            expect(TrialTableLogic.FormatSourceBadge(merged[1]) == "Past practice", "Saved simulation is visibly distinguished from the current session");

            // GroupByTarget splits unrelated encounters cleanly
            List<MatchedTrial> bossRes = reloaded.QueryMatchingTrials(snap1, "THE_QUEEN_BOSS", StateMatchScope.ExactState);
            List<SandboxRunSummary> mixedTargets = merged.Concat(bossRes.Select(m => StateTrialStore.ToSandboxRunSummary(m))).ToList();
            var targetGroups = TrialTableLogic.GroupByTarget(mixedTargets);
            expect(targetGroups.Count == 2 &&
                   targetGroups[0].TargetKey == "JAW_WORM_WEAK" && targetGroups[0].Trials.Count == 3 &&
                   targetGroups[1].TargetKey == "THE_QUEEN_BOSS" && targetGroups[1].Trials.Count == 1,
                "GroupByTarget separates encounters into distinct target buckets");
        }
        finally
        {
            if (Directory.Exists(tempStoreDir))
                Directory.Delete(tempStoreDir, recursive: true);
        }

        // LastCardChoiceLogic: single reward, skip reward, Prayer Wheel slice, trailing skip, & deck match priority
        var ccSingle = new[]
        {
            new CardChoiceOptionSpec("ANGER", "Anger", 0, false, 0),
            new CardChoiceOptionSpec("POMMEL_STRIKE", "Pommel Strike", 0, true, 1),
            new CardChoiceOptionSpec("SHRUG_IT_OFF", "Shrug It Off", 0, false, 2),
        };
        var observedReward = new ObservedReward(0, ccSingle.Select(c => (c.CardId, c.UpgradeLevel)).ToArray());
        var sliceSingle = LastCardChoiceLogic.ExtractLastRewardSlice(ccSingle, observedReward);
        expect(sliceSingle.Count == 3 && sliceSingle[1].WasPicked, "Single picked reward preserves all 3 options");

        var ccSkipped = new[]
        {
            new CardChoiceOptionSpec("ANGER", "Anger", 0, false, 0),
            new CardChoiceOptionSpec("POMMEL_STRIKE", "Pommel Strike", 0, false, 1),
            new CardChoiceOptionSpec("SHRUG_IT_OFF", "Shrug It Off", 0, false, 2),
        };
        var sliceSkipped = LastCardChoiceLogic.ExtractLastRewardSlice(ccSkipped, observedReward);
        expect(sliceSkipped.Count == 3 && sliceSkipped.All(x => !x.WasPicked), "Skipped reward preserves all 3 options");

        var ccPrayerWheel = new[]
        {
            new CardChoiceOptionSpec("CLEAVE", "Cleave", 0, false, 0),
            new CardChoiceOptionSpec("BASH", "Bash", 0, true, 1),
            new CardChoiceOptionSpec("CLASH", "Clash", 0, false, 2),
            new CardChoiceOptionSpec("ANGER", "Anger", 0, false, 3),
            new CardChoiceOptionSpec("HEADBUTT", "Headbutt", 1, true, 4),
            new CardChoiceOptionSpec("IRON_WAVE", "Iron Wave", 0, false, 5),
        };
        var slicePw = LastCardChoiceLogic.ExtractLastRewardSlice(ccPrayerWheel);
        expect(slicePw.Count == 0, "Multiple rewards lack reliable offer boundaries");

        var ccTrailingSkip = ccSingle.Concat(new[]
        {
            new CardChoiceOptionSpec("BLUDGEON", "Bludgeon", 0, false, 3),
            new CardChoiceOptionSpec("FEED", "Feed", 0, false, 4),
            new CardChoiceOptionSpec("FIEND_FIRE", "Fiend Fire", 0, false, 5),
        }).ToList();
        var sliceTailSkip = LastCardChoiceLogic.ExtractLastRewardSlice(ccTrailingSkip);
        expect(sliceTailSkip.Count == 0, "Do not invent a trailing skipped offer from a flat history");

        var deckSpecs = new[]
        {
            new DeckCardSpec(0, "STRIKE_IRONCLAD", 0, null),
            new DeckCardSpec(1, "POMMEL_STRIKE", 0, 2),
            new DeckCardSpec(2, "POMMEL_STRIKE", 1, 5), // same card later upgraded
        };
        var exactMatch = LastCardChoiceLogic.MatchPickedDeckIndex(deckSpecs, new CardChoiceOptionSpec("POMMEL_STRIKE", "Pommel Strike", 0, true, 1), choiceFloor: 2);
        expect(exactMatch.MatchedDeckIndex == 1 && !exactMatch.UpgradedSince, "Exact floor+upgrade matches index 1");
        var upgradedLater = LastCardChoiceLogic.MatchPickedDeckIndex(deckSpecs, new CardChoiceOptionSpec("POMMEL_STRIKE", "Pommel Strike", 0, true, 1), choiceFloor: 5);
        expect(upgradedLater.MatchedDeckIndex == 2 && upgradedLater.UpgradedSince, "Floor match detects later upgrade on index 2");
        var missingMatch = LastCardChoiceLogic.MatchPickedDeckIndex(deckSpecs, new CardChoiceOptionSpec("OFFERING", "Offering", 0, true, 0), choiceFloor: 4);
        expect(missingMatch.MatchedDeckIndex == null, "Removed picked card returns null index");

        // PostCombatDebriefLogic
        var simBase1 = new SandboxRunSummary("S1", "Current State", "Jaw Worm", SandboxOutcome.Victory, 3, 50, 80, 48, 48, 80, 12, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), "", EncounterId: "JAW_WORM", EffectiveStateId: "current", StartGold: 100);
        var simBase2 = simBase1 with { AltSeed = "S2", EndHpFinal = 40, EndHpBeforePostCombatHeals = 40 }; // -10
        var simBase3 = simBase1 with { AltSeed = "S3", EndHpFinal = 30, EndHpBeforePostCombatHeals = 30 }; // -20
        var simBase4 = simBase1 with { AltSeed = "S4", Outcome = SandboxOutcome.Defeat, EndHpFinal = 0, EndHpBeforePostCombatHeals = 0 };
        var simAlt = simBase1 with { AltSeed = "S5", EffectiveStateId = "changed", CandidateLabel = "Instead: +Anger", EndHpFinal = 49, EndHpBeforePostCombatHeals = 49 };
        var simBossOther = simBase1 with { AltSeed = "S6", TargetName = "The Queen", EncounterId = "THE_QUEEN_BOSS" };

        var realWin = simBase1 with { AltSeed = "REAL", CandidateLabel = "Real Play", IsReal = true, EndHpFinal = 42, EndHpBeforePostCombatHeals = 42, TurnsTaken = 4, PotionsUsed = new[] { "FirePotion" } };
        DebriefMetrics winMetrics = PostCombatDebriefLogic.Build(realWin, new[] { simBase1, simBase2, simBase3, simBase4, simAlt, simBossOther }, "JAW_WORM");
        expect(winMetrics.MatchingSims.Count == 4, "Debrief filters matching encounter cleanly");
        expect(winMetrics.RealHeadline == "Live · Victory · 42 HP left (-8) · 4 turns · 1 potion",
            $"RealHeadline formatted cleanly: '{winMetrics.RealHeadline}'");
        expect(winMetrics.ComparisonHeadline == "3/4 practice wins · 1 death · average HP change on wins: -10.7 HP",
            $"Comparison uses arithmetic mean on comparable completed wins: '{winMetrics.ComparisonHeadline}'");
        expect(winMetrics.AllWithReal.Count == 5 && winMetrics.AllWithReal[^1].IsReal && winMetrics.AllWithReal[^1].CandidateLabel == "Real fight",
            "AllWithReal appends Real fight chronologically after pre-fight practice");

        DebriefMetrics defeatMetrics = PostCombatDebriefLogic.Build(
            realWin with { Outcome = SandboxOutcome.Defeat, EndHpFinal = 0, EndHpBeforePostCombatHeals = 0 },
            new[] { simBase1, simBase2, simBase3, simBase4 },
            "JAW_WORM");
        expect(defeatMetrics.ComparisonHeadline == winMetrics.ComparisonHeadline,
            "The live outcome does not change the practice sample");

        // Chronological numbering, source labels, merged Changes, and 1-decimal signed average formatting
        var tPre1 = simBase1 with { TrialId = "tr_1", RecordedAtUtc = "2026-12-20T15:29:00Z" };
        var tPre2 = simBase2 with { TrialId = "tr_2", RecordedAtUtc = "2026-12-20T15:33:00Z" };
        var tReal = realWin with { TrialId = "tr_3", RecordedAtUtc = "2026-12-20T15:36:00Z" };
        var tPost = simBase3 with { TrialId = "tr_4", SourceKind = TrialSourceKind.PostFightRefight, RecordedAtUtc = "2026-12-20T15:40:00Z" };
        var tSame = simBase3 with { TrialId = "tr_5", SourceKind = TrialSourceKind.PostFightSameSeed, IsSameSeedReplay = true, RecordedAtUtc = "2026-12-20T15:42:00Z" };
        List<IndexedTrial> chronoSorted = TrialTableLogic.Sort(new[] { tReal, tPost, tPre2, tPre1 }, TrialSortColumn.TrialNumber, descending: true);
        expect(chronoSorted.Select(x => (x.TrialNumber, x.Summary.TrialId ?? "")).SequenceEqual(
            new[] { (4, "tr_4"), (3, "tr_3"), (2, "tr_2"), (1, "tr_1") }),
            "Trial numbering follows chronological timestamps regardless of input order");
        expect(TrialTableLogic.FormatSourceBadge(tReal) == "Real" &&
               TrialTableLogic.FormatSourceBadge(tPre1) == "Practice" &&
               TrialTableLogic.FormatSourceBadge(tPost) == "Refight" &&
               TrialTableLogic.FormatSourceBadge(tSame) == "Same seed" &&
               TrialTableLogic.FormatSourceBadge(tPre1 with { IsCrossRun = true }) == "Past practice",
            "Source badges use plain human labels");
        expect(TrialTableLogic.FormatSignedOneDecimal(-1.5) == "-1.5" &&
               TrialTableLogic.FormatSignedOneDecimal(-0.02) == "0.0" &&
               TrialTableLogic.FormatSignedOneDecimal(2.0) == "+2.0",
            "FormatSignedOneDecimal formats signed 1-decimal averages without -0.0");
        var potionAndStolen = tReal with { CardsStolen = new[] { "Bash+" } };
        expect(TrialTableLogic.FormatAllChanges(potionAndStolen) == "-1 Fire · Stolen: Bash+ · +12g" &&
               TrialTableLogic.FormatAllChanges(simBase1 with { GoldDelta = 0 }) == "—",
            $"FormatAllChanges merges potions and other changes cleanly: '{TrialTableLogic.FormatAllChanges(potionAndStolen)}'");

        // ShopPackageLogic
        var itemCard = new ShopCartItemSpec("c0", "Card", "Battle Trance", 60, false);
        var itemRelicExpensive = new ShopCartItemSpec("r0", "Relic", "Bag of Preparation", 120, false);
        var itemPotion1 = new ShopCartItemSpec("p0", "Potion", "Fire Potion", 30, true);
        var itemPotion2 = new ShopCartItemSpec("p1", "Potion", "Block Potion", 10, true);
        expect(ShopPackageLogic.CanAddItem(100, 1, 2, Array.Empty<ShopCartItemSpec>(), 0, itemCard), "60g card affordable with 100g");
        expect(!ShopPackageLogic.CanAddItem(100, 1, 2, new[] { itemCard }, 0, itemRelicExpensive), "120g relic blocked with 40g left");
        expect(ShopPackageLogic.CanAddItem(100, 1, 2, new[] { itemCard }, 0, itemPotion1), "1st potion fits in 1/2 open slot");
        expect(!ShopPackageLogic.CanAddItem(100, 1, 2, new[] { itemCard, itemPotion1 }, 0, itemPotion2), "2nd potion blocked when slots full (2/2)");
        expect(!ShopPackageLogic.CanAddItem(100, 1, 2, new[] { itemCard }, 35, itemPotion1), "Removal cost (35g) reduces remaining gold below 30g");

        var evalEmpty = ShopPackageLogic.EvaluateCart(100, 0, 3, Array.Empty<ShopCartItemSpec>(), null, 75);
        expect(evalEmpty.CompactLabel == "Buy Nothing" && evalEmpty.TotalCost == 0 && evalEmpty.RemainingGold == 100 && evalEmpty.PackageKey == "BUY_NOTHING",
            "Empty cart evaluates cleanly");
        var evalMultiA = ShopPackageLogic.EvaluateCart(200, 0, 3, new[] { itemCard, itemPotion1, itemPotion2 }, "Strike", 50);
        var evalMultiAReordered = ShopPackageLogic.EvaluateCart(200, 0, 3, new[] { itemPotion2, itemCard, itemPotion1 }, "Strike", 50);
        var evalMultiB = ShopPackageLogic.EvaluateCart(200, 0, 3, new[] { itemCard, itemPotion1, itemPotion2 }, "Defend", 50);
        var evalMultiC = ShopPackageLogic.EvaluateCart(200, 0, 3, new[] { itemCard, itemPotion1 }, "Strike", 50);
        expect(evalMultiA.TotalCost == 150 && evalMultiA.RemainingGold == 50 && evalMultiA.SelectedPotions == 2 &&
               evalMultiA.CompactLabel.Contains("+Battle Trance", StringComparison.Ordinal) &&
               evalMultiA.CompactLabel.Contains("-Strike", StringComparison.Ordinal) &&
               evalMultiA.CompactLabel.EndsWith("(150g)", StringComparison.Ordinal),
            $"Multi-item shop evaluation keeps all items and cost: '{evalMultiA.CompactLabel}'");
        expect(evalMultiA.CompactLabel != evalMultiAReordered.CompactLabel && evalMultiA.PackageKey != evalMultiAReordered.PackageKey,
            "Purchase order distinguishes shop simulations");
        expect(evalMultiA.CompactLabel != evalMultiB.CompactLabel && evalMultiA.PackageKey != evalMultiB.PackageKey &&
               evalMultiA.CompactLabel != evalMultiC.CompactLabel,
            "Distinct 3+ item shop packages sharing first items never collide");

        // Shop restock relic (e.g. The Courier) appends zero-leak visible-stock note when gold remains
        var evalCourier = ShopPackageLogic.EvaluateCart(200, 0, 3, new[] { itemCard }, null, 50, hasShopRefillRelic: true);
        expect(evalCourier.FullDescription.Contains("visible stock only", StringComparison.Ordinal),
            $"Courier shop evaluation notes visible-stock limitation: '{evalCourier.FullDescription}'");

        // Candidate display map distinguishes shop packages with P1/P2/P3 badges and shared-item diff labels
        var pkgBase = MkTrial("ALT_P0", evalEmpty.CompactLabel, SandboxOutcome.Victory, 60, 48, 5) with { TrialId = "tr_p0", EncounterId = "ELITE_A", TargetName = "Elite A" };
        var pkg1 = MkTrial("ALT_P1", evalMultiA.CompactLabel, SandboxOutcome.Victory, 60, 56, 3) with { TrialId = "tr_p1", EncounterId = "ELITE_A", TargetName = "Elite A" };
        var pkg2 = MkTrial("ALT_P2", evalMultiB.CompactLabel, SandboxOutcome.Victory, 60, 54, 4) with { TrialId = "tr_p2", EncounterId = "ELITE_A", TargetName = "Elite A" };
        var pkg3 = MkTrial("ALT_P3", evalMultiC.CompactLabel, SandboxOutcome.Victory, 60, 52, 4) with { TrialId = "tr_p3", EncounterId = "ELITE_A", TargetName = "Elite A" };
        Dictionary<string, CandidateDisplayInfo> pkgMap = TrialTableLogic.BuildCandidateDisplayMap(new[] { pkgBase, pkg1, pkg2, pkg3 });
        expect(pkgMap[evalEmpty.CompactLabel].IsBaseline && pkgMap[evalEmpty.CompactLabel].BadgeTag == null,
            "Buy Nothing stays neutral baseline without P-badge");
        expect(pkgMap[evalMultiA.CompactLabel].BadgeTag == "P1" &&
               pkgMap[evalMultiB.CompactLabel].BadgeTag == "P2" &&
               pkgMap[evalMultiC.CompactLabel].BadgeTag == "P3",
            "Shop packages receive distinct sequential P1/P2/P3 badges");
        expect(pkgMap[evalMultiA.CompactLabel].PaletteIndex != pkgMap[evalMultiB.CompactLabel].PaletteIndex &&
               pkgMap[evalMultiB.CompactLabel].PaletteIndex != pkgMap[evalMultiC.CompactLabel].PaletteIndex,
            "Shop packages receive distinct palette indices");
        expect(pkgMap[evalMultiA.CompactLabel].ShortLabel.Contains("-Strike", StringComparison.Ordinal) &&
               pkgMap[evalMultiB.CompactLabel].ShortLabel.Contains("-Defend", StringComparison.Ordinal) &&
               pkgMap[evalMultiA.CompactLabel].ShortLabel != pkgMap[evalMultiB.CompactLabel].ShortLabel,
            $"Shared-prefix shop packages highlight distinguishing items ('{pkgMap[evalMultiA.CompactLabel].ShortLabel}' vs '{pkgMap[evalMultiB.CompactLabel].ShortLabel}')");

        // Latest-trial matching and tooltip marker
        expect(TrialTableLogic.IsSameTrial(pkg3, pkg3 with { TurnsTaken = 4 }) && !TrialTableLogic.IsSameTrial(pkg3, pkg2),
            "IsSameTrial matches by TrialId cleanly");
        expect(TrialTableLogic.GetTargetKey(pkg3) == "ELITE_A", "GetTargetKey returns EncounterId when present");
        expect(TrialTableLogic.BuildRowTooltip(4, pkg3, isLatest: true).StartsWith("[LATEST RUN] ", StringComparison.Ordinal),
            "Latest trial tooltip marks [LATEST RUN]");

        // Stolen card outcome + Cancelled trial exclusion, ranking, debrief, and store persistence
        var tClean = MkTrial("ALT_CLEAN", "Current State", SandboxOutcome.Victory, 60, 56, 3) with { TrialId = "tr_clean", StartGold = 0 };
        var tStolen = MkTrial("ALT_STOLEN", "Current State", SandboxOutcome.Victory, 60, 60, 4) with
        {
            TrialId = "tr_stolen",
            StartGold = 0,
            CardsStolen = new[] { "Bash+" },
        };
        var tCancelled = MkTrial("ALT_CANC", "Current State", SandboxOutcome.Cancelled, 60, 10, 8, potUsed: new[] { "FIRE_POTION" }) with
        {
            TrialId = "tr_canc",
            StartGold = 0,
            IsCancelled = true,
        };

        expect(TrialTableLogic.FormatOutcome(tClean) == "Victory", "Clean win formats as Victory");
        expect(TrialTableLogic.FormatOutcome(tStolen) == "Win (Stolen)", $"Stolen win formats as Win (Stolen), got '{TrialTableLogic.FormatOutcome(tStolen)}'");
        expect(TrialTableLogic.FormatOutcome(tCancelled) == "Cancelled", "Cancelled trial formats as Cancelled");
        expect(TrialTableLogic.FormatOtherChanges(tStolen).StartsWith("Stolen: Bash+", StringComparison.Ordinal),
            $"FormatOtherChanges leads with stolen card, got '{TrialTableLogic.FormatOtherChanges(tStolen)}'");
        expect(TrialTableLogic.BuildRowTooltip(2, tStolen).Contains("Cards Stolen: Bash+", StringComparison.Ordinal),
            "Row tooltip lists stolen cards");
        expect(TrialTableLogic.BuildRowTooltip(3, tCancelled).Contains("Status: Cancelled", StringComparison.Ordinal),
            "Row tooltip marks cancelled status");

        var mixedList = new[] { tCancelled, tStolen, tClean };
        OutcomeRangeStats mixedStats = AltSeedSession.ComputeOutcomeRangeStats(mixedList);
        expect(mixedStats.Trials == 2 && mixedStats.Wins == 2 && mixedStats.Cancelled == 1,
            $"Cancelled trial excluded from active stats (got {mixedStats.Trials} active, {mixedStats.Cancelled} cancelled)");
        expect(mixedStats.MaxHpLost == 4 && mixedStats.TotalPotionsUsed == 0,
            $"Cancelled trial's -50 HP and potion excluded (got maxLost={mixedStats.MaxHpLost}, pots={mixedStats.TotalPotionsUsed})");
        expect(mixedStats.TrialsWithStolenCards == 1 && mixedStats.TotalCardsStolen == 1,
            "Stolen card counts tracked in OutcomeRangeStats");

        List<IndexedTrial> rankSort = TrialTableLogic.Sort(mixedList, TrialSortColumn.Result, descending: false);
        expect(rankSort[0].Summary.AltSeed == "ALT_CLEAN" &&
               rankSort[1].Summary.AltSeed == "ALT_STOLEN" &&
               rankSort[2].Summary.AltSeed == "ALT_CANC",
            "Result sort ranks Clean Win < Win (Stolen) < Cancelled");

        // Toggle cancel/restore in AltSeedSession
        var cancelSession = new AltSeedSession("REALSEED9999");
        cancelSession.RecordSummary(tClean);
        cancelSession.RecordSummary(tStolen);
        expect(cancelSession.SetTrialCancelled(tStolen, true), "SetTrialCancelled marks session trial cancelled");
        expect(cancelSession.GetOutcomeRangeStats().Trials == 1 && cancelSession.GetOutcomeRangeStats().Cancelled == 1,
            "Session stats exclude retroactively cancelled trial");
        expect(cancelSession.SetTrialCancelled(tStolen, false), "SetTrialCancelled restores cancelled session trial");
        expect(cancelSession.GetOutcomeRangeStats().Trials == 2 && cancelSession.GetOutcomeRangeStats().TrialsWithStolenCards == 1,
            "Restored trial returns to session stats with stolen card intact");

        // PostCombatDebriefLogic excludes cancelled sims and handles stolen cards
        var realClean = tClean with { IsReal = true, EndHpFinal = 55, EndHpBeforePostCombatHeals = 55, EncounterId = "THIEVING_HOPPER_WEAK", TargetName = "Thieving Hopper", EffectiveStateId = "current" };
        var simClean = tClean with { EncounterId = "THIEVING_HOPPER_WEAK", TargetName = "Thieving Hopper", EffectiveStateId = "current" }; // -4 HP, clean
        var simStolen = tStolen with { EncounterId = "THIEVING_HOPPER_WEAK", TargetName = "Thieving Hopper", EffectiveStateId = "current" }; // 0 HP, stolen card
        var simCanc = tCancelled with { EncounterId = "THIEVING_HOPPER_WEAK", TargetName = "Thieving Hopper", EffectiveStateId = "current" };
        DebriefMetrics hopperDebrief = PostCombatDebriefLogic.Build(realClean, new[] { simClean, simStolen, simCanc }, "THIEVING_HOPPER_WEAK");
        expect(hopperDebrief.MatchingSims.Count == 2, "Debrief excludes cancelled sim");
        expect(hopperDebrief.ComparisonHeadline == "2/2 practice wins · average HP change: -2.0 HP",
            $"Debrief summary stays concise without stolen-card/potion prose: '{hopperDebrief.ComparisonHeadline}'");

        var realStolen = realClean with { EndHpFinal = 60, EndHpBeforePostCombatHeals = 60, CardsStolen = new[] { "Strike" } };
        DebriefMetrics realStolenDebrief = PostCombatDebriefLogic.Build(realStolen, new[] { simClean }, "THIEVING_HOPPER_WEAK");
        expect(realStolenDebrief.RealHeadline == "Live · Win (Stolen) · 60 HP left (0) · 3 turns · 0 potions",
            $"Real debrief headline notes Win (Stolen) cleanly: '{realStolenDebrief.RealHeadline}'");
        expect(realStolenDebrief.ComparisonHeadline ==
            "Practice · Victory · 56 HP left (-4) · 3 turns · 0 potions\nLive vs practice · 4 more HP left · Same turn count",
            $"A single rehearsal compares both outcomes: '{realStolenDebrief.ComparisonHeadline}'");

        // StateTrialStore persists CardsStolen and SetTrialCancelled updates across reload
        string tempCancelDir = Path.Combine(Path.GetTempPath(), $"trainmode_cancel_store_{Guid.NewGuid():N}");
        try
        {
            var cStore = new StateTrialStore(tempCancelDir);
            var recStolen = new TrialRecord(
                StateSnapshotHasher.CurrentSchemaVersion,
                "tr_hopper_1", "2026-12-08T06:00:00Z", false, TrialSourceKind.StagingPractice,
                snap1.StateId, snap1.StateId, new List<string>(), "run_test", "REALSEED1",
                "OVERGROWTH", 0, 2, 2, 100, "Combat", "THIEVING_HOPPER_WEAK", "Thieving Hopper",
                "Current State", "ALT_HOPPER", true, SandboxOutcome.Victory, 4, 60, 80, 60, 60, 80, 0,
                new List<string>(), new List<string>(), new List<string>(), new List<string>(), "",
                CardsStolen: new List<string> { "Bash+" }, IsCancelled: false);
            cStore.RecordTrial(snap1, recStolen);
            expect(cStore.SetTrialCancelled("tr_hopper_1", true), "Store marks trial cancelled");

            var cReload1 = new StateTrialStore(tempCancelDir);
            MatchedTrial mCanc = cReload1.QueryMatchingTrials(snap1, "THIEVING_HOPPER_WEAK", StateMatchScope.ExactState).Single();
            SandboxRunSummary sCanc = StateTrialStore.ToSandboxRunSummary(mCanc);
            expect(sCanc.IsCancelledEffective && sCanc.HasStolenCards && sCanc.StolenCards[0] == "Bash+",
                "Reloaded store preserves CardsStolen and cancelled flag");

            expect(cReload1.SetTrialCancelled("tr_hopper_1", false), "Store restores cancelled trial");
            var cReload2 = new StateTrialStore(tempCancelDir);
            SandboxRunSummary sRestored = StateTrialStore.ToSandboxRunSummary(
                cReload2.QueryMatchingTrials(snap1, "THIEVING_HOPPER_WEAK", StateMatchScope.ExactState).Single());
            expect(!sRestored.IsCancelledEffective && sRestored.Outcome == SandboxOutcome.Victory && sRestored.StolenCards[0] == "Bash+",
                "Restored trial reloads with original Victory outcome and CardsStolen");
        }
        finally
        {
            if (Directory.Exists(tempCancelDir))
                Directory.Delete(tempCancelDir, recursive: true);
        }

        // MonsterPatternLogic, Enemy HP left formatting, and Decimal alignment helpers
        expect(MonsterPatternLogic.HumanizeStateName("SHRINKER_MOVE") == "Shrinker",
            $"HumanizeStateName SHRINKER_MOVE -> '{MonsterPatternLogic.HumanizeStateName("SHRINKER_MOVE")}'");
        expect(MonsterPatternLogic.HumanizeStateName("JAB_MOVE_2") == "Jab 2",
            $"HumanizeStateName JAB_MOVE_2 -> '{MonsterPatternLogic.HumanizeStateName("JAB_MOVE_2")}'");
        expect(MonsterPatternLogic.HumanizeStateName("TENDERIZING_GOOP_MOVE") == "Tenderizing Goop",
            $"HumanizeStateName TENDERIZING_GOOP_MOVE -> '{MonsterPatternLogic.HumanizeStateName("TENDERIZING_GOOP_MOVE")}'");
        expect(MonsterPatternLogic.HumanizeStateName("randomBranchState") == "Random",
            "HumanizeStateName randomBranchState -> Random");

        expect(MonsterPatternLogic.CleanEffectText("Shrink -1 -> Player") == "Shrink -1",
            $"CleanEffectText Shrink -> '{MonsterPatternLogic.CleanEffectText("Shrink -1 -> Player")}'");
        expect(MonsterPatternLogic.CleanEffectText("Block +10 (Self); Strength 2 -> Self") == "+10 Block, Strength 2 (self)",
            $"CleanEffectText Block/Str -> '{MonsterPatternLogic.CleanEffectText("Block +10 (Self); Strength 2 -> Self")}'");

        MonsterPatternChain beetleChain = MonsterPatternLogic.AnalyzePatternChain("SHRINKER_MOVE", new[]
        {
            ("SHRINKER_MOVE", "CHOMP_MOVE"),
            ("CHOMP_MOVE", "STOMP_MOVE"),
            ("STOMP_MOVE", "CHOMP_MOVE"),
        });
        expect(beetleChain.PrefixStateIds.SequenceEqual(new[] { "SHRINKER_MOVE" }) &&
               beetleChain.LoopStateIds.SequenceEqual(new[] { "CHOMP_MOVE", "STOMP_MOVE" }) &&
               beetleChain.TerminalBranchId == null,
            "Shrinker Beetle pattern extracts T1 prefix + Chomp->Stomp loop");

        MonsterPatternChain branchChain = MonsterPatternLogic.AnalyzePatternChain("INIT_MOVE", new[]
        {
            ("INIT_MOVE", "RANDOM_BRANCH"),
        });
        expect(branchChain.PrefixStateIds.SequenceEqual(new[] { "INIT_MOVE" }) &&
               branchChain.LoopStateIds.Count == 0 &&
               branchChain.TerminalBranchId == "RANDOM_BRANCH",
            "Branching pattern detects terminal branch state");

        var tLostWithEnemy = MkTrial("ALT_LOSS", "Current State", SandboxOutcome.Defeat, 60, 0, 5) with
        {
            RemainingEnemiesSummary = "Shrinker Beetle (14/42)",
        };
        expect(TrialTableLogic.FormatEnemyHpLeft(tClean) == "—", "Victory shows em dash for Enemy HP");
        expect(TrialTableLogic.FormatEnemyHpLeft(tLostWithEnemy) == "14/42",
            $"Loss shows remaining enemy HP 14/42, got '{TrialTableLogic.FormatEnemyHpLeft(tLostWithEnemy)}'");
        expect(TrialTableLogic.ParseTotalEnemyHpLeft(tLostWithEnemy) == 14, "ParseTotalEnemyHpLeft parses 14");
        expect(!TrialTableLogic.FormatOtherChanges(tLostWithEnemy).Contains("Alive:", StringComparison.Ordinal),
            "Changes column no longer duplicates Alive enemies");

        expect(TrialTableLogic.SplitDecimalParts("9.5%") == ("9", ".5%"), "9.5% splits cleanly on decimal");
        expect(TrialTableLogic.SplitDecimalParts("8%") == ("8", "%"), "8% aligns ones-digit with 9.5%");
        expect(TrialTableLogic.SplitDecimalParts("100%") == ("100", "%"), "100% splits cleanly");
        expect(TrialTableLogic.SplitDecimalParts("-12.4") == ("-12", ".4"), "-12.4 splits cleanly");

        // MonsterBehaviorGraphLogic pure layout tests (linear cycle, random branch, current state, fallback)
        var graphNodes = new[]
        {
            new BehaviorGraphNodeInput("INIT", "Charge Up", "Buff", "+10 Block", BehaviorNodeKind.Move, BehaviorIntentKind.Block, "BLAST", false, IsInitial: true, IsCurrent: false),
            new BehaviorGraphNodeInput("BLAST", "Blast", "Attack 8", "8 dmg", BehaviorNodeKind.Move, BehaviorIntentKind.Attack, "RNG_BRANCH", false, IsInitial: false, IsCurrent: true),
            new BehaviorGraphNodeInput("RNG_BRANCH", "Random Pick", "RNG", "Weighted choice", BehaviorNodeKind.RandomBranch, BehaviorIntentKind.Unknown, "", false, IsInitial: false, IsCurrent: false),
            new BehaviorGraphNodeInput("SWIPE", "Swipe", "Attack 12", "12 dmg", BehaviorNodeKind.Move, BehaviorIntentKind.Attack, "BLAST", false, IsInitial: false, IsCurrent: false),
            new BehaviorGraphNodeInput("ROAR", "Roar", "Debuff", "2 Vulnerable", BehaviorNodeKind.Move, BehaviorIntentKind.Debuff, "BLAST", true, IsInitial: false, IsCurrent: false),
        };
        var graphEdges = new[]
        {
            new BehaviorGraphEdgeInput("INIT", "BLAST", "", false, false),
            new BehaviorGraphEdgeInput("BLAST", "RNG_BRANCH", "", false, false),
            new BehaviorGraphEdgeInput("RNG_BRANCH", "SWIPE", "60% · no repeat", false, true),
            new BehaviorGraphEdgeInput("RNG_BRANCH", "ROAR", "40% · once", false, true),
            new BehaviorGraphEdgeInput("SWIPE", "BLAST", "", false, false),
            new BehaviorGraphEdgeInput("ROAR", "BLAST", "once first", false, false),
        };
        BehaviorGraphLayout graphLayout = MonsterBehaviorGraphLogic.BuildLayout(graphNodes, graphEdges);
        expect(graphLayout.Nodes.Count == 5, $"Behavior graph layout includes all 5 nodes (got {graphLayout.Nodes.Count})");
        expect(graphLayout.Edges.Count == 6, $"Behavior graph layout preserves all 6 edges (got {graphLayout.Edges.Count})");
        expect(graphLayout.Nodes.Single(n => n.Input.Id == "INIT").Column == 0, "Initial T1 state placed at col 0");
        expect(graphLayout.Nodes.Single(n => n.Input.Id == "BLAST").Column == 1, "Second state placed at col 1");
        expect(graphLayout.Nodes.Single(n => n.Input.Id == "RNG_BRANCH").Column == 2, "Branch node placed at col 2");
        expect(graphLayout.Nodes.Single(n => n.Input.Id == "SWIPE").Column == 3 &&
               graphLayout.Nodes.Single(n => n.Input.Id == "ROAR").Column == 3 &&
               graphLayout.Nodes.Single(n => n.Input.Id == "SWIPE").Row != graphLayout.Nodes.Single(n => n.Input.Id == "ROAR").Row,
            "Random branch targets fan out into distinct rows in col 3");
        expect(graphLayout.Edges.Count(e => e.IsLoopBack) == 2,
            $"Both backward return edges marked IsLoopBack with staggered lanes (got {graphLayout.Edges.Count(e => e.IsLoopBack)})");
        expect(graphLayout.TotalWidth > 500f && graphLayout.TotalHeight > 200f, "Behavior graph reports positive layout dimensions");

        // Verify zero pairwise node overlaps in BehaviorGraphLayout
        for (int a = 0; a < graphLayout.Nodes.Count; a++)
        {
            BehaviorGraphNodeLayout na = graphLayout.Nodes[a];
            for (int b = a + 1; b < graphLayout.Nodes.Count; b++)
            {
                BehaviorGraphNodeLayout nb = graphLayout.Nodes[b];
                bool overlapsX = na.X < nb.X + nb.Width && na.X + na.Width > nb.X;
                bool overlapsY = na.Y < nb.Y + nb.Height && na.Y + na.Height > nb.Y;
                expect(!(overlapsX && overlapsY), $"Behavior graph nodes {na.Input.Id} and {nb.Input.Id} must not overlap");
            }
        }

        // ComputeLiveRandomOdds: CannotRepeat, UseOnlyOnce, Cooldown & normalization
        var rules = new[]
        {
            new BehaviorRandomRule("M_A", 0.5, BehaviorRepeatType.CannotRepeat, 0, 0, 1f),
            new BehaviorRandomRule("M_B", 0.25, BehaviorRepeatType.UseOnlyOnce, 0, 0, 0.5f),
            new BehaviorRandomRule("M_C", 0.25, BehaviorRepeatType.CanRepeatForever, 0, 2, 0.5f),
        };
        var liveOdds1 = MonsterBehaviorGraphLogic.ComputeLiveRandomOdds(rules, new BehaviorHistoryEntry[] { new("M_B"), new("M_A") });
        expect(liveOdds1["M_A"].IsBlockedNextTurn && liveOdds1["M_A"].LiveNextTurnProbability == 0.0 && liveOdds1["M_A"].BlockedReason == "no repeat",
            "ComputeLiveRandomOdds blocks CannotRepeat current move M_A");
        expect(liveOdds1["M_B"].IsBlockedNextTurn && liveOdds1["M_B"].BlockedReason == "used",
            "ComputeLiveRandomOdds blocks UseOnlyOnce move M_B after prior use");
        expect(!liveOdds1["M_C"].IsBlockedNextTurn && Math.Abs(liveOdds1["M_C"].LiveNextTurnProbability - 1.0) < 1e-6,
            "ComputeLiveRandomOdds re-normalizes unblocked M_C to 100%");
        var liveOddsCd = MonsterBehaviorGraphLogic.ComputeLiveRandomOdds(rules, new BehaviorHistoryEntry[] { new("M_C") });
        expect(liveOddsCd["M_C"].IsBlockedNextTurn && liveOddsCd["M_C"].BlockedReason == "cd 2",
            "ComputeLiveRandomOdds blocks move within cooldown window");

        // Collapsed Random Pool container layout (LouseProgenitor topology)
        var poolNodes = new[]
        {
            new BehaviorGraphNodeInput("RNG", "Random Pick", "RNG", "Weighted pool", BehaviorNodeKind.RandomBranch, BehaviorIntentKind.Unknown, "", false, IsInitial: true, IsCurrent: false, RandomRules: new[]
            {
                new BehaviorRandomRule("WEB", 0.4, BehaviorRepeatType.CannotRepeat, 0, 0, 2f),
                new BehaviorRandomRule("POUNCE", 0.4, BehaviorRepeatType.CannotRepeat, 0, 0, 2f),
                new BehaviorRandomRule("CURL", 0.2, BehaviorRepeatType.UseOnlyOnce, 0, 0, 1f),
            }),
            new BehaviorGraphNodeInput("WEB", "Web Cannon", "Debuff", "2 Frail", BehaviorNodeKind.Move, BehaviorIntentKind.Debuff, "RNG", false, IsInitial: false, IsCurrent: true),
            new BehaviorGraphNodeInput("POUNCE", "Pounce", "Attack 8", "8 dmg", BehaviorNodeKind.Move, BehaviorIntentKind.Attack, "RNG", false, IsInitial: false, IsCurrent: false),
            new BehaviorGraphNodeInput("CURL", "Curl & Grow", "Buff + Block", "+14 Block", BehaviorNodeKind.Move, BehaviorIntentKind.Buff, "RNG", false, IsInitial: false, IsCurrent: false),
        };
        var poolEdges = new[]
        {
            new BehaviorGraphEdgeInput("RNG", "WEB", "40% · no repeat", false, true),
            new BehaviorGraphEdgeInput("RNG", "POUNCE", "40% · no repeat", false, true),
            new BehaviorGraphEdgeInput("RNG", "CURL", "20% · once", false, true),
            new BehaviorGraphEdgeInput("WEB", "RNG", "", true, false),
            new BehaviorGraphEdgeInput("POUNCE", "RNG", "", true, false),
            new BehaviorGraphEdgeInput("CURL", "RNG", "", true, false),
        };
        BehaviorGraphLayout poolLayout = MonsterBehaviorGraphLogic.BuildLayout(poolNodes, poolEdges, new BehaviorHistoryEntry[] { new("CURL"), new("WEB") });
        expect(poolLayout.Pools.Count == 1 && poolLayout.Pools[0].IsActiveNext,
            $"Self-looping RandomBranch collapses into 1 active Pool container (got {poolLayout.Pools.Count})");
        expect(poolLayout.Nodes.Count == 3 && poolLayout.Nodes.All(n => n.PoolGroupId == "RNG"),
            "Collapsed pool retains 3 member cards linked via PoolGroupId");
        expect(poolLayout.Edges.Count == 0,
            $"Collapsed pure pool suppresses internal return-edge spaghetti (got {poolLayout.Edges.Count})");
        expect(poolLayout.Nodes.Single(n => n.Input.Id == "WEB").Input.IsBlockedNextTurn &&
               poolLayout.Nodes.Single(n => n.Input.Id == "CURL").Input.IsBlockedNextTurn &&
               poolLayout.Nodes.Single(n => n.Input.Id == "POUNCE").Input.PoolOddsText == "100%",
            "Collapsed pool computes live NEXT lockout odds inside cards");

        // 8-node linear serpentine wrap (WaterfallGiant topology)
        var chainNodes = Enumerable.Range(0, 8)
            .Select(i => new BehaviorGraphNodeInput(
                $"M{i}", $"Move {i}", "Attack 5", "5 dmg", BehaviorNodeKind.Move, BehaviorIntentKind.Attack,
                NextStateId: i == 7 ? "M1" : $"M{i + 1}", MustPerformOnce: false, IsInitial: i == 0, IsCurrent: i == 2))
            .ToArray();
        var chainEdges = Enumerable.Range(0, 8)
            .Select(i => new BehaviorGraphEdgeInput($"M{i}", i == 7 ? "M1" : $"M{i + 1}", "", false, false))
            .ToArray();
        BehaviorGraphLayout chainLayout = MonsterBehaviorGraphLogic.BuildLayout(chainNodes, chainEdges);
        var byChainId = chainLayout.Nodes.ToDictionary(n => n.Input.Id);
        expect(byChainId["M0"].Band == 0 && byChainId["M3"].Band == 0 && byChainId["M4"].Band == 1 && byChainId["M7"].Band == 1,
            "8-move chain wraps cols 0..3 onto Band 0 and cols 4..7 onto Band 1");
        expect(byChainId["M0"].X < byChainId["M1"].X && byChainId["M1"].X < byChainId["M2"].X && byChainId["M2"].X < byChainId["M3"].X,
            "Band 0 runs left-to-right");
        expect(byChainId["M4"].X > byChainId["M5"].X && byChainId["M5"].X > byChainId["M6"].X && byChainId["M6"].X > byChainId["M7"].X,
            "Band 1 reverses direction (serpentine right-to-left)");
        BehaviorGraphEdgeLayout wrapEdge = chainLayout.Edges.Single(e => e.FromId == "M3" && e.ToId == "M4");
        expect(wrapEdge.FromSide == BehaviorEdgeSide.Bottom && wrapEdge.ToSide == BehaviorEdgeSide.Top,
            "Serpentine band wrap connects M3 Bottom -> M4 Top cleanly");
        expect(chainLayout.Edges.Single(e => e.FromId == "M7" && e.ToId == "M1").IsLoopBack,
            "Return edge M7 -> M1 marked IsLoopBack");
        for (int a = 0; a < chainLayout.Nodes.Count; a++)
        {
            BehaviorGraphNodeLayout na = chainLayout.Nodes[a];
            for (int b = a + 1; b < chainLayout.Nodes.Count; b++)
            {
                BehaviorGraphNodeLayout nb = chainLayout.Nodes[b];
                bool ovX = na.X < nb.X + nb.Width && na.X + na.Width > nb.X;
                bool ovY = na.Y < nb.Y + nb.Height && na.Y + na.Height > nb.Y;
                expect(!(ovX && ovY), $"Serpentine nodes {na.Input.Id} and {nb.Input.Id} must not overlap");
            }
        }

        // Disconnected phase subchain (WaterfallGiant Explode listed before AboutToBlow) seeds in topological
        // order onto its own clean L->R band, and Band 1 -> Band 0 loop-back routes cleanly via BandGap.
        var bossPhaseNodes = chainNodes.Take(6).Select((n, idx) =>
            idx == 5 ? n with { NextStateId = "M1" } : n)
            .Concat(new[]
            {
                new BehaviorGraphNodeInput("P2_B", "Explode", "Attack", "", BehaviorNodeKind.Move, BehaviorIntentKind.Attack, "P2_B", false, false, false),
                new BehaviorGraphNodeInput("P2_A", "About To Blow", "Stun", "", BehaviorNodeKind.Move, BehaviorIntentKind.Sleep, "P2_B", true, false, false),
            }).ToArray();
        var bossPhaseEdges = chainEdges.Take(5)
            .Concat(new[]
            {
                new BehaviorGraphEdgeInput("M5", "M1", "", false, false),
                new BehaviorGraphEdgeInput("P2_A", "P2_B", "", false, false),
                new BehaviorGraphEdgeInput("P2_B", "P2_B", "", true, false),
            }).ToArray();
        BehaviorGraphLayout bossPhaseLayout = MonsterBehaviorGraphLogic.BuildLayout(bossPhaseNodes, bossPhaseEdges);
        var byBossId = bossPhaseLayout.Nodes.ToDictionary(n => n.Input.Id);
        expect(byBossId["P2_A"].Band == 2 && byBossId["P2_B"].Band == 2 && byBossId["P2_A"].X < byBossId["P2_B"].X,
            "Disconnected phase subchain routes left-to-right on its own dedicated band without stacking");
        BehaviorGraphEdgeLayout bandGapLoop = bossPhaseLayout.Edges.Single(e => e.FromId == "M5" && e.ToId == "M1");
        expect(bandGapLoop.IsLoopBack && bandGapLoop.FromSide == BehaviorEdgeSide.Top && bandGapLoop.ToSide == BehaviorEdgeSide.Bottom,
            "Band 1 -> Band 0 loop-back exits Top -> Bottom through empty BandGap corridor");
        BehaviorGraphEdgeLayout selfLoop = bossPhaseLayout.Edges.Single(e => e.FromId == "P2_B" && e.ToId == "P2_B");
        expect(selfLoop.IsLoopBack && selfLoop.FromSide == BehaviorEdgeSide.Right,
            "Self-loop exits Right side instead of cutting through cards");

        // Stacked Row 0 above Row 1 loop-back (FrogKnight HALF_HEALTH -> TONGUE_LASH) exits outer side gutter.
        var stackedNodes = new[]
        {
            new BehaviorGraphNodeInput("LASH", "Tongue Lash", "Attack 13", "Frail 2", BehaviorNodeKind.Move, BehaviorIntentKind.Attack, "DOWN", false, IsInitial: true, IsCurrent: false),
            new BehaviorGraphNodeInput("DOWN", "Strike Down", "Attack 21", "", BehaviorNodeKind.Move, BehaviorIntentKind.Attack, "QUEEN", false, false, false),
            new BehaviorGraphNodeInput("QUEEN", "For The Queen", "Buff", "Strength 5", BehaviorNodeKind.Move, BehaviorIntentKind.Buff, "CHECK", false, false, false),
            new BehaviorGraphNodeInput("CHECK", "Check", "Branch", "Condition", BehaviorNodeKind.ConditionalBranch, BehaviorIntentKind.Unknown, "", false, false, false),
            new BehaviorGraphNodeInput("CHARGE", "Beetle Charge", "Attack 35", "", BehaviorNodeKind.Move, BehaviorIntentKind.Attack, "LASH", false, false, false),
        };
        var stackedEdges = new[]
        {
            new BehaviorGraphEdgeInput("LASH", "DOWN", "", false, false),
            new BehaviorGraphEdgeInput("DOWN", "QUEEN", "", false, false),
            new BehaviorGraphEdgeInput("QUEEN", "CHECK", "", false, false),
            new BehaviorGraphEdgeInput("CHECK", "LASH", "Charged", true, true),
            new BehaviorGraphEdgeInput("CHECK", "CHARGE", "<50% HP", false, true),
            new BehaviorGraphEdgeInput("CHARGE", "LASH", "", false, false),
        };
        BehaviorGraphLayout stackedLayout = MonsterBehaviorGraphLogic.BuildLayout(stackedNodes, stackedEdges);
        BehaviorGraphEdgeLayout checkLoop = stackedLayout.Edges.Single(e => e.FromId == "CHECK" && e.ToId == "LASH");
        expect(checkLoop.IsLoopBack && checkLoop.FromSide == BehaviorEdgeSide.Right,
            $"Stacked Row 0 above Row 1 loop-back must exit outer Right side gutter (got {checkLoop.FromSide})");
        BehaviorGraphEdgeLayout chargeLoop = stackedLayout.Edges.Single(e => e.FromId == "CHARGE" && e.ToId == "LASH");
        expect(chargeLoop.IsLoopBack && chargeLoop.FromSide == BehaviorEdgeSide.Bottom,
            $"Beetle Charge with incoming BandGap edge on Top must loop via Bottom channel, not across BandGap label (got {chargeLoop.FromSide})");

        // FormatCombatEffect, HumanizeBranchCondition & ParsePerTargetBranchConditions
        string cleanLow = MonsterPatternLogic.FormatCombatEffect("Curl Up 14 (Asc:18) -> Self; Block +14 (Asc:18) (Self)", 0);
        string cleanHigh = MonsterPatternLogic.FormatCombatEffect("Curl Up 14 (Asc:18) -> Self; Block +14 (Asc:18) (Self)", 18);
        expect(!cleanLow.Contains("(Asc:", StringComparison.Ordinal) && !cleanLow.Contains("(self)", StringComparison.Ordinal) && cleanLow.Contains("14", StringComparison.Ordinal),
            $"FormatCombatEffect resolves A0 cleanly: '{cleanLow}'");
        expect(!cleanHigh.Contains("(Asc:", StringComparison.Ordinal) && cleanHigh.Contains("18", StringComparison.Ordinal),
            $"FormatCombatEffect resolves high Ascension cleanly: '{cleanHigh}'");
        expect(MonsterPatternLogic.HumanizeBranchCondition("INIT_MOVE -> SKITTER_MOVE when Creature.SlotName == \"first\"") == "Slot 1",
            "HumanizeBranchCondition simplifies SlotName == \"first\"");
        expect(MonsterPatternLogic.HumanizeBranchCondition("HALF_HEALTH -> BEETLE_CHARGE when !HasBeetleCharged && Creature.CurrentHp < Creature.MaxHp / 2") == "1st <50% HP",
            "HumanizeBranchCondition simplifies half-HP beetle condition");
        var condMap = MonsterPatternLogic.ParsePerTargetBranchConditions(new[]
        {
            "HALF_HEALTH -> TONGUE_LASH when HasBeetleCharged || Creature.CurrentHp >= Creature.MaxHp / 2",
            "HALF_HEALTH -> BEETLE_CHARGE when !HasBeetleCharged && Creature.CurrentHp < Creature.MaxHp / 2",
        }, "HALF_HEALTH");
        expect(condMap.Count == 2 && condMap["BEETLE_CHARGE"] == "1st <50% HP" && condMap["TONGUE_LASH"] == "Charged / ≥50%",
            "ParsePerTargetBranchConditions maps target state IDs cleanly");

        // Previously replaced results must stay excluded, without enabling new writes.
        string tempInvalidDir = Path.Combine(Path.GetTempPath(), $"trainmode_invalid_store_{Guid.NewGuid():N}");
        try
        {
            var invStore = new InvalidatedRunStore(tempInvalidDir);
            expect(!invStore.IsInvalidated("run_clean"), "Fresh InvalidatedRunStore reports unrecorded run as valid");

            var invRec = new InvalidatedRunRecord(
                "run_refought_1", "REALSEED9", "IRONCLAD", 10, "2026-12-09T12:00:00Z",
                14, "HEXAGHOST_BOSS", "Hexaghost", "ALTSEED77", false, 0, 42);
            Directory.CreateDirectory(tempInvalidDir);
            string contents = System.Text.Json.JsonSerializer.Serialize(invRec, new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            });
            File.WriteAllText(Path.Combine(tempInvalidDir, "invalidated_runs.jsonl"), contents);
            invStore.ReloadFromDisk();
            long changed = DateTimeOffset.Parse(invRec.InvalidatedAtUtc).ToUnixTimeSeconds();
            expect(invStore.Excludes(invRec.RunId, changed) && !invStore.Excludes(invRec.RunId, changed + 1),
                "A new run on the same seed does not inherit a previous exclusion");

            var invReload = new InvalidatedRunStore(tempInvalidDir);
            InvalidatedRunRecord? reloadedRec = invReload.GetRecord("run_refought_1");
            expect(reloadedRec != null &&
                   reloadedRec.EncounterId == "HEXAGHOST_BOSS" &&
                   reloadedRec.AcceptedEndHp == 42 &&
                   invReload.IsInvalidated("run_refought_1") &&
                   !invReload.IsInvalidated("run_other"),
                "InvalidatedRunStore persists across reload and isolates distinct RunIds");
        }
        finally
        {
            if (Directory.Exists(tempInvalidDir))
                Directory.Delete(tempInvalidDir, recursive: true);
        }

        Console.WriteLine("  grab-bag pools, unknown odds, multi-hop Monte Carlo, alt-seed uniqueness, percent, banner & trial table: ok");
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using TrainMode.Core;

internal static class TrainStatsModeRegression
{
    public static void RunAll(Action<bool, string> expect)
    {
        TestConfigFlagsAndFormatting(expect);
        TestBestOf2Resolution(expect);
        TestWorstOf2Resolution(expect);
        TestPotionIgnoringDeterminism(expect);
        TestRunRecordTallyAndPersistence(expect);
        TestDoubleOrNothingSummary(expect);
    }

    private static StatsAttemptOutcome MakeAttempt(
        int num,
        string seed,
        SandboxOutcome outcome,
        int startHp,
        int endHp,
        int potionsUsed = 0,
        string? saveJson = null)
    {
        var used = new List<string>();
        for (int i = 0; i < potionsUsed; i++)
            used.Add($"POTION_{i + 1}");
        var summary = new SandboxRunSummary(
            AltSeed: seed,
            CandidateLabel: $"Fight {num}",
            TargetName: "Jaw Worm",
            Outcome: outcome,
            TurnsTaken: 4,
            StartHp: startHp,
            StartMaxHp: 80,
            EndHpBeforePostCombatHeals: endHp,
            EndHpFinal: endHp,
            EndMaxHp: 80,
            GoldDelta: 0,
            PotionsUsed: used,
            PotionsGained: Array.Empty<string>(),
            DeckChanges: Array.Empty<string>(),
            RelicCounterChanges: Array.Empty<string>(),
            RemainingEnemiesSummary: "",
            EncounterId: "JAW_WORM");
        return new StatsAttemptOutcome(
            AttemptNumber: num,
            Seed: seed,
            IsOriginalSeed: num == 1,
            Outcome: outcome,
            StartHp: startHp,
            EndHpFinal: endHp,
            EndMaxHp: 80,
            TurnsTaken: 4,
            PotionsUsedCount: potionsUsed,
            PostCombatSaveJson: saveJson ?? (outcome == SandboxOutcome.Victory ? $"{{\"attempt\":{num}}}" : null),
            Summary: summary);
    }

    private static void TestConfigFlagsAndFormatting(Action<bool, string> expect)
    {
        expect(!StatsModeRunConfig.Default.IsModified, "Default Stats Mode config is unmodified");
        expect(!StatsModeRunConfig.Default.UsesDoubleFight, "Default Stats Mode config does not use double fight");

        var weightedOnly = new StatsModeRunConfig(StatsFightRule.Standard, 1.5m);
        expect(weightedOnly.IsModified, "Standard + 1.5x HP is modified");
        expect(!weightedOnly.UsesDoubleFight, "Standard + 1.5x HP does not use double fight");
        expect(weightedOnly.FormatBadgeText() == "Stats: 1.5× HP", "Standard + 1.5x badge text");

        var best2 = new StatsModeRunConfig(StatsFightRule.BestOf2, 1m);
        expect(best2.IsModified && best2.UsesDoubleFight, "BestOf2 is modified and uses double fight");
        expect(best2.FormatBadgeText() == "Stats: Best of 2", "BestOf2 badge text");

        var worst2Weighted = new StatsModeRunConfig(StatsFightRule.WorstOf2, 2m);
        expect(worst2Weighted.FormatBadgeText() == "Stats: Worst of 2 · 2× HP", "WorstOf2 + 2x badge text");

        expect(!StatsModeLogic.NeedsSecondFight(StatsFightRule.Standard, SandboxOutcome.Victory), "Standard never needs fight 2");
        expect(StatsModeLogic.NeedsSecondFight(StatsFightRule.BestOf2, SandboxOutcome.Victory), "BestOf2 needs fight 2 after win");
        expect(StatsModeLogic.NeedsSecondFight(StatsFightRule.BestOf2, SandboxOutcome.Defeat), "BestOf2 needs fight 2 after defeat");
        expect(StatsModeLogic.NeedsSecondFight(StatsFightRule.WorstOf2, SandboxOutcome.Victory), "WorstOf2 needs fight 2 after win");
        expect(!StatsModeLogic.NeedsSecondFight(StatsFightRule.WorstOf2, SandboxOutcome.Defeat), "WorstOf2 short-circuits after fight 1 defeat");
    }

    private static void TestBestOf2Resolution(Action<bool, string> expect)
    {
        // Both win, Fight 2 has higher HP -> keep Fight 2
        var a1 = MakeAttempt(1, "SEED1", SandboxOutcome.Victory, 60, 42);
        var a2 = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 55);
        StatsFightResolution res = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, a1, a2);
        expect(ReferenceEquals(res.Chosen, a2), "BestOf2 keeps higher-HP Fight 2");
        expect(!res.ShouldEndRunInDefeat, "BestOf2 victory continues run");
        expect(res.HpDifferenceFromAttempt1 == 13, "BestOf2 HP diff is +13");

        // Fight 1 defeat, Fight 2 victory -> survive via Fight 2
        var d1 = MakeAttempt(1, "SEED1", SandboxOutcome.Defeat, 30, 0);
        var w2 = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 30, 12);
        res = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, d1, w2);
        expect(ReferenceEquals(res.Chosen, w2), "BestOf2 saves player when Fight 2 wins");
        expect(!res.ShouldEndRunInDefeat, "BestOf2 survival does not end run");

        // Fight 1 victory, Fight 2 defeat -> keep Fight 1
        var w1 = MakeAttempt(1, "SEED1", SandboxOutcome.Victory, 30, 5);
        var d2 = MakeAttempt(2, "SEED2", SandboxOutcome.Defeat, 30, 0);
        res = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, w1, d2);
        expect(ReferenceEquals(res.Chosen, w1), "BestOf2 keeps Fight 1 victory over Fight 2 defeat");
        expect(!res.ShouldEndRunInDefeat, "BestOf2 Fight 1 victory continues run");

        // Both defeat -> defeat
        res = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, d1, d2);
        expect(res.ShouldEndRunInDefeat, "BestOf2 ends run when both fights lose");

        // Tie on HP -> deterministic tie-break keeps Fight 1
        var t1 = MakeAttempt(1, "SEED1", SandboxOutcome.Victory, 60, 48);
        var t2 = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 48);
        res = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, t1, t2);
        expect(ReferenceEquals(res.Chosen, t1), "BestOf2 tie keeps Fight 1 deterministically");
        expect(res.HpDifferenceFromAttempt1 == 0, "BestOf2 tie has 0 HP diff");
    }

    private static void TestWorstOf2Resolution(Action<bool, string> expect)
    {
        // Both win, Fight 2 has lower HP -> keep Fight 2
        var a1 = MakeAttempt(1, "SEED1", SandboxOutcome.Victory, 60, 54);
        var a2 = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 39);
        StatsFightResolution res = StatsModeLogic.ResolvePair(StatsFightRule.WorstOf2, a1, a2);
        expect(ReferenceEquals(res.Chosen, a2), "WorstOf2 keeps lower-HP Fight 2");
        expect(!res.ShouldEndRunInDefeat, "WorstOf2 keeps run alive when both win");
        expect(res.HpDifferenceFromAttempt1 == -15, "WorstOf2 HP diff is -15");

        // Both win, Fight 1 has lower HP -> keep Fight 1
        res = StatsModeLogic.ResolvePair(StatsFightRule.WorstOf2, a2, a1);
        expect(ReferenceEquals(res.Chosen, a2), "WorstOf2 keeps lower-HP Fight 1");
        expect(res.HpDifferenceFromAttempt1 == 0, "WorstOf2 keeping Fight 1 has 0 diff vs Fight 1");

        // Fight 1 win, Fight 2 defeat -> Double or Nothing failed -> defeat
        var d2 = MakeAttempt(2, "SEED2", SandboxOutcome.Defeat, 60, 0);
        res = StatsModeLogic.ResolvePair(StatsFightRule.WorstOf2, a1, d2);
        expect(ReferenceEquals(res.Chosen, d2), "WorstOf2 selects Fight 2 defeat");
        expect(res.ShouldEndRunInDefeat, "WorstOf2 ends run if Fight 2 loses");

        // Fight 1 defeat -> short-circuits with null attempt2 -> defeat
        var d1 = MakeAttempt(1, "SEED1", SandboxOutcome.Defeat, 60, 0);
        res = StatsModeLogic.ResolvePair(StatsFightRule.WorstOf2, d1, null);
        expect(ReferenceEquals(res.Chosen, d1), "WorstOf2 selects Fight 1 defeat without Fight 2");
        expect(res.ShouldEndRunInDefeat, "WorstOf2 ends run on Fight 1 defeat");
    }

    private static void TestPotionIgnoringDeterminism(Action<bool, string> expect)
    {
        // Fight 2 used 2 potions and ended at 50 HP; Fight 1 used 0 potions and ended at 45 HP.
        // Judging strictly by HP ignoring potions: Fight 2 is better (BestOf2 picks Fight 2, WorstOf2 picks Fight 1).
        var noPot = MakeAttempt(1, "SEED1", SandboxOutcome.Victory, 60, 45, potionsUsed: 0);
        var twoPots = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 50, potionsUsed: 2);

        StatsFightResolution best = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, noPot, twoPots);
        expect(ReferenceEquals(best.Chosen, twoPots), "BestOf2 ignores potions and picks higher HP");

        StatsFightResolution worst = StatsModeLogic.ResolvePair(StatsFightRule.WorstOf2, noPot, twoPots);
        expect(ReferenceEquals(worst.Chosen, noPot), "WorstOf2 ignores potions and picks lower HP");

        // Equal HP with different potion counts still ties and deterministically keeps Fight 1.
        var eqPot = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 45, potionsUsed: 3);
        expect(StatsModeLogic.CompareOutcomes(noPot, eqPot) == 0, "Equal HP ties regardless of potions used");
        expect(ReferenceEquals(StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, noPot, eqPot).Chosen, noPot),
            "Equal HP tie keeps Fight 1 in BestOf2 regardless of potions");
        expect(ReferenceEquals(StatsModeLogic.ResolvePair(StatsFightRule.WorstOf2, noPot, eqPot).Chosen, noPot),
            "Equal HP tie keeps Fight 1 in WorstOf2 regardless of potions");
    }

    private static void TestRunRecordTallyAndPersistence(Action<bool, string> expect)
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "sts2_statsmode_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new StatsModeStore(tmpDir);
            var rec = new StatsModeRunRecord("IRONCLAD:SEED123", 1700000000L, StatsFightRule.BestOf2, 1.5m);
            store.Upsert(rec);

            var d1 = MakeAttempt(1, "SEED123", SandboxOutcome.Defeat, 30, 0);
            var w2 = MakeAttempt(2, "FRESH01", SandboxOutcome.Victory, 30, 14);
            rec = StatsModeLogic.ApplyResolution(rec, StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, d1, w2));

            var w1b = MakeAttempt(1, "SEED123", SandboxOutcome.Victory, 40, 25);
            var w2b = MakeAttempt(2, "FRESH02", SandboxOutcome.Victory, 40, 35);
            rec = StatsModeLogic.ApplyResolution(rec, StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, w1b, w2b));
            store.Upsert(rec);

            var reloaded = new StatsModeStore(tmpDir);
            StatsModeRunRecord? found = reloaded.Find("IRONCLAD:SEED123", 1700000000L);
            expect(found != null, "StatsModeStore reloads persisted run record");
            expect(found!.FightRule == StatsFightRule.BestOf2 && found.EnemyHpMultiplier == 1.5m, "StatsModeStore preserves rule and multiplier");
            expect(found.FightsResolved == 2 && found.KeptAttempt2 == 2 && found.DeathsSaved == 1 && found.NetHpDeltaFromRule == 10,
                "StatsModeStore preserves tallies across reload");
            expect(reloaded.IsModifiedRun("IRONCLAD:SEED123", 1700000000L), "StatsModeStore identifies modified run");
            expect(!reloaded.IsModifiedRun("IRONCLAD:SEED123", 1700000001L), "StatsModeStore isolates runs by start time");
        }
        finally
        {
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, recursive: true);
        }
    }

    private static void TestDoubleOrNothingSummary(Action<bool, string> expect)
    {
        var trials = new List<SandboxRunSummary>
        {
            MakeAttempt(1, "FRESH_A", SandboxOutcome.Victory, 60, 50).Summary with { SourceKind = TrialSourceKind.PostFightRefight },
            MakeAttempt(2, "FRESH_B", SandboxOutcome.Victory, 60, 46).Summary with { SourceKind = TrialSourceKind.PostFightRefight },
        };
        DoubleOrNothingSummary s = StatsModeLogic.SummarizeDoubleOrNothing(trials);
        expect(s.FreshWins == 2 && s.FreshCompleted == 2 && s.ConsecutiveFreshWins == 2 && s.Cleared,
            "Double or Nothing counts consecutive fresh-seed wins");
        expect(s.FormatBadge().Contains("2/2 fresh wins (100%)", StringComparison.Ordinal),
            "Double or Nothing badge formats win rate");

        trials.Add(MakeAttempt(3, "FRESH_C", SandboxOutcome.Defeat, 60, 0).Summary with { SourceKind = TrialSourceKind.PostFightRefight });
        s = StatsModeLogic.SummarizeDoubleOrNothing(trials);
        expect(s.FreshWins == 2 && s.FreshCompleted == 3 && s.ConsecutiveFreshWins == 0 && !s.Cleared,
            "Double or Nothing resets streak on fresh-seed defeat");
    }
}

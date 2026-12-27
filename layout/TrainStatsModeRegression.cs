using System;
using System.Collections.Generic;
using System.IO;
using TrainMode.Core;

internal static class TrainStatsModeRegression
{
    public static void RunAll(Action<bool, string> expect)
    {
        TestConfigFlagsAndScopes(expect);
        TestBestOf2Resolution(expect);
        TestWorstOf2Resolution(expect);
        TestInvalidOutcomesRejected(expect);
        TestPotionIgnoringAndMaxHpDeterminism(expect);
        TestPendingCombatAndIdempotentTally(expect);
        TestStrictDoubleOrNothingQualification(expect);
    }

    private static StatsAttemptOutcome MakeAttempt(
        int num,
        string seed,
        SandboxOutcome outcome,
        int startHp,
        int endHp,
        int endMaxHp = 80,
        int potionsUsed = 0,
        string? saveJson = null,
        string encounterId = "JAW_WORM")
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
            EndMaxHp: endMaxHp,
            GoldDelta: 0,
            PotionsUsed: used,
            PotionsGained: Array.Empty<string>(),
            DeckChanges: Array.Empty<string>(),
            RelicCounterChanges: Array.Empty<string>(),
            RemainingEnemiesSummary: "",
            EncounterId: encounterId,
            SourceKind: TrialSourceKind.StatsModeAttempt);
        return new StatsAttemptOutcome(
            AttemptNumber: num,
            Seed: seed,
            IsOriginalSeed: num == 1,
            Outcome: outcome,
            StartHp: startHp,
            EndHpFinal: endHp,
            EndMaxHp: endMaxHp,
            TurnsTaken: 4,
            PotionsUsedCount: potionsUsed,
            PostCombatSaveJson: saveJson ?? (outcome == SandboxOutcome.Victory ? $"{{\"attempt\":{num}}}" : null),
            Summary: summary);
    }

    private static void TestConfigFlagsAndScopes(Action<bool, string> expect)
    {
        expect(!StatsModeRunConfig.Default.IsModified, "Default Stats Mode config is unmodified");
        expect(!StatsModeRunConfig.Default.UsesDoubleFight, "Default Stats Mode config does not use double fight");

        var scoped = new StatsModeRunConfig(
            FightRule: StatsFightRule.WorstOf2,
            EnemyHpMultiplier: 1.5m,
            PairScope: StatsEncounterScope.BossesOnly,
            WeightScope: StatsEncounterScope.ElitesAndBosses);

        expect(!scoped.AppliesDoubleFight(isElite: false, isBoss: false), "BossesOnly pair scope skips hallway");
        expect(!scoped.AppliesDoubleFight(isElite: true, isBoss: false), "BossesOnly pair scope skips elite");
        expect(scoped.AppliesDoubleFight(isElite: false, isBoss: true), "BossesOnly pair scope applies to boss");

        expect(scoped.EffectiveHpMultiplier(isElite: false, isBoss: false) == 1m, "ElitesAndBosses weight scope skips hallway");
        expect(scoped.EffectiveHpMultiplier(isElite: true, isBoss: false) == 1.5m, "ElitesAndBosses weight scope applies to elite");
        expect(scoped.EffectiveHpMultiplier(isElite: false, isBoss: true) == 1.5m, "ElitesAndBosses weight scope applies to boss");

        expect(!StatsModeLogic.NeedsSecondFight(StatsFightRule.Standard, SandboxOutcome.Victory), "Standard never needs fight 2");
        expect(StatsModeLogic.NeedsSecondFight(StatsFightRule.BestOf2, SandboxOutcome.Victory), "BestOf2 needs fight 2 after win");
        expect(StatsModeLogic.NeedsSecondFight(StatsFightRule.BestOf2, SandboxOutcome.Defeat), "BestOf2 needs fight 2 after defeat");
        expect(StatsModeLogic.NeedsSecondFight(StatsFightRule.WorstOf2, SandboxOutcome.Victory), "WorstOf2 needs fight 2 after win");
        expect(StatsModeLogic.NeedsSecondFight(StatsFightRule.WorstOf2, SandboxOutcome.Defeat), "WorstOf2 still plays fight 2 after defeat");
    }

    private static void TestBestOf2Resolution(Action<bool, string> expect)
    {
        var a1 = MakeAttempt(1, "SEED1", SandboxOutcome.Victory, 60, 42);
        var a2 = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 55);
        StatsFightResolution res = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, a1, a2);
        expect(ReferenceEquals(res.Chosen, a2), "BestOf2 keeps higher-HP Fight 2");
        expect(!res.ShouldEndRunInDefeat && res.IsDoubleVictory && res.HpDifferenceFromAttempt1 == 13,
            "BestOf2 double victory reports +13 HP");

        var d1 = MakeAttempt(1, "SEED1", SandboxOutcome.Defeat, 30, 0);
        var w2 = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 30, 12);
        res = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, d1, w2);
        expect(ReferenceEquals(res.Chosen, w2) && !res.ShouldEndRunInDefeat && !res.IsDoubleVictory,
            "BestOf2 rescues Fight 1 defeat via Fight 2 victory");

        var w1 = MakeAttempt(1, "SEED1", SandboxOutcome.Victory, 30, 5);
        var d2 = MakeAttempt(2, "SEED2", SandboxOutcome.Defeat, 30, 0);
        res = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, w1, d2);
        expect(ReferenceEquals(res.Chosen, w1) && !res.ShouldEndRunInDefeat,
            "BestOf2 keeps Fight 1 victory over Fight 2 defeat");

        res = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, d1, d2);
        expect(res.ShouldEndRunInDefeat, "BestOf2 ends run when both fights lose");

        var t1 = MakeAttempt(1, "SEED1", SandboxOutcome.Victory, 60, 48);
        var t2 = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 48);
        res = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, t1, t2);
        expect(ReferenceEquals(res.Chosen, t1) && res.HpDifferenceFromAttempt1 == 0,
            "BestOf2 tie keeps Fight 1 deterministically");
    }

    private static void TestWorstOf2Resolution(Action<bool, string> expect)
    {
        var a1 = MakeAttempt(1, "SEED1", SandboxOutcome.Victory, 60, 54);
        var a2 = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 39);
        StatsFightResolution res = StatsModeLogic.ResolvePair(StatsFightRule.WorstOf2, a1, a2);
        expect(ReferenceEquals(res.Chosen, a2) && !res.ShouldEndRunInDefeat && res.IsDoubleVictory && res.HpDifferenceFromAttempt1 == -15,
            "WorstOf2 keeps lower-HP Fight 2");

        var d2 = MakeAttempt(2, "SEED2", SandboxOutcome.Defeat, 60, 0);
        res = StatsModeLogic.ResolvePair(StatsFightRule.WorstOf2, a1, d2);
        expect(ReferenceEquals(res.Chosen, d2) && res.ShouldEndRunInDefeat,
            "WorstOf2 ends run if Fight 2 loses");

        // Fight 1 defeat + Fight 2 victory -> Fight 1 defeat is still kept and ends the run
        var d1 = MakeAttempt(1, "SEED1", SandboxOutcome.Defeat, 60, 0);
        var w2 = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 45);
        res = StatsModeLogic.ResolvePair(StatsFightRule.WorstOf2, d1, w2);
        expect(ReferenceEquals(res.Chosen, d1) && res.ShouldEndRunInDefeat && !res.IsDoubleVictory,
            "WorstOf2 keeps Fight 1 defeat even when Fight 2 wins");
    }

    private static void TestInvalidOutcomesRejected(Action<bool, string> expect)
    {
        var ok = MakeAttempt(1, "SEED1", SandboxOutcome.Victory, 60, 50);
        var cancelled = MakeAttempt(2, "SEED2", SandboxOutcome.Cancelled, 60, 50);
        var completed = MakeAttempt(2, "SEED2", SandboxOutcome.Completed, 60, 50);
        var missingSnap = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 50) with { PostCombatSaveJson = null };

        bool threwCancelled = false;
        try { StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, ok, cancelled); } catch (InvalidOperationException) { threwCancelled = true; }
        expect(threwCancelled, "Resolver rejects Cancelled outcome");

        bool threwCompleted = false;
        try { StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, ok, completed); } catch (InvalidOperationException) { threwCompleted = true; }
        expect(threwCompleted, "Resolver rejects non-combat Completed outcome");

        bool threwMissingSnap = false;
        try { StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, ok, missingSnap); } catch (InvalidOperationException) { threwMissingSnap = true; }
        expect(threwMissingSnap, "Resolver rejects Victory missing post-combat save snapshot");
    }

    private static void TestPotionIgnoringAndMaxHpDeterminism(Action<bool, string> expect)
    {
        var noPot = MakeAttempt(1, "SEED1", SandboxOutcome.Victory, 60, 45, endMaxHp: 65, potionsUsed: 0);
        var twoPots = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 50, endMaxHp: 75, potionsUsed: 2);

        expect(ReferenceEquals(StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, noPot, twoPots).Chosen, twoPots),
            "BestOf2 ignores potions and picks higher HP");
        expect(ReferenceEquals(StatsModeLogic.ResolvePair(StatsFightRule.WorstOf2, noPot, twoPots).Chosen, noPot),
            "WorstOf2 ignores potions and picks lower HP");

        // Equal absolute ending HP with different MaxHp and potions still ties and keeps Fight 1
        var higherMaxSameHp = MakeAttempt(2, "SEED2", SandboxOutcome.Victory, 60, 45, endMaxHp: 90, potionsUsed: 3);
        expect(StatsModeLogic.CompareOutcomes(noPot, higherMaxSameHp) == 0,
            "Equal absolute ending HP ties regardless of max HP or potions");
        expect(ReferenceEquals(StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, noPot, higherMaxSameHp).Chosen, noPot),
            "Equal ending HP keeps Fight 1 in BestOf2");
    }

    private static void TestPendingCombatAndIdempotentTally(Action<bool, string> expect)
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "sts2_statsmode_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new StatsModeStore(tmpDir);
            var a1 = MakeAttempt(1, "SEED123", SandboxOutcome.Defeat, 30, 0);
            var a2 = MakeAttempt(2, "FRESH_LOCKED", SandboxOutcome.Victory, 30, 14);
            var rec = new StatsModeRunRecord(
                "IRONCLAD:SEED123",
                1700000000L,
                StatsFightRule.BestOf2,
                1.5m,
                PendingCombat: new StatsPendingCombatRecord("3:JAW_WORM", "FRESH_A", "FRESH_B", Attempt1: a1));
            store.Upsert(rec);

            var reloaded = new StatsModeStore(tmpDir);
            StatsModeRunRecord? found = reloaded.Find("IRONCLAD:SEED123", 1700000000L);
            expect(found?.PendingCombat?.FreshSeed1 == "FRESH_A" &&
                   found?.PendingCombat?.FreshSeed2 == "FRESH_B" &&
                   found.PendingCombat.Attempt1?.Outcome == SandboxOutcome.Defeat,
                "Pending combat preserves both locked fresh seeds and Fight 1 result across reload");

            StatsFightResolution res1 = StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, a1, a2);
            rec = StatsModeLogic.ApplyResolution(found!, "3:JAW_WORM", res1);
            // Re-applying the same combatKey must be idempotent
            rec = StatsModeLogic.ApplyResolution(rec, "3:JAW_WORM", res1);
            expect(rec.FightsResolved == 1 && rec.DeathsSaved == 1 && rec.DoubleVictories == 0 && rec.PendingCombat == null,
                "ApplyResolution is idempotent per combatKey and tracks double victories separately");

            var w1 = MakeAttempt(1, "SEED123", SandboxOutcome.Victory, 40, 25);
            var w2 = MakeAttempt(2, "FRESH02", SandboxOutcome.Victory, 40, 35);
            rec = StatsModeLogic.ApplyResolution(rec, "4:CULTIST", StatsModeLogic.ResolvePair(StatsFightRule.BestOf2, w1, w2));
            expect(rec.FightsResolved == 2 && rec.DoubleVictories == 1 && rec.NetHpDeltaAcrossDoubleVictories == 10,
                "Double victory increments DoubleVictories and NetHpDeltaAcrossDoubleVictories");
        }
        finally
        {
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, recursive: true);
        }
    }

    private static void TestStrictDoubleOrNothingQualification(Action<bool, string> expect)
    {
        // Pre-fight staging win, same-seed replay, and 2x multiplier win must NOT qualify for 1x Double or Nothing!
        var trials = new List<SandboxRunSummary>
        {
            MakeAttempt(1, "STAGE_WIN", SandboxOutcome.Victory, 60, 55, encounterId: "JAW_WORM").Summary! with { SourceKind = TrialSourceKind.StagingPractice },
            MakeAttempt(2, "REAL_SEED", SandboxOutcome.Victory, 60, 55, encounterId: "JAW_WORM").Summary! with { SourceKind = TrialSourceKind.PostFightSameSeed, IsSameSeedReplay = true },
            MakeAttempt(3, "WEIGHTED_WIN", SandboxOutcome.Victory, 60, 55, encounterId: "JAW_WORM@HP_2X").Summary! with { SourceKind = TrialSourceKind.PostFightRefight },
        };
        DoubleOrNothingSummary unplayed = StatsModeLogic.SummarizeDoubleOrNothing(trials, "JAW_WORM");
        expect(unplayed.InitialResult == DoubleOrNothingResult.Unplayed && unplayed.FreshCompleted == 0,
            "Staging wins, same-seed replays, and other multipliers do not clear Double or Nothing");

        // First qualifying post-fight fresh-seed loss settles InitialResult = Lost permanently even after later wins
        trials.Add(MakeAttempt(4, "FRESH_1", SandboxOutcome.Defeat, 60, 0, encounterId: "JAW_WORM").Summary! with { SourceKind = TrialSourceKind.PostFightRefight });
        trials.Add(MakeAttempt(5, "FRESH_2", SandboxOutcome.Victory, 60, 50, encounterId: "JAW_WORM").Summary! with { SourceKind = TrialSourceKind.PostFightRefight });
        trials.Add(MakeAttempt(6, "FRESH_3", SandboxOutcome.Victory, 60, 48, encounterId: "JAW_WORM").Summary! with { SourceKind = TrialSourceKind.PostFightRefight });
        DoubleOrNothingSummary lostThenStreak = StatsModeLogic.SummarizeDoubleOrNothing(trials, "JAW_WORM");
        expect(lostThenStreak.InitialResult == DoubleOrNothingResult.Lost &&
               lostThenStreak.FreshWins == 2 && lostThenStreak.FreshCompleted == 3 &&
               lostThenStreak.CurrentStreak == 2 && lostThenStreak.BestStreak == 2,
            "Initial Double or Nothing loss stays Lost while tracking subsequent fresh-seed wins and streak");
    }
}

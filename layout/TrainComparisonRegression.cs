using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TrainMode.Core;

internal static class TrainComparisonRegression
{
    public static void RunAll(Action<bool, string> expect)
    {
        expect(TrialRecordingPolicy.AllowsRun(true, 1, false) &&
            !TrialRecordingPolicy.AllowsRun(true, 1, true) &&
            !TrialRecordingPolicy.AllowsRun(false, 1, false) &&
            !TrialRecordingPolicy.AllowsRun(true, 2, false),
            "Recording is limited to single-player runs outside the daily challenge");
        var version = new GameVersionStamp("1.0", "abc", "", "main", 77, new List<ModStamp>(), "");
        var state = StateSnapshotHasher.CreateWithHashes(
            version, "NECROBINDER", 10, "Standard", null, 3, 66, 3, 0, 2, null, null, null) with { Gold = 154 };
        const string enc = "EFFIGY";
        var win = new SandboxRunSummary("ALTA", "Current State", "Bygone Effigy", SandboxOutcome.Victory, 4,
            3, 66, 3, 3, 66, 0, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
            Array.Empty<string>(), "", EncounterId: enc, EffectiveStateId: state.StateId, StartGold: 154,
            OriginStateId: state.StateId, OriginGold: 154, BeforeChoiceHp: 3);
        var live = win with { IsReal = true, AltSeed = "LIVE", SourceKind = TrialSourceKind.RealCombat };
        var otherTarget = win with { EncounterId = "BOSS" };
        var changedDeck = win with { EffectiveStateId = "changed", SourceKind = TrialSourceKind.WhatIfSim };
        var changedHp = win with { StartHp = 8, BeforeChoiceHp = 8 };
        var changedGold = win with { StartGold = 100 };
        var changedOrigin = win with { OriginGold = 200 };
        var differentLabel = win with { CandidateLabel = "No purchase", AltSeed = "ALTB" };
        SandboxRunSummary[] attempts = { win, otherTarget, changedDeck, changedHp, changedGold, differentLabel };
        expect(TrialComparison.ForState(attempts, enc, state).SequenceEqual(new[] { win, differentLabel }),
            "Staging excludes changed target, effective deck, HP and gold, independent of labels");
        expect(TrialComparison.ForDecision(new[] { win, changedDeck, changedHp, changedOrigin }, state, 3)
            .SequenceEqual(new[] { win, changedDeck }), "Decision history keeps tested decks at the selected pre-choice HP and origin");
        expect(TrialComparison.Key(win) == TrialComparison.Key(differentLabel) &&
               TrialComparison.Key(win) != TrialComparison.Key(changedDeck) &&
               TrialComparison.Key(win) != TrialComparison.Key(live), "State and provenance determine the comparison group");

        var stopped = win with { Outcome = SandboxOutcome.EndedEarly, AltSeed = "ALTC", TurnsTaken = 1 };
        var replay = win with { AltSeed = "ALTD", ReusePracticeSeed = true };
        var original = win with { AltSeed = "LIVE", SourceKind = TrialSourceKind.PostFightSameSeed };
        var after = win with { AltSeed = "ALTE", SourceKind = TrialSourceKind.PostFightRefight };
        expect(TrialComparison.Key(win) == TrialComparison.Key(after) &&
               TrialComparison.Key(win) != TrialComparison.Key(original) &&
               TrialComparison.Key(win) != TrialComparison.Key(replay),
            "Pre-fight practice and post-fight new-seed refight share one pool while replays stay separate");
        var death = win with { AltSeed = "ALTF", Outcome = SandboxOutcome.Defeat, EndHpFinal = 0 };
        var heal = win with { AltSeed = "ALTG", EndHpFinal = 7 };
        var cancelled = win with { AltSeed = "ALTH", IsCancelled = true };
        SandboxRunSummary[] mix = { win, stopped, replay, original, death, heal, cancelled, win };
        OutcomeRangeStats stats = AltSeedSession.ComputeOutcomeRangeStats(mix);
        expect(stats.Trials == 3 && stats.Wins == 2 && stats.Defeats == 1 && stats.EndedEarly == 1 &&
            stats.Replays == 3 && stats.Cancelled == 1 && stats.AvgTurns == 4,
            "Only distinct first completions count, with separate deaths, stops, replays and cancellations");
        expect(stats.BestNetHpDelta == 4 && stats.WorstNetHpDelta == 0 && stats.MedianNetHpDelta == 2,
            "Signed HP for wins includes healing, excludes death at 3 HP");
        expect(TrialComparison.Scored(new[] { stopped, stopped with { Outcome = SandboxOutcome.Victory } }).Count == 0,
            "Retry after a stopped first exposure is never a fresh sample");
        var metrics = PostCombatDebriefLogic.Build(live, mix.Concat(new[] { after, otherTarget, changedDeck, live }).ToArray(), enc);
        expect(metrics.MatchingSims.SequenceEqual(new[] { win, death, heal }) && metrics.AllWithReal.Count == 4 &&
            metrics.ComparisonHeadline.Contains("2/3", StringComparison.Ordinal),
            "Plot, table and headline use the same pre-fight practice sample");
        var single = PostCombatDebriefLogic.Build(live, new[] { stopped, win }, enc);
        expect(single.MatchingSims.Count == 1 && single.ComparisonHeadline == "1/1 practice wins · average HP change: 0.0 HP",
            $"One completed attempt reports average HP change cleanly: '{single.ComparisonHeadline}'");
        var none = PostCombatDebriefLogic.Build(live, new[] { stopped, replay, changedDeck }, enc);
        expect(none.MatchingSims.Count == 0 && none.ComparisonHeadline == "" &&
               none.AllWithReal.SequenceEqual(new[] { live with { CandidateLabel = "Real fight" } }),
            "A live result has zero matching practice when no completed attempt matches");
        var session = new AltSeedSession("LIVE");
        session.RecordSummary(win);
        session.RecordSummary(original with { IsSameSeedReplay = true });
        expect(session.LastAltSeed == win.AltSeed, "A real-seed replay cannot replace the last practice seed");
        session.RecordSummary(changedDeck);
        expect(session.LastSummary!.ReusePracticeSeed, "A repeated practice seed remains marked across changed loadouts");

        string dir = Path.Combine(Path.GetTempPath(), $"comparison-test-{Guid.NewGuid():N}");
        try
        {
            var store = new StateTrialStore(dir);
            TrialRecord Trial(string id, TrialSourceKind source, string seed) => new(
                1, id, "2026-12-10T15:00:00Z", false, source, state.StateId, state.StateId,
                new List<string>(), "run", "LIVE", "OVERGROWTH", 0, 15, 15, 154, "Combat", enc, "Effigy",
                "Renamed", seed, true, SandboxOutcome.Victory, 4, 3, 66, 3, 3, 66, 0, new(), new(), new(), new(), "");
            store.RecordTrial(state, Trial("first", TrialSourceKind.WhatIfSim, "ALTA"));
            store.RecordTrial(state, Trial("repeated", TrialSourceKind.WhatIfSim, "ALTA"));
            store.RecordTrial(state, Trial("real-seed", TrialSourceKind.PostFightSameSeed, "LIVE") with { ParentTrialId = "actual" });
            store.RecordTrial(state, Trial("flag", TrialSourceKind.WhatIfSim, "ALTJ") with { ReusePracticeSeed = true });
            store.RecordTrial(state, Trial("other-gold", TrialSourceKind.WhatIfSim, "ALTK") with { Gold = 53 });
            string potionKey = TrialComparison.PotionKey(new[] { "FIRE" });
            store.RecordTrial(state, Trial("test-potion", TrialSourceKind.WhatIfSim, "ALTM") with { TestPotionKey = potionKey });
            var reloaded = new StateTrialStore(dir);
            var potion = reloaded.QueryMatchingTrials(state, enc, StateMatchScope.ExactState, testPotionKey: potionKey).Single();
            expect(potion.Trial.TrialId == "test-potion" && StateTrialStore.ToSandboxRunSummary(potion).TestPotionKey == potionKey,
                "An obtain hook leaving the belt unchanged cannot mix a potion test with baseline trials on disk");
            var rows = reloaded.QueryMatchingTrials(state, enc, StateMatchScope.ExactState)
                .Select(m => StateTrialStore.ToSandboxRunSummary(m)).ToList();
            expect(rows.Count == 4 && rows.Single(t => t.TrialId == "real-seed").IsSameSeedReplay &&
                   rows.Single(t => t.TrialId == "real-seed").ParentTrialId == "actual" &&
                   rows.Single(t => t.TrialId == "repeated").ParentTrialId == "first" &&
                   rows.Single(t => t.TrialId == "repeated").ReusePracticeSeed &&
                   rows.Single(t => t.TrialId == "flag").ReusePracticeSeed &&
                   TrialComparison.Scored(rows).Single().TrialId == "first",
                "Reload preserves seed source and excludes repeat attempts, including older records and different gold");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

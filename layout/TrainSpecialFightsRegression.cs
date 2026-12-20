using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TrainMode.Core;

internal static class TrainSpecialFightsRegression
{
    public static void RunAll(Action<bool, string> expect)
    {
        TestHpScaling(expect);
        TestEncounterKeys(expect);
        TestMultiEliteSpecs(expect);
        TestMultiEliteLayout(expect);
        TestTrialStoreAndDebriefIsolation(expect);
    }

    private static void TestHpScaling(Action<bool, string> expect)
    {
        expect(SpecialFightLogic.HpMultipliers.SequenceEqual(new[] { 1m, 1.5m, 2m, 3m, 5m }),
            "SpecialFightLogic exposes exact 1x, 1.5x, 2x, 3x, 5x HP multipliers");
        expect(SpecialFightLogic.ScaleHp(90, 1m) == 90, "1x HP leaves base HP unchanged");
        expect(SpecialFightLogic.ScaleHp(90, 1.5m) == 135, "1.5x HP exact integer scaling");
        expect(SpecialFightLogic.ScaleHp(61, 1.5m) == 92, "1.5x HP rounds half away from zero (61*1.5=91.5->92)");
        expect(SpecialFightLogic.ScaleHp(127, 2m) == 254, "2x HP scaling");
        expect(SpecialFightLogic.ScaleHp(150, 3m) == 450, "3x HP scaling");
        expect(SpecialFightLogic.ScaleHp(320, 5m) == 1600, "5x HP scaling");
        expect(SpecialFightLogic.FormatHpRange(90, 90, 1m) == "90 HP", "1x single HP label unchanged");
        expect(SpecialFightLogic.FormatHpRange(90, 90, 2m) == "180 HP (2×)", "2x single HP label includes multiplier");
        expect(SpecialFightLogic.FormatHpRange(61, 64, 1.5m) == "92–96 HP (1.5×)", "1.5x HP range label");
    }

    private static void TestEncounterKeys(Action<bool, string> expect)
    {
        string vanilla = SpecialFightLogic.BuildEncounterKey(new[] { "BYRDONIS_ELITE" }, 1m);
        expect(vanilla == "BYRDONIS_ELITE", "Single encounter at 1x preserves exact vanilla EncounterId");
        ParsedEncounterKey pVanilla = SpecialFightLogic.ParseEncounterKey(vanilla);
        expect(!pVanilla.IsMultiElite && pVanilla.HpMultiplier == 1m && pVanilla.EncounterIds.SequenceEqual(new[] { "BYRDONIS_ELITE" }),
            "Vanilla EncounterId round-trips cleanly");

        foreach (decimal mult in new[] { 1.5m, 2m, 3m, 5m })
        {
            string scaled = SpecialFightLogic.BuildEncounterKey(new[] { "BYRDONIS_ELITE" }, mult);
            expect(scaled != "BYRDONIS_ELITE", $"Scaled {mult}x EncounterId differs from 1x vanilla");
            ParsedEncounterKey parsed = SpecialFightLogic.ParseEncounterKey(scaled);
            expect(!parsed.IsMultiElite && parsed.HpMultiplier == mult && parsed.EncounterIds.SequenceEqual(new[] { "BYRDONIS_ELITE" }),
                $"Scaled {mult}x single encounter key round-trips ({scaled})");
        }

        string pairAB = SpecialFightLogic.BuildEncounterKey(new[] { "BYRDONIS_ELITE", "BYGONE_EFFIGY_ELITE" }, 1m);
        string pairBA = SpecialFightLogic.BuildEncounterKey(new[] { "BYGONE_EFFIGY_ELITE", "BYRDONIS_ELITE" }, 1m);
        expect(pairAB == pairBA && pairAB == "MULTI_ELITE:BYGONE_EFFIGY_ELITE+BYRDONIS_ELITE",
            "Multi-elite key sorts component IDs canonically regardless of order");

        string tripleScaled = SpecialFightLogic.BuildEncounterKey(
            new[] { "PHROG_PARASITE_ELITE", "BYRDONIS_ELITE", "BYGONE_EFFIGY_ELITE" }, 1.5m);
        ParsedEncounterKey pTriple = SpecialFightLogic.ParseEncounterKey(tripleScaled);
        expect(pTriple.IsMultiElite && pTriple.HpMultiplier == 1.5m &&
               pTriple.EncounterIds.SequenceEqual(new[] { "BYGONE_EFFIGY_ELITE", "BYRDONIS_ELITE", "PHROG_PARASITE_ELITE" }),
            $"Scaled multi-elite triple key round-trips ({tripleScaled})");

        expect(SpecialFightLogic.FormatTargetName(new[] { "Byrdonis" }, 1m) == "Byrdonis",
            "Single 1x target name unchanged");
        expect(SpecialFightLogic.FormatTargetName(new[] { "Byrdonis" }, 5m) == "Byrdonis (5× HP)",
            "Single 5x target name formatted");
        expect(SpecialFightLogic.FormatTargetName(new[] { "Bygone Effigy", "Byrdonis" }, 1m) == "Bygone Effigy + Byrdonis",
            "Pair 1x target name formatted");
        expect(SpecialFightLogic.FormatTargetName(new[] { "Bygone Effigy", "Byrdonis", "Phrog Parasite" }, 3m)
               == "Bygone Effigy + Byrdonis + Phrog Parasite (3× HP)",
            "All-3 3x target name formatted");
    }

    private static void TestMultiEliteSpecs(Action<bool, string> expect)
    {
        var act1Elites = new[]
        {
            new EliteEntrySpec("PHROG_PARASITE_ELITE", "Phrog Parasite"),
            new EliteEntrySpec("BYGONE_EFFIGY_ELITE", "Bygone Effigy"),
            new EliteEntrySpec("BYRDONIS_ELITE", "Byrdonis"),
        };

        IReadOnlyList<MultiEliteTargetSpec> combos = SpecialFightLogic.BuildMultiEliteSpecs(act1Elites);
        expect(combos.Count == 4, $"3 act elites produce 3 pairs + 1 triple = 4 multi-elite targets (got {combos.Count})");
        expect(combos[0].Label == "Multi-Elite (2): Bygone Effigy + Byrdonis" &&
               combos[0].EncounterIds.SequenceEqual(new[] { "BYGONE_EFFIGY_ELITE", "BYRDONIS_ELITE" }),
            "Pair 0 ordered alphabetically");
        expect(combos[1].Label == "Multi-Elite (2): Bygone Effigy + Phrog Parasite",
            "Pair 1 matches Bygone Effigy + Phrog Parasite");
        expect(combos[2].Label == "Multi-Elite (2): Byrdonis + Phrog Parasite",
            "Pair 2 matches Byrdonis + Phrog Parasite");
        expect(combos[3].Label == "Multi-Elite (All 3): Bygone Effigy + Byrdonis + Phrog Parasite" &&
               combos[3].EncounterIds.Count == 3,
            "All-3 target combines all act elites");

        var twoElites = act1Elites.Take(2).ToArray();
        IReadOnlyList<MultiEliteTargetSpec> twoCombos = SpecialFightLogic.BuildMultiEliteSpecs(twoElites);
        expect(twoCombos.Count == 1 && twoCombos[0].EncounterIds.Count == 2,
            "2 act elites produce 1 pair and no duplicate All-2 entry");
        expect(SpecialFightLogic.BuildMultiEliteSpecs(act1Elites.Take(1).ToArray()).Count == 0,
            "1 elite produces 0 multi-elite combos");
    }

    private static void TestMultiEliteLayout(Action<bool, string> expect)
    {
        // Overgrowth all-3: Bygone Effigy + Byrdonis + Phrog Parasite (with 4 wriggler summon slots)
        var overgrowthAll3 = new[]
        {
            new MultiEliteLayoutGroupInput("BYGONE", new[] { new MultiEliteMemberInput("tm_extra_0", 220f) }, Array.Empty<MultiEliteExtraSlotInput>()),
            new MultiEliteLayoutGroupInput("BYRDONIS", new[] { new MultiEliteMemberInput("tm_extra_1", 210f) }, Array.Empty<MultiEliteExtraSlotInput>()),
            new MultiEliteLayoutGroupInput(
                "PHROG",
                new[] { new MultiEliteMemberInput("phrog", 200f) },
                new[]
                {
                    new MultiEliteExtraSlotInput("wriggler1", -180f, 10f),
                    new MultiEliteExtraSlotInput("wriggler2", -60f, -20f),
                    new MultiEliteExtraSlotInput("wriggler3", 60f, 10f),
                    new MultiEliteExtraSlotInput("wriggler4", 180f, -20f),
                }),
        };

        Dictionary<string, LayoutPoint> pos = SpecialFightLogic.ComputeMultiEliteLayout(overgrowthAll3, cameraScaling: 0.80f);
        expect(pos.Count == 7, $"Expected 3 initial + 4 wriggler slots, got {pos.Count}");
        expect(pos["tm_extra_0"].X >= 120f, "Leftmost elite clears player center zone");
        expect(pos["tm_extra_0"].X + 110f <= pos["tm_extra_1"].X - 105f + 1f, "Bygone Effigy and Byrdonis do not overlap");
        expect(pos["tm_extra_1"].X + 105f <= pos["phrog"].X - 100f + 1f, "Byrdonis and Phrog Parasite do not overlap");
        foreach (string w in new[] { "wriggler1", "wriggler2", "wriggler3", "wriggler4" })
        {
            expect(pos.ContainsKey(w) && pos[w].X >= 110f, $"Summon slot {w} positioned safely right of player ({pos[w].X:F1})");
        }
        expect(pos["wriggler1"].X < pos["wriggler2"].X && pos["wriggler2"].X < pos["wriggler3"].X && pos["wriggler3"].X < pos["wriggler4"].X,
            "Wriggler summon slots preserve left-to-right ordering");

        // Hive all-3: Decimillipede (3 connected segments with exact template spacing) + Entomancer + Infested Prism
        var hiveAll3 = new[]
        {
            new MultiEliteLayoutGroupInput(
                "DECIMILLIPEDE",
                new[]
                {
                    new MultiEliteMemberInput("segment1", 170f, TemplateRelX: 250f, TemplateRelY: 200f, HasTemplatePos: true),
                    new MultiEliteMemberInput("segment2", 170f, TemplateRelX: 390f, TemplateRelY: 200f, HasTemplatePos: true),
                    new MultiEliteMemberInput("segment3", 170f, TemplateRelX: 530f, TemplateRelY: 200f, HasTemplatePos: true),
                },
                Array.Empty<MultiEliteExtraSlotInput>()),
            new MultiEliteLayoutGroupInput("ENTOMANCER", new[] { new MultiEliteMemberInput("tm_extra_0", 200f) }, Array.Empty<MultiEliteExtraSlotInput>()),
            new MultiEliteLayoutGroupInput("PRISM", new[] { new MultiEliteMemberInput("tm_extra_1", 210f) }, Array.Empty<MultiEliteExtraSlotInput>()),
        };

        Dictionary<string, LayoutPoint> hivePos = SpecialFightLogic.ComputeMultiEliteLayout(hiveAll3, cameraScaling: 0.80f);
        expect(Math.Abs((hivePos["segment2"].X - hivePos["segment1"].X) - 140f) < 0.01f &&
               Math.Abs((hivePos["segment3"].X - hivePos["segment2"].X) - 140f) < 0.01f,
            "Decimillipede segments preserve exact vanilla relative spacing");
        expect(hivePos["segment3"].X + 85f < hivePos["tm_extra_0"].X - 100f + 1f,
            "Entomancer clears rightmost Decimillipede segment");
        expect(hivePos["tm_extra_0"].X + 100f < hivePos["tm_extra_1"].X - 105f + 1f,
            "Infested Prism clears Entomancer");
    }

    private static void TestTrialStoreAndDebriefIsolation(Action<bool, string> expect)
    {
        var ver = new GameVersionStamp("v0.115.0", "abc", "2026-12-19T00:00:00Z", "main", 42, new List<ModStamp>(), "0");
        StateSnapshot snap = StateSnapshotHasher.CreateWithHashes(
            ver, "IRONCLAD", 0, "Standard", Array.Empty<string>(),
            70, 80, 3, 0, 3,
            new[] { new CardStamp("STRIKE_IRONCLAD", 0, null, 0, new List<string>(), 0) },
            new[] { new RelicStamp("BURNING_BLOOD", new List<string>(), 0) },
            Array.Empty<PotionStamp>()) with { Gold = 99 };

        string key1x = SpecialFightLogic.BuildEncounterKey(new[] { "BYRDONIS_ELITE" }, 1m);
        string key2x = SpecialFightLogic.BuildEncounterKey(new[] { "BYRDONIS_ELITE" }, 2m);
        string keyPair = SpecialFightLogic.BuildEncounterKey(new[] { "BYGONE_EFFIGY_ELITE", "BYRDONIS_ELITE" }, 1m);

        var sim1x = new SandboxRunSummary("SEED1X", "Current State", "Byrdonis", SandboxOutcome.Victory, 4,
            70, 80, 62, 68, 80, 0, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), "",
            EncounterId: key1x, EffectiveStateId: snap.StateId, StartGold: 99, SourceKind: TrialSourceKind.StagingPractice);
        var sim2x = sim1x with { AltSeed = "SEED2X", TargetName = "Byrdonis (2× HP)", EncounterId = key2x, EndHpFinal = 45 };
        var simPair = sim1x with { AltSeed = "SEEDPAIR", TargetName = "Bygone Effigy + Byrdonis", EncounterId = keyPair, Outcome = SandboxOutcome.Defeat, EndHpFinal = 0 };
        var real1x = sim1x with { AltSeed = "REALSEED", IsReal = true, CandidateLabel = "Real Play", SourceKind = TrialSourceKind.RealCombat };

        DebriefMetrics debrief = PostCombatDebriefLogic.Build(real1x, new[] { sim1x, sim2x, simPair }, key1x);
        expect(debrief.MatchingSims.Count == 1 && debrief.MatchingSims[0].AltSeed == "SEED1X",
            "PostCombatDebrief strictly excludes 2x HP and multi-elite trials from 1x real debrief");

        var grouped = TrialTableLogic.GroupByTarget(new[] { sim1x, sim2x, simPair });
        expect(grouped.Count == 3, $"1x, 2x, and multi-elite pair form 3 distinct target sections (got {grouped.Count})");

        string dir = Path.Combine(Path.GetTempPath(), "tm_special_fights_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new StateTrialStore(dir);
            TrialRecord MakeRecord(string id, string encId, string encName, string seed) => new(
                StateSnapshotHasher.CurrentSchemaVersion, id, "2026-12-19T00:00:00Z", false, TrialSourceKind.WhatIfSim,
                snap.StateId, snap.StateId, new List<string>(), "run1", "REAL", "OVERGROWTH", 0, 6, 6, 99, "Combat",
                encId, encName, "Current State", seed, true, SandboxOutcome.Victory, 5, 70, 80, 60, 66, 80, 0,
                new List<string>(), new List<string>(), new List<string>(), new List<string>(), "");

            store.RecordTrial(snap, MakeRecord("t1", key1x, "Byrdonis", "AAA111"));
            store.RecordTrial(snap, MakeRecord("t2", key2x, "Byrdonis (2× HP)", "BBB222"));
            store.RecordTrial(snap, MakeRecord("t3", keyPair, "Bygone Effigy + Byrdonis", "CCC333"));

            var q1x = store.QueryMatchingTrials(snap, key1x, StateMatchScope.ExactState);
            var q2x = store.QueryMatchingTrials(snap, key2x, StateMatchScope.ExactState);
            var qPair = store.QueryMatchingTrials(snap, keyPair, StateMatchScope.ExactState);
            expect(q1x.Count == 1 && q1x[0].Trial.TrialId == "t1", "StateTrialStore 1x query returns only 1x trial");
            expect(q2x.Count == 1 && q2x[0].Trial.TrialId == "t2", "StateTrialStore 2x query returns only 2x trial");
            expect(qPair.Count == 1 && qPair[0].Trial.TrialId == "t3", "StateTrialStore multi-elite query returns only matching pair trial");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}

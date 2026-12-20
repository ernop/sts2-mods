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
        TestActCoverage(expect);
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

    private static void TestActCoverage(Action<bool, string> expect)
    {
        string[][] acts =
        {
            new[] { "BYGONE_EFFIGY_ELITE", "BYRDONIS_ELITE", "PHROG_PARASITE_ELITE" },
            new[] { "PHANTASMAL_GARDENERS_ELITE", "SKULKING_COLONY_ELITE", "TERROR_EEL_ELITE" },
            new[] { "DECIMILLIPEDE_ELITE", "ENTOMANCER_ELITE", "INFESTED_PRISMS_ELITE" },
            new[] { "KNIGHTS_ELITE", "MECHA_KNIGHT_ELITE", "SOUL_NEXUS_ELITE" },
        };
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string[] act in acts)
        {
            var targets = SpecialFightLogic.BuildMultiEliteSpecs(act.Select(id => new EliteEntrySpec(id, id)).ToArray());
            expect(targets.Count(t => t.EncounterIds.Count == 2) == 3 &&
                targets.Count(t => t.EncounterIds.Count == 3) == 1, $"Incomplete combinations for {act[0]}");
            foreach (var target in targets)
            foreach (decimal mult in SpecialFightLogic.HpMultipliers)
            {
                var ids = target.EncounterIds;
                string key = SpecialFightLogic.BuildEncounterKey(ids, mult);
                var parsed = SpecialFightLogic.ParseEncounterKey(key);
                expect(keys.Add(key) && parsed.HpMultiplier == mult && parsed.IsMultiElite &&
                    parsed.EncounterIds.SequenceEqual(ids.OrderBy(x => x, StringComparer.Ordinal)) &&
                    key == SpecialFightLogic.BuildEncounterKey(ids.Reverse().ToArray(), mult),
                    $"Distinct, order-independent encounter and HP key for {key}");
            }
        }

        void Reject<T>(Action action, string why) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            expect(false, why);
        }
        Reject<ArgumentException>(() => SpecialFightLogic.BuildEncounterKey(new[] { "A", "A" }, 1m), "Duplicate elite");
        Reject<ArgumentException>(() => SpecialFightLogic.BuildEncounterKey(new[] { "", "A" }, 1m), "Partial target");
        Reject<ArgumentException>(() => SpecialFightLogic.BuildEncounterKey(new[] { "A+B" }, 1m), "Reserved separator");
        Reject<ArgumentOutOfRangeException>(() => SpecialFightLogic.ScaleHp(15, 4m), "Unsupported multiplier");
        Reject<FormatException>(() => SpecialFightLogic.ParseEncounterKey("A@HP_7X"), "Invalid HP suffix");
        Reject<FormatException>(() => SpecialFightLogic.ParseEncounterKey("MULTI_ELITE:B+A"), "Unsorted key");
        Reject<FormatException>(() => SpecialFightLogic.ParseEncounterKey("MULTI_ELITE:A+A"), "Duplicate multi-elite key");
        Reject<FormatException>(() => SpecialFightLogic.ParseEncounterKey("MULTI_ELITE:A+"), "Trailing separator key");
        Reject<FormatException>(() => SpecialFightLogic.ParseEncounterKey("A+B"), "Unprefixed plus key");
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

        Dictionary<string, LayoutPoint> pos = SpecialFightLogic.ComputeMultiEliteLayout(overgrowthAll3, cameraScaling: 0.80f).Positions;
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

        var wide = overgrowthAll3.Select(g => g with
        {
            Members = g.Members.Select(m => m with { Width = m.Width * 2f }).ToArray()
        }).Reverse().ToArray();
        MultiEliteLayout fit = SpecialFightLogic.ComputeMultiEliteLayout(wide, 0.8f);
        expect(fit.CameraScale > 0 && fit.CameraScale < 0.8f &&
            (fit.Positions["tm_extra_0"].X + 220f) * fit.CameraScale <= 945.01f &&
            fit.Positions["wriggler1"].X - 200f >= 119.99f &&
            fit.Positions["wriggler4"].X + 200f < fit.Positions["tm_extra_1"].X - 210f,
            "Wide formations fit the scene with room on both sides for later summons");
        expect(fit.Positions["wriggler2"].Y == fit.Positions["phrog"].Y - 20f,
            "Native vertical marker offsets survive camera fitting");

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

        Dictionary<string, LayoutPoint> hivePos = SpecialFightLogic.ComputeMultiEliteLayout(hiveAll3, cameraScaling: 0.80f).Positions;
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

        var baseline = sim2x with { OriginStateId = snap.StateId, OriginGold = snap.Gold, BeforeChoiceHp = snap.CurrentHp };
        var changed = baseline with { AltSeed = "OTHER", EffectiveStateId = "changed" };
        var history = new[] { sim1x, simPair, baseline, changed, baseline with { StartGold = 98 },
            baseline with { StartHp = 69 }, baseline with { StartMaxHp = 81 } };
        expect(TrialComparison.ForStateAcrossMultipliers(history, key1x, snap).SequenceEqual(new[] { sim1x, baseline }),
            "Refight capture preserves scaled attempts only from the same encounter and starting state");
        expect(TrialComparison.ForState(history, key2x, snap).SequenceEqual(new[] { baseline }),
            "A selected multiplier has its own exact comparison");
        var current = TrialComparison.ForDecision(history, snap, 70, currentDeckOnly: true);
        expect(current.SequenceEqual(new[] { baseline }) && TrialComparison.LastPractice(current) == baseline,
            "Other Fights excludes hidden deck, gold and HP changes from results and seed reuse");
        expect(TrialComparison.ForDecision(history, snap, 70).Contains(changed),
            "Compare Last Pick still includes the changed deck");
        var overrideState = StateSnapshotHasher.PreviewMutatedState(snap, overrideHp: 65);
        var overridden = baseline with { BeforeChoiceHp = 65, StartHp = 65, EffectiveStateId = overrideState.StateId };
        expect(TrialComparison.ForDecision(history.Append(overridden), snap, 65, true).Single() == overridden,
            "Current deck with an HP override matches its measured result");
        var replay = baseline with { SourceKind = TrialSourceKind.PostFightSameSeed, AltSeed = real1x.AltSeed };
        expect(TrialComparison.LastPractice(new[] { baseline, real1x, replay }) == baseline &&
            TrialComparison.Scored(new[] { replay }).Count == 0, "Original seed never becomes a fresh observation or practice seed");
        expect(PostCombatDebriefLogic.Build(real1x, new[] { sim2x, simPair }, key1x).MatchingSims.Count == 0,
            "Scaled and combined trials alone leave the real debrief unpaired");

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
            store.RecordTrial(snap, MakeRecord("t4", key2x, "Byrdonis (2× HP)", "AAA111"));
            store.ReloadFromDisk();
            var restored = store.QueryMatchingTrials(snap, key2x, StateMatchScope.ExactState)
                .Select(m => StateTrialStore.ToSandboxRunSummary(m)).ToList();
            var reused = restored.Single(s => s.TrialId == "t4");
            expect(reused.ParentTrialId == "t1" && reused.IsReplay &&
                TrialComparison.Scored(restored).Single().TrialId == "t2",
                "Reusing a 1x seed at 2x retains its parent after reload and cannot inflate 2x statistics");
            expect(store.QueryMatchingTrials(snap with { Gold = 98 }, key2x, StateMatchScope.ExactState).Count == 0,
                "ExactState excludes scaled attempts with different starting gold");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}

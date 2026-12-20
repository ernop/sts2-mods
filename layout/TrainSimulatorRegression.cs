using System;
using System.Collections.Generic;
using System.Linq;
using TrainMode.Core;

internal static class TrainSimulatorRegression
{
    internal static void RunAll(Action<bool, string> expect)
    {
        static ActTargets Act(string id) => new(id, id,
            new[] { "A", "B", "C" }.Select(e => new EliteEntrySpec(id + e, e)).ToList(),
            new[] { new EliteEntrySpec(id + "1", "First"), new EliteEntrySpec(id + "2", "Second") });
        static EncounterProbability Chance(string id, double p) => new(id, id, p, false, false);
        var acts = new[] { "Overgrowth", "Underdocks", "Hive", "Glory" }.Select(Act).ToArray();
        foreach (var here in acts)
        {
            var rows = TargetCatalogBuilder.Build(here, acts.Except(new[] { here }),
                new[] { Chance("no", 0), Chance("less", 0.2), Chance("more", 0.8) },
                new[] { Chance(here.Id + "A", 0.4), Chance(here.Id + "C", 0.6) },
                new HashSet<string> { here.Id + "B" }, here.Bosses, false).ToList();
            expect(rows[0].Label == "Random Legal Hallway" && rows[1].Ids.Single() == "more" &&
                rows[2].Chance == 0.2 && rows.All(r => !r.Ids.Contains("no")), "Legal hallway order and exclusions");
            expect(rows[3].Label == "Random Legal Elite" && rows[4].Chance == 0.6 && rows[5].Chance == 0.4 &&
                rows[6].Label.EndsWith("already fought", StringComparison.Ordinal) &&
                rows[7].Ids.Single() == here.Bosses[0].Id && rows[8].Ids.Single() == here.Bosses[1].Id &&
                rows.Skip(9).All(r => r.Fantasy), "Elites, fought entries and both bosses precede fantasy fights");
            foreach (var act in acts)
            {
                var fantasy = rows.Where(r => r.Fantasy && act.Id == r.ActId).ToList();
                expect(fantasy.Count(r => r.Ids.Count == 2) == 3 &&
                    fantasy.Single(r => r.Ids.Count == 3).Ids.ToHashSet().SetEquals(act.Elites.Select(e => e.Id)) &&
                    fantasy.Count(r => r.Ids.Count == 1) == (act == here ? 0 : 5),
                    $"{here.Id} has complete {act.Id} fantasy fights without mixing acts");
            }
        }
        var one = TargetCatalogBuilder.Build(acts[0], Array.Empty<ActTargets>(), new[] { Chance("one", 1) },
            Array.Empty<EncounterProbability>(), new HashSet<string>(), acts[0].Bosses, false).First();
        expect(one.Pool == null && one.Chance == 1, "Single legal target has no random duplicate");
        var finished = acts[2] with { Hallways = new[] { new EliteEntrySpec("hall", "Hall") } };
        var past = TargetCatalogBuilder.Build(finished, acts.Take(2), new[] { Chance("one", 1) },
            Array.Empty<EncounterProbability>(), new HashSet<string>(), Array.Empty<EliteEntrySpec>(), true).ToList();
        expect(past.All(t => t.Chance == null) && past.Any(t => t.Section == "Act Hallways") &&
            past.Count(t => t.Section == "Act Bosses") == 2,
            "Finished runs do not invent next encounter odds or a known rolled boss");

        expect(EndingStats.LastActIndex(new[] { 15, 12, 0 }, 3) == 1 &&
            EndingStats.LastActIndex(new[] { 15, 15, 1 }, 3) == 2 &&
            EndingStats.LastActIndex(Array.Empty<int>(), 3) == 0,
            "Run history uses the last visited act, including an empty act and a pre-floor abandonment");
        var ending = new[] { new EndingStats(21, 12, 48, 80), new EndingStats(42, -3, 66, 122) };
        expect(EndingStats.Select(ending, 42) is { StartingHp: 66, Gold: 122, Hp: -3 } &&
            EndingStats.Select(ending, 21).StartingHp == 12 && (ending[0] with { Hp = 0 }).StartingHp == 48,
            "The selected player supplies ending HP and gold. Only defeats default to max HP");
        var version = new GameVersionStamp("1", "", "", "", 1, new List<ModStamp>(), "");
        StateSnapshot Snapshot(params PotionStamp[] belt) => StateSnapshotHasher.CreateWithHashes(
            version, "IRONCLAD", 0, "Standard", null, 40, 80, 3, 0, 3, null, null, belt) with { Gold = 71 };
        var original = Snapshot();
        var adjusted = Snapshot(new PotionStamp("FIRE", 0));
        string key = TrialComparison.PotionKey(new[] { "FIRE" });
        var baseline = new SandboxRunSummary("A", "Choice", "Boss", SandboxOutcome.Victory, 1, 40, 80, 40, 40,
            80, 0, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), "",
            EncounterId: "BOSS", OriginStateId: original.StateId, OriginGold: 71, BeforeChoiceHp: 40,
            EffectiveStateId: original.StateId, StartGold: 71);
        var trial = baseline with { TestPotionKey = key, EffectiveStateId = adjusted.StateId,
            EffectiveDeckRelicHash = adjusted.DeckRelicHash };
        var swapped = trial with { EffectiveDeckRelicHash = "swapped" };
        var consumed = baseline with { TestPotionKey = key };
        var trials = new[] { trial, baseline, swapped };
        expect(adjusted.StateId != original.StateId && TrialComparison.Key(baseline) != TrialComparison.Key(
                baseline with { TestPotionKey = key }) && key != TrialComparison.PotionKey(new[] { "FIRE", "FIRE" }) &&
            TrialComparison.ForState(new[] { baseline, consumed }, "BOSS", original).Single() == baseline &&
            TrialComparison.ForDecision(trials, original, 40).Single() == baseline &&
            TrialComparison.ForDecision(trials, original, 40, true, key).Single() == trial,
            "Potion-adjusted state, provenance, duplicates and baseline remain distinct");
    }
}

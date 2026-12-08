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

        Console.WriteLine("  grab-bag pools, unknown odds, multi-hop Monte Carlo, alt-seed uniqueness, and percent formatting: ok");
    }
}

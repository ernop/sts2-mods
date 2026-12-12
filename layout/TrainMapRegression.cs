using System;
using System.Collections.Generic;
using System.Linq;
using TrainMode.Core;

internal static class TrainMapRegression
{
    private static bool Near(double x, double expected) => Math.Abs(x - expected) < 0.000001;
    private static MapPathStep Step(string type, bool allShops = false) =>
        new() { MapPointType = type, AllChildrenAreShop = allShops };
    private static EncounterSpec Encounter(string id, bool weak = false) =>
        new(id, id, new HashSet<string>(), weak);

    public static void RunAll(Action<bool, string> expect)
    {
        var fresh = PublicDistributionMath.CardRollOdds(0.03f, 0.37f, -0.05f);
        expect(Near(fresh.Rare, 0) && Near(fresh.Uncommon, 0.35) && Near(fresh.Common, 0.65),
            "Fresh regular reward uses the raw negative threshold before clipping");
        var shop = PublicDistributionMath.CardRollOdds(0.09f, 0.37f, -0.05f);
        expect(Near(shop.Rare, 0.04) && Near(shop.Uncommon, 0.37) && Near(shop.Common, 0.59),
            "Initial shop class card roll includes the current rarity offset");
        var high = PublicDistributionMath.CardRollOdds(0.3f, 0.4f, 0.4f);
        expect(Near(high.Rare, 0.7) && Near(high.Uncommon, 0.3) && Near(high.Common, 0),
            "Clipping at the upper threshold preserves total probability");

        var edges = new Dictionary<int, int[]>
        {
            [1] = new[] { 3, 4, 5 }, [2] = new[] { 5 }, [3] = new[] { 6 },
            [4] = new[] { 6 }, [5] = new[] { 6 }, [6] = Array.Empty<int>(),
        };
        MapRouteSample Routes(int target, int budget) => PublicDistributionMath.SampleRoutes(
            new[] { 1, 2 }, n => n == target, n => edges[n], n => new MapPathStep { NodeKey = n.ToString() }, budget);
        expect(Routes(7, 10).Paths.Count == 0, "Unreachable nodes have no invented path from act start");
        var next = Routes(1, 10);
        expect(next.TotalRoutes == 1 && next.Paths[0].Count == 0, "Immediate target has no intermediate rooms");
        var all = Routes(6, 10);
        expect(all.TotalRoutes == 4 && all.Paths.All(p => p.Count == 2), "Merged routes counted without target");
        var sampled = PublicDistributionMath.SampleRoutes(
            Enumerable.Range(1, 2000), n => n == 2001, n => new[] { 2001 },
            n => new MapPathStep { NodeKey = n.ToString() }, 1000);
        var sampledIds = sampled.Paths.Select(p => int.Parse(p[0].NodeKey)).ToHashSet();
        expect(sampled.TotalRoutes == 2000 && sampledIds.Count == 1000 &&
            sampledIds.Any(id => id > 1900) && sampledIds.Any(id => id < 100) &&
            sampledIds.Any(id => id % 2 == 0) && sampledIds.Any(id => id % 2 != 0),
            "A constrained route budget samples distinct routes without DFS prefix or stride bias");

        var unknown = Step("Unknown");
        var fight = Step("Monster");
        var rest = Step("RestSite");
        var elite = Step("Elite");
        var weak = new[] { Encounter("Nibbits", true), Encounter("Slimes", true), Encounter("Beetle", true) };
        var hard = new[] { Encounter("Inklets"), Encounter("Mawler") };
        var elites = new[] { Encounter("Byrdonis"), Encounter("Phrog") };
        var scripted = new[] { "Nibbits", "Slimes", "Beetle", "Inklets", "Mawler" };
        var scriptedElites = new[] { "Byrdonis", "Phrog" };
        var standardTypes = new HashSet<string> { "Event", "Monster", "Elite", "Treasure", "Shop" };
        MultiHopEstimate Forecast(MapPathStep[][] paths, MapPathStep target, bool firstRun = false,
            UnknownRollRules? rules = null, int trials = 100, float monsterOdds = 0.1f,
            float eliteOdds = -1f, float shopOdds = 0.03f, string? previous = null) =>
            PublicDistributionMath.SimulateMultiHopDistribution(
                paths, target,
                new PublicEncounterPool(hard, Array.Empty<string>(), scripted, weak, 3),
                new PublicEncounterPool(elites, Array.Empty<string>(), scriptedElites),
                new PublicRoomState(monsterOdds, eliteOdds, 0.02f, shopOdds, firstRun, 0, previous == "Shop"),
                rules ?? new UnknownRollRules(-1, 0.1f, -1, 0.02f, 0.03f, (_, _) => standardTypes),
                trials, seed: 12345UL);

        var tutorial = Forecast(new[] { new[] { unknown, fight, unknown, elite, unknown, fight } }, unknown, true);
        var fourth = tutorial.ExpectedRoomTypeOdds;
        expect(Near(fourth.Event, 0.85) && Near(fourth.Monster, 0.1) && Near(fourth.Shop, 0.03) && Near(fourth.Treasure, 0.02),
            "First three forced question marks leave the fourth roll at base odds");
        expect(tutorial.ExpectedMonsterDistribution.Single().Id == "Inklets",
            "Scripted first-run order crosses from weak to regular after the third fight");
        expect(Forecast(new[] { new[] { elite } }, elite, true).ExpectedEliteDistribution.Single().Id == "Phrog",
            "First-run second elite respects the tutorial order");
        expect(Forecast(new[] { Array.Empty<MapPathStep>() }, fight, true).ExpectedMonsterDistribution.Single().Id == "Nibbits",
            "Scripted first hallway gives Nibbits with certainty");

        var shopStep = Step("Shop");
        var blocked = Forecast(new[] { new[] { Step("Unknown", true), shopStep, rest } }, unknown);
        var mixed = Forecast(new[] { new[] { unknown, shopStep, rest } }, unknown);
        expect(Near(blocked.ExpectedRoomTypeOdds.Shop, 0.03) && mixed.ExpectedRoomTypeOdds.Shop > 0.05,
            "Only an all-shop exit bans shops at an intermediate question mark");
        expect(Near(Forecast(new[] { Array.Empty<MapPathStep>() }, unknown, previous: "Shop").ExpectedRoomTypeOdds.Shop, 0),
            "A previous shop blocks another immediately");
        expect(Near(Forecast(new[] { new[] { rest } }, Step("Unknown", true)).ExpectedRoomTypeOdds.Shop, 0),
            "All-shop exits block a shop at the target");

        var restricted = new HashSet<string> { "Event", "Treasure", "Shop" };
        var quest = new UnknownRollRules(-1, 0.1f, -1, 0.02f, 0.03f, (prior, _) => prior == 0 ? restricted : standardTypes);
        var expiring = Forecast(new[] { new[] { unknown } }, unknown, rules: quest);
        expect(Near(expiring.ExpectedRoomTypeOdds.Monster, 0.1),
            "A temporary Dowsing restriction expires without incrementing excluded monster odds");
        var deadly = new UnknownRollRules(0.1f, 0.1f, 0.1f, 0.04f, 0.03f, (_, _) => standardTypes);
        var modified = Forecast(new[] { new[] { unknown } }, unknown, rules: deadly, monsterOdds: 1, eliteOdds: 0.1f);
        expect(Near(modified.ExpectedRoomTypeOdds.Elite, 0.2) && Near(modified.ExpectedRoomTypeOdds.Treasure, 0.06),
            "Deadly Events increases elite odds and doubles treasure growth");

        // One route always fights in the intermediate room, resetting the odds to 10%.
        // The other always rests, retaining the 100% chance at the target.
        var conditional = Forecast(new[] { new[] { unknown }, new[] { rest } }, unknown, trials: 3, monsterOdds: 1);
        expect(Near(conditional.ExpectedRoomTypeOdds.Monster, 0.55),
            "Routes are equally weighted despite an uneven number of simulations");
        var givenFight = conditional.ExpectedMonsterDistribution;
        expect(Near(givenFight.Sum(e => e.Probability), 1)
            && Near(givenFight.Single(e => e.Id == "Nibbits").Probability, 10.0 / 11)
            && Near(givenFight.Single(e => e.Id == "Slimes").Probability, 1.0 / 11),
            "Encounter odds condition on the chance of fighting along each route");

        var partial = PublicDistributionMath.ComputeUnknownRoomTypeOdds(0.1f, -1, 0.02f, 0.03f,
            new HashSet<string>(), false, 0, new HashSet<string> { "Treasure", "Shop" });
        expect(Near(partial.Treasure, 0.97), "Treasure precedes Shop in the game's RoomType enum");
    }
}

using System;
using System.Linq;
using System.Text.RegularExpressions;
using TrainMode.Core;
using TrainMode.Data;

internal static class TrainGuidesRegression
{
    public static void RunAll(Action<bool, string> expect)
    {
        const string opener = "TENDERIZING_GOOP_MOVE";
        const string bite = "BITE_MOVE";
        const string puncture = "PUNCTURE_MOVE";
        var rules = new[]
        {
            new BehaviorRandomRule(bite, 0.5, BehaviorRepeatType.CannotRepeat, 0, 0, 1f),
            new BehaviorRandomRule(puncture, 0.5, BehaviorRepeatType.CanRepeatXTimes, 2, 0, 1f),
        };

        // Exercise the full graph path. The active intent can differ from the last rolled move.
        void HunterKiller(string intent, string expectedBite, string expectedPuncture, params string[] rolls)
        {
            BehaviorGraphNodeInput Move(string id) => new(id, id, "", "", BehaviorNodeKind.Move,
                BehaviorIntentKind.Unknown, "RAND", false, id == opener, id == intent);
            var nodes = new[]
            {
                Move(opener), Move(bite), Move(puncture),
                new BehaviorGraphNodeInput("RAND", "Random", "", "", BehaviorNodeKind.RandomBranch,
                    BehaviorIntentKind.Unknown, "", false, false, false, RandomRules: rules),
            };
            var edges = new[]
            {
                new BehaviorGraphEdgeInput(opener, "RAND", "", false, false),
                new BehaviorGraphEdgeInput("RAND", bite, "", false, true),
                new BehaviorGraphEdgeInput("RAND", puncture, "", false, true),
                new BehaviorGraphEdgeInput(bite, "RAND", "", true, false),
                new BehaviorGraphEdgeInput(puncture, "RAND", "", true, false),
            };
            var layout = MonsterBehaviorGraphLogic.BuildLayout(nodes, edges, rolls.Select(id => new BehaviorHistoryEntry(id)).ToArray());
            var b = layout.Nodes.Single(n => n.Input.Id == bite).Input;
            var p = layout.Nodes.Single(n => n.Input.Id == puncture).Input;
            expect(b.PoolOddsText == expectedBite && p.PoolOddsText == expectedPuncture &&
                   b.IsBlockedNextTurn == (expectedBite == "0%") && p.IsBlockedNextTurn == (expectedPuncture == "0%"),
                $"Hunter Killer {intent} with log [{string.Join(", ", rolls)}] expected {expectedBite}/{expectedPuncture}, got {b.PoolOddsText}/{p.PoolOddsText}");
        }

        HunterKiller(opener, "50%", "50%", opener);
        HunterKiller(puncture, "50%", "50%", opener, puncture);
        HunterKiller(puncture, "100%", "0%", opener, puncture, puncture);
        HunterKiller(bite, "0%", "100%", opener, puncture, puncture, bite);
        HunterKiller(bite, "50%", "50%", opener, puncture); // forced Bite, absent from StateLog

        var fan = new[]
        {
            new BehaviorGraphNodeInput(bite, bite, "", "", BehaviorNodeKind.Move, BehaviorIntentKind.Attack,
                "RAND", false, true, true),
            new BehaviorGraphNodeInput(puncture, puncture, "", "", BehaviorNodeKind.Move, BehaviorIntentKind.Attack,
                bite, false, false, false),
            new BehaviorGraphNodeInput("RAND", "Random", "", "", BehaviorNodeKind.RandomBranch, BehaviorIntentKind.Unknown,
                "", false, false, false, RandomRules: rules),
        };
        var fanEdges = new[]
        {
            new BehaviorGraphEdgeInput(bite, "RAND", "", false, false),
            new BehaviorGraphEdgeInput("RAND", bite, "50%", true, true),
            new BehaviorGraphEdgeInput("RAND", puncture, "50%", false, true),
            new BehaviorGraphEdgeInput(puncture, bite, "", true, false),
        };
        var fanLayout = MonsterBehaviorGraphLogic.BuildLayout(fan, fanEdges, new[] { new BehaviorHistoryEntry(bite) });
        expect(fanLayout.Pools.Count == 0 &&
               fanLayout.Edges.Any(e => e.ToId == bite && e.Label.StartsWith("0%", StringComparison.Ordinal)) &&
               fanLayout.Edges.Any(e => e.ToId == puncture && e.Label.StartsWith("100%", StringComparison.Ordinal)),
            "Uncollapsed random branches apply the same repeat limits on connecting edges");

        BehaviorHistoryEntry[] log = { new(bite), new("GATE", IsMove: false) };
        var repeat = MonsterBehaviorGraphLogic.ComputeLiveRandomOdds(rules, log);
        var cooldown = MonsterBehaviorGraphLogic.ComputeLiveRandomOdds(
            new[] { rules[0] with { Cooldown = 1 }, rules[1] }, log);
        expect(!repeat[bite].IsBlockedNextTurn && cooldown[bite].BlockedReason == "cd 1",
            "Only cooldowns ignore non-move states in StateLog");

        var roles = MonsterPatternLogic.ParsePerTargetBranchConditions(
            GeneratedGuideData.Monsters["Nibbit"].BranchConditions, "INIT_MOVE");
        expect(roles["BUTT_MOVE"] == "Alone" && roles["SLICE_MOVE"] == "Front" && roles["HISS_MOVE"] == "Back",
            "Nibbit first moves distinguish solo, front and back roles");

        string Choices(string name) => string.Join(" | ", GeneratedGuideData.Events[name].OptionSummaries);
        string rest = Choices("UnrestSite");
        expect(rest.Contains("all missing HP") && rest.Contains("Poor Sleep") && rest.Contains("Max HP -8"),
            "Unrest Site covers full healing, the curse and the alternative max HP cost");
        expect(Choices("ThisOrThat").Contains("Take 6 damage, Gold +41–68") &&
               Choices("DenseVegetation").Contains("Take 8 damage, Gold +61–99"),
            "Random gold ranges exclude the NextInt upper bound");
        expect(Choices("SunkenTreasury").Contains("Gold +52–67") &&
               Choices("LostWisp").Contains("Gold +45–75") && Choices("LuminousChoir").Contains("Gold -100–149"),
            "Additive and subtractive random amounts update base gold ranges");
        expect(Choices("SpiralingWhirlpool").Contains("33% of max HP") &&
               Choices("WuppyInTrouble").Contains("5% of current HP"),
            "Variable event amounts show the correct HP basis");
        foreach (var guide in GeneratedGuideData.Events.Values)
        {
            string text = guide.IsAllowedSummary + " " + Choices(guide.ClassName);
            expect(!Regex.IsMatch(text, @"(?:Heal |Take |Gold [+-]|Max HP [+-])0\b|DynamicVars|base\.|runState\.|=>|\.CurrentHp|\.MaxHp"),
                $"No zero placeholders or raw code in {guide.ClassName} guide");
        }
    }
}

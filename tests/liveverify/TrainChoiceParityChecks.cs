using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

namespace LiveVerify;

internal static class TrainChoiceParityChecks
{
    internal static async Task RunAsync(
        LiveVerifyContext ctx, RunManager rm, RunState state, Assembly trainModeAsm, Func<bool> isSandbox)
    {
        if (rm.ShouldSave || isSandbox() || state.Players.Count != 1)
            throw new InvalidOperationException("Choice checks require the disposable single-player test run.");

        string baseline = LiveVerifyContext.SnapshotGameStateJson(rm);
        var player = LocalContext.GetMe(state)!;
        int expectedMaxHp = player.Creature.MaxHp + 5;
        int expectedHp = 1 + (int)HealRestSiteOption.GetHealAmount(player) + 5;
        int expectedGold = player.Gold - 40;
        var copies = player.Deck.Cards.Select((card, index) => (card, index))
            .Where(x => x.card.IsUpgradable)
            .GroupBy(x => x.card.Id)
            .First(group => group.Count() >= 2).Take(2).ToArray();

        Type SandboxType(string name) => trainModeAsm.GetType($"TrainMode.Sandbox.{name}", throwOnError: true)!;
        Type mutation = SandboxType("HypotheticalMutation");
        Type kind = SandboxType("HypotheticalMutationKind");
        object Choice(string action, RelicModel? relic = null, int? cost = null, int index = -1)
        {
            object item = Activator.CreateInstance(mutation, new object?[]
            {
                Enum.Parse(kind, action), action, index >= 0 ? player.Deck.Cards[index] : null,
                false, index, relic, null, cost.HasValue ? 20 : 0,
            })!;
            mutation.GetProperty("MerchantBaseCost")!.SetValue(item, cost);
            return item;
        }

        // Membership Card must affect the next purchase, and its odd price rounds down.
        Array choices = Array.CreateInstance(mutation, 6);
        choices.SetValue(Choice("ObtainRelic", ModelDb.Relic<MawBank>()), 0);
        choices.SetValue(Choice("ObtainRelic", ModelDb.Relic<StoneHumidifier>()), 1);
        choices.SetValue(Choice("ObtainRelic", ModelDb.Relic<MembershipCard>(), cost: 20), 2);
        choices.SetValue(Choice("ObtainRelic", ModelDb.Relic<PotionBelt>(), cost: 41), 3);
        choices.SetValue(Choice("UpgradeDeckCard", index: copies[1].index), 4);
        choices.SetValue(Choice("Rest"), 5);

        Type scenarioType = SandboxType("SandboxScenario");
        object scenario = Activator.CreateInstance(scenarioType)!;
        void Set(string property, object value) => scenarioType.GetProperty(property)!.SetValue(scenario, value);
        Set("CanonicalEncounter", state.Act.CanonicalInstance.AllWeakEncounters.First().CanonicalInstance);
        Set("AltSeed", "LIVECHOICE1");
        Set("IsWhatIf", true);
        Set("CandidateLabel", "Choice parity");
        Set("OverrideStartHp", 1);
        Set("Mutations", choices);

        ctx.LogInfo("TrainingMode: Checking shop order, purchase hooks, duplicate smith target and rest effects");
        var run = SandboxType("DetachedSandboxRunner").GetMethod("RunAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        var task = (Task)run.Invoke(null, new[] { scenario })!;
        if (!await ctx.WaitUntilAsync(() => task.IsCompleted || (isSandbox() && CombatManager.Instance.IsInProgress),
                12000, "Choice sandbox to start"))
            return;
        if (!task.IsCompleted)
        {
            await LiveVerifyContext.AwaitFrames(NRun.Instance!, 3);
            var test = LocalContext.GetMe(rm.DebugOnlyGetState()!)!;
            ctx.Assert(!ReferenceEquals(player, test) && test.Gold == expectedGold &&
                test.Relics.OfType<MawBank>().Any(r => r.HasItemBeenBought) &&
                test.PotionSlots.Count == player.PotionSlots.Count + 2,
                $"Shop order, price or purchase hooks diverged. Expected {expectedGold}g, got {test.Gold}g");
            ctx.Assert(test.Creature.CurrentHp == expectedHp && test.Creature.MaxHp == expectedMaxHp,
                $"Rest after HP override expected {expectedHp}/{expectedMaxHp}, got {test.Creature.CurrentHp}/{test.Creature.MaxHp}");
            ctx.Assert(test.Deck.Cards[copies[0].index].CurrentUpgradeLevel == copies[0].card.CurrentUpgradeLevel &&
                test.Deck.Cards[copies[1].index].CurrentUpgradeLevel == copies[1].card.CurrentUpgradeLevel + 1,
                "Smith did not upgrade exactly the selected second copy");
            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeEndSandboxButton"),
                "TrainModeEndSandboxButton (choice checks)");
        }
        else
        {
            ctx.Fail("Choice sandbox ended before combat began");
        }
        if (!await ctx.WaitUntilAsync(() => task.IsCompleted, 10000, "Choice sandbox to finish")) return;
        await task;
        ctx.AssertGameStateUnchanged(rm, baseline, "Shop, smith and rest checks");
    }
}

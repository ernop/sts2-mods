using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Save;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Unlocks;

namespace LiveVerify;

internal static class TrainSimulatorChecks
{
    private static Button? Find(Node parent, string name) => LiveVerifyContext.FindVisibleButtonByName(parent, name);

    internal static void PickCard(LiveVerifyContext ctx, Control panel, int index, CardModel? live = null)
    {
        var holder = LiveVerifyContext.FindControlByName(panel, $"TrainModeRewardHolder_{index}") as NGridCardHolder;
        if (!ctx.Assert(holder?.CardNode != null && holder.IsVisibleInTree(), "Native reward holder missing")) return;
        ctx.Assert(holder!.Scale.X >= holder.SmallScale.X && !ReferenceEquals(holder.CardNode!.Model, live),
            "Reward card was reduced or shares the live reward model");
        holder.EmitSignal(NCardHolder.SignalName.Pressed, holder);
    }

    internal static Action VerifyReward(LiveVerifyContext ctx, Control panel, CardModel[] offers)
    {
        var holders = panel.FindChildren("TrainModeRewardHolder_*", "Control", true, false)
            .OfType<NGridCardHolder>().ToArray();
        var skip = Find(panel, $"TrainModeWhatIfCandidateBtn_{offers.Length}")!;
        ctx.Assert(holders.Length == offers.Length && holders.All(h => h.GlobalPosition.Y < skip.GlobalPosition.Y) &&
            Math.Abs(skip.GetGlobalRect().GetCenter().X - panel.GetGlobalRect().GetCenter().X) < skip.Size.X / 2,
            "Native card row or centered Skip missing");
        ctx.ClickButton(skip, "Skip all reward cards");
        ctx.Assert(skip.ButtonPressed, "Skip did not select the baseline");
        for (int i = offers.Length - 1; i >= 0; i--) PickCard(ctx, panel, i, offers[i]);
        ctx.Assert(!skip.ButtonPressed, "A card and Skip remained selected together");
        return () => ctx.Assert(holders.All(h => h.GetParent() == null && h.CardNode == null),
            "A closed simulator kept a pooled reward holder or NCard");
    }

    internal static Button[] OpenTargets(LiveVerifyContext ctx, Control panel)
    {
        ctx.ClickButton(Find(panel, "TrainModeWhatIfTargetSelect"), "Open target picker");
        return panel.FindChildren("TrainModeTargetRow_*", "Button", true, false).OfType<Button>().ToArray();
    }

    internal static async Task VerifyResultsJumpAsync(LiveVerifyContext ctx, Control panel)
    {
        // The headless viewport can be square, fitting the entire history and hiding the shortcut.
        // Exercise the same scroll boundary as the game's 1920 × 1080 layout.
        float bottom = panel.OffsetBottom;
        float excess = panel.GetGlobalRect().End.Y - 1080f;
        if (excess > 0)
        {
            panel.OffsetBottom -= excess;
            await LiveVerifyContext.AwaitFrames(panel, 4);
        }
        try
        {
            await CheckRewardLayoutAsync(ctx, panel);
        }
        finally
        {
            panel.OffsetBottom = bottom;
        }
    }

    private static async Task CheckRewardLayoutAsync(LiveVerifyContext ctx, Control panel)
    {
        var latest = (Label)LiveVerifyContext.FindControlByName(panel, "TrainModeLatestResult")!;
        var title = (Label)LiveVerifyContext.FindControlByName(panel, "TrainModeTargetSectionTitle")!;
        var scroll = (ScrollContainer)LiveVerifyContext.FindControlByName(panel, "TrainModeSimulatorScroll")!;
        var jump = Find(panel, "TrainModeResultsJump");
        var start = latest.GetGlobalRect();
        var practice = Find(panel, "TrainModeWhatIfSimFresh")!;
        var adjustments = LiveVerifyContext.FindControlByName(panel, "TrainModeStateAdjustments")!;
        var view = scroll.GetGlobalRect();
        ctx.LogInfo($"Reward viewport {view.Size}, launch {practice.GetGlobalRect()}, adjustments {adjustments.GetGlobalRect()}, header result {start}");
        ctx.Assert(view.Encloses(practice.GetGlobalRect()) && view.Encloses(adjustments.GetGlobalRect()),
            "Reward choices displaced the fight or starting controls below the visible area");
        ctx.Assert(latest.Text.Contains("Stopped", StringComparison.Ordinal) &&
            latest.Text.Contains(title.Text, StringComparison.Ordinal) && start.HasArea() &&
            panel.GetGlobalRect().Encloses(start) && start.End.Y <= scroll.GlobalPosition.Y,
            $"Latest result missing or outside the fixed header: {latest.Text}, {start}");
        if (!ctx.Assert(scroll.GetVScrollBar().MaxValue > scroll.GetVScrollBar().Page && jump != null,
                "Multi-target history did not offer a Results shortcut at gameplay height")) return;
        if (!ctx.ClickButton(jump, "Results from card rewards")) return;
        await LiveVerifyContext.AwaitFrames(panel, 2);
        ctx.Assert(scroll.GetGlobalRect().Encloses(title.GetGlobalRect()) && jump!.Text == "Setup" &&
            latest.GetGlobalRect() == start, "Latest target was offscreen or the result moved with the cards");
        ctx.SaveDebugScreenshot(panel, "simulator_results");
        ctx.ClickButton(jump, "Return to setup");
        await LiveVerifyContext.AwaitFrames(panel, 2);
        if (ctx.Assert(scroll.ScrollVertical == 0 && jump!.Text == "Results", "Setup did not return to the choices"))
            ctx.LogInfo("Reward simulator navigated from setup to results and back");
        await CheckRewardEvidenceAsync(ctx, panel);
    }

    private static async Task CheckRewardEvidenceAsync(LiveVerifyContext ctx, Control panel)
    {
        Control Get(string name) => LiveVerifyContext.FindControlByName(panel, name)!;
        Label Evidence(int index) => (Label)Get($"TrainModeRewardEvidence_{index}");
        int skipIndex = panel.FindChildren("TrainModeRewardHolder_*", "Control", true, false).Count;
        var first = Evidence(0);
        var skip = Evidence(skipIndex);
        ctx.Assert(first.IsVisibleInTree() && first.Text == "1 stopped" && skip.Text == "Untested",
            $"Card results mixed opponents or options: {first.Text} / {skip.Text}");
        var enemyHp = (OptionButton)Get("TrainModeWhatIfEnemyHpSelect");
        void SetMultiplier(int index)
        {
            enemyHp.Select(index);
            enemyHp.EmitSignal(OptionButton.SignalName.ItemSelected, index);
        }
        SetMultiplier(1);
        ctx.Assert(!first.Visible, "Enemy HP change retained evidence for the old fight");
        SetMultiplier(0);
        ctx.Assert(first.Visible && first.Text == "1 stopped", "Enemy HP reset lost evidence");
        ctx.ClickButton(Find(panel, "TrainModeHpStep-1"), "Different starting HP");
        ctx.Assert(!first.Visible, "Starting HP change retained evidence for the old setup");
        ctx.ClickButton(Find(panel, "TrainModeHpReset"), "Original starting HP");
        ctx.Assert(first.Visible, "HP reset did not restore evidence");
        ctx.ClickButton(Find(panel, $"TrainModeWhatIfCandidateBtn_{skipIndex}"), "Skip baseline");
        foreach (bool replay in new[] { true, false })
        {
            string name = replay ? "TrainModeWhatIfSimReplay" : "TrainModeWhatIfSimFresh";
            if (!ctx.ClickButton(Find(panel, name), name)) return;
            if (!await ctx.WaitUntilAsync(() => CombatManager.Instance.IsInProgress &&
                NCombatRoom.Instance?.Ui.EndTurnButton?.IsEnabled == true, 20000, "reward comparison turn")) return;
            if (!ctx.Assert(!RunManager.Instance.ShouldSave, "Reward test requires a private run")) return;
            var combat = CombatManager.Instance.DebugOnlyGetState()!;
            await CreatureCmd.Kill(combat.Enemies.Where(e => e.IsAlive).ToList(), force: true);
            await CombatManager.Instance.CheckWinCondition();
            if (!await ctx.WaitUntilAsync(() => NOverlayStack.Instance?.Peek() == (IOverlayScreen)panel &&
                Find(panel, name)?.Disabled == false, 20000, "completed reward comparison")) return;
            await LiveVerifyContext.AwaitFrames(panel, 3);
            ctx.Assert(first.Text == "1 stopped" && skip.IsVisibleInTree() &&
                (replay ? skip.Text == "1 replayed" : skip.Text.Contains("1/1 fresh wins") &&
                    skip.Text.Contains("HP/win") && skip.TooltipText.Contains("1 replayed")),
                $"Reward denominator or attribution changed: {first.Text} / {skip.Text}");
        }
        var view = Get("TrainModeSimulatorScroll").GetGlobalRect();
        ctx.Assert(view.Encloses(skip.GetGlobalRect()) && view.Encloses(first.GetGlobalRect()) &&
            view.Encloses(Get("TrainModeStateAdjustments").GetGlobalRect()),
            "Reward evidence displaced controls or scrolled offscreen after the fight");
        ctx.LogInfo($"Reward evidence after a stop, a replay and a fresh win: {first.Text} / {skip.Text}");
    }

    internal static void CheckPortrait(LiveVerifyContext ctx, Control frame)
    {
        ctx.Assert(frame.Size.X >= 160 && frame.Size.Y >= 104, "Selected portrait too small");
        var visuals = frame.FindChildren("*", "Node2D", true, false).OfType<NCreatureVisuals>().ToList();
        ctx.Assert(visuals.Count > 0, "Portrait missing creature visuals");
        foreach (var visual in visuals)
        {
            var box = visual.Bounds.GetGlobalRect();
            ctx.Assert(frame.GetGlobalRect().Grow(1).Encloses(box) && box.HasArea(),
                $"Portrait clipped {visual.Name}: {box} in {frame.GetGlobalRect()}");
        }
    }

    internal static async Task VerifyMapAsync(LiveVerifyContext ctx, NMapScreen map)
    {
        var rm = RunManager.Instance;
        var me = LocalContext.GetMe(rm.DebugOnlyGetState())!;
        string before = LiveVerifyContext.SnapshotGameStateJson(rm);
        bool travel = map.IsTravelEnabled;
        if (!ctx.ClickButton(Find(NRun.Instance!.GlobalUi, "TrainModeWhatIfButton"), "Map simulator")) return;
        var panel = NModalContainer.Instance!.OpenModal as Control;
        if (!ctx.Assert(panel?.Name == "TrainModeWhatIfPanel", "Map simulator did not own the modal")) return;
        await LiveVerifyContext.AwaitFrames(panel!, 3);
        ctx.AssertActiveScreen(s => ReferenceEquals(s, panel), "Map simulator above map");
        var startingHp = (Label)LiveVerifyContext.FindControlByName(panel, "TrainModeStartingHp")!;
        string originalHp = startingHp.Text;
        ctx.Assert(Find(panel!, "TrainModeHpStep1")!.Disabled && Find(panel!, "TrainModeHpReset")!.Disabled,
            "Full-health practice enabled an ineffective increase or reset");
        ctx.ClickButton(Find(panel!, "TrainModeHpStep-1"), "Reduce practice HP by one");
        ctx.Assert(startingHp.Text != originalHp && !Find(panel!, "TrainModeHpStep1")!.Disabled,
            "Single HP adjustment did not affect the preview");
        ctx.ClickButton(Find(panel!, "TrainModeHpStep1"), "Restore one HP");
        ctx.Assert(startingHp.Text == originalHp, "Single HP adjustment did not reverse");
        ctx.ClickButton(Find(panel!, "TrainModeHpStep-5"), "Reduce practice HP");
        ctx.ClickButton(Find(panel!, "TrainModeHpReset"), "Reset practice HP");
        ctx.ClickButton(Find(panel!, "TrainModeAddPotion"), "Open potion picker");
        var potionSearch = (LineEdit)LiveVerifyContext.FindControlByName(panel, "TrainModePotionSearch")!;
        var potionEmpty = LiveVerifyContext.FindControlByName(panel, "TrainModePotionEmpty")!;
        var options = panel!.FindChildren("TrainModeTestPotion_*", "Button", true, false).OfType<Button>().ToArray();
        var chosen = options.First(b => options.Count(o => o.Text.Contains(b.Text, StringComparison.CurrentCultureIgnoreCase)) == 1);
        string option = chosen.Name;
        var potion = PotionFactory.GetPotionOptions(me).First(p => $"TrainModeTestPotion_{p.Id.Entry}" == option);
        ctx.Assert(potionSearch.HasFocus(), "Potion search did not receive keyboard focus");
        potionSearch.Text = "NO_SUCH_POTION";
        potionSearch.EmitSignal(LineEdit.SignalName.TextChanged, potionSearch.Text);
        ctx.Assert(potionEmpty.IsVisibleInTree() && options.All(o => !o.IsVisibleInTree()), "Missing no-match potion state");
        potionSearch.Text = $"  {chosen.Text}  ";
        potionSearch.EmitSignal(LineEdit.SignalName.TextChanged, potionSearch.Text);
        potionSearch.EmitSignal(LineEdit.SignalName.TextSubmitted, potionSearch.Text);
        ctx.Assert(!potionSearch.IsVisibleInTree(), "Enter did not select a unique potion");
        ctx.ClickButton(Find(panel!, "TrainModeRemovePotion_0"), "Remove test potion");
        ctx.ClickButton(Find(panel!, "TrainModeAddPotion"), "Reopen potion picker");
        ctx.Assert(potionSearch.Text == "" && !potionEmpty.Visible && options.All(o => o.IsVisibleInTree()),
            "Reopened potion picker retained stale results");
        ctx.ClickButton(Find(panel!, option), "Restore test potion");
        var rows = OpenTargets(ctx, panel!);
        var search = (LineEdit)LiveVerifyContext.FindControlByName(panel, "TrainModeTargetSearch")!;
        var empty = LiveVerifyContext.FindControlByName(panel, "TrainModeTargetEmpty")!;
        void Filter(string text)
        {
            search.Text = text;
            search.EmitSignal(LineEdit.SignalName.TextChanged, text);
        }
        Filter(rm.DebugOnlyGetState()!.Act.Title.GetFormattedText() + " Boss");
        ctx.Assert(rows.Any(r => r.IsVisibleInTree() && r.Text.StartsWith("Act Boss: ", StringComparison.Ordinal)),
            "The current act's boss was missing from act-name search");
        Filter("NO_SUCH_ENCOUNTER");
        await LiveVerifyContext.AwaitFrames(panel!, 2);
        ctx.Assert(empty.IsVisibleInTree() && rows.All(r => !r.IsVisibleInTree()) &&
            panel!.FindChildren("TrainModeTargetImage_*", "Panel", true, false).All(p => p.GetChildCount() == 0),
            "Empty search kept old opponents or portraits");
        Filter("glory ALL   3");
        await LiveVerifyContext.AwaitFrames(panel!, 3);
        var triple = rows.Last(b => b.Text.StartsWith("Multi-Elite (All 3)", StringComparison.Ordinal));
        ctx.Assert(!empty.Visible && triple.IsVisibleInTree() && rows.Count(r => r.IsVisibleInTree()) == 1,
            "Search failed to combine act and fight terms");
        ctx.SaveDebugScreenshot(panel!, "simulator_target_search");
        search.EmitSignal(LineEdit.SignalName.TextSubmitted, search.Text);
        ctx.Assert(!search.IsVisibleInTree() && Find(panel!, "TrainModeWhatIfTargetSelect")!.Text.Contains(triple.Text),
            "Submitting a unique fight did not select it");
        OpenTargets(ctx, panel!);
        ctx.Assert(search.Text == "" && rows.All(r => r.IsVisibleInTree()), "Search persisted across picker opens");
        ctx.ClickButton(triple, "Glory triple");
        ctx.ClickButton(Find(panel!, "TrainModeWhatIfSimFresh"), "Simulate from map");
        if (!await ctx.WaitUntilAsync(() => NRun.Instance?.GlobalUi.MapScreen != map && CombatManager.Instance.IsInProgress,
                20000, "Glory practice from map")) return;
        var run = rm.DebugOnlyGetState()!;
        ctx.Assert(run.Act.Index == 2 && run.Players.Single().Potions.Any(p => p.Id == potion.Id) && !rm.ShouldSave,
            "Wrong cross-act owner, test potion or save flag");
        ctx.AssertNotOccludedAt(NRun.Instance!.GetViewportRect().GetCenter(), NRun.Instance, "Map simulator combat");
        ctx.ClickButton(Find(NRun.Instance, "TrainModeEndSandboxButton"), "End map trial");
        if (!await ctx.WaitUntilAsync(() => NModalContainer.Instance?.OpenModal == (IScreenContext)panel!,
                20000, "Restored map simulator")) return;
        var latest = (Label)LiveVerifyContext.FindControlByName(panel, "TrainModeLatestResult")!;
        string result = latest.Text;
        ctx.ClickButton(Find(panel!, "TrainModeRemovePotion_0"), "Return to baseline potions");
        ctx.Assert(LiveVerifyContext.FindControlByName(panel, "TrainModeTargetSection_0") == null,
            "Adjusted potion trial appeared in baseline history");
        ctx.Assert(result.Contains("HP left") && latest.Text == result &&
            LiveVerifyContext.FindControlByName(panel, "TrainModeResultContext") is Label hint &&
            hint.IsVisibleInTree() && hint.Text.Contains("Previous setup") && Find(panel!, "TrainModeResultsJump") == null,
            "Changing the belt lost or misrepresented the last result");
        ctx.ClickButton(Find(panel!, "TrainModeWhatIfClose"), "Close map simulator");
        await LiveVerifyContext.AwaitFrames(map, 2);
        ctx.Assert(ActiveScreenContext.Instance.IsCurrent(map) && map.IsOpen && map.IsTravelEnabled == travel,
            "Original map or travel state was lost");
        ctx.AssertGameStateUnchanged(rm, before, "Map practice");
    }

    // The native submenu requires an actual history file. Use the mod's in-memory
    // profile as the test host, separate from the runner's disposable practice profile.
    internal static async Task VerifyHistoryAsync(LiveVerifyContext ctx, Assembly mod, NMainMenu menu)
    {
        var original = SaveManager.Instance;
        var previous = (SaveManager?)AccessTools.Field(typeof(SaveManager), "_mockInstance").GetValue(null);
        var type = mod.GetType("TrainMode.Sandbox.SandboxProfile", true)!;
        var profile = Activator.CreateInstance(type, nonPublic: true)!;
        var memory = (SaveManager)AccessTools.Field(type, "_practice").GetValue(profile)!;
        int hostTransitions = 0;
        void CheckHistoryProfile()
        {
            ctx.Assert(ReferenceEquals(SaveManager.Instance, memory), "History visibility queried the practice profile");
            hostTransitions++;
        }
        if (ReferenceEquals(memory, original)) throw new InvalidOperationException("History fixture requires a private profile.");
        SaveManager.MockInstanceForTesting(memory);
        try
        {
            var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, NetSingleplayerGameService.defaultNetId);
            player.Deck.Cards.First(c => c.IsUpgradable).UpgradeInternal();
            var sp = player.ToSerializable();
            var potionId = PotionFactory.GetPotionOptions(player).First().Id;
            sp.Potions.Add(new() { Id = potionId, SlotIndex = 2 });
            var other = Player.CreateForNewRun<Silent>(UnlockState.all, 1).ToSerializable();
            var acts = ActModel.GetDefaultList();
            var encounter = acts[0].AllWeakEncounters.First();
            var history = new RunHistory
            {
                Seed = "HISTORYVERIFY", StartTime = 1700000000, Ascension = 1,
                Acts = acts.Select(a => a.Id).ToList(), KilledByEncounter = encounter.Id,
                Players = new()
                {
                    new() { Id = 1, Character = other.CharacterId!, Deck = other.Deck, Relics = other.Relics },
                    new() { Id = 73, Character = player.Character.Id, Deck = sp.Deck, Relics = sp.Relics,
                        Potions = sp.Potions, MaxPotionSlotCount = 4 },
                },
                MapPointHistory = new() { new() { new MapPointHistoryEntry
                {
                    MapPointType = MapPointType.Monster,
                    Rooms = new() { new() { RoomType = RoomType.Monster, ModelId = encounter.Id } },
                    PlayerStats = new()
                    {
                        new() { PlayerId = 1, CurrentGold = 5, CurrentHp = 19, MaxHp = 70 },
                        new() { PlayerId = 73, CurrentGold = 122, CurrentHp = 0, MaxHp = 66 },
                    },
                } } },
            };
            memory.SaveRunHistory(history);
            var screen = menu.SubmenuStack.PushSubmenuType<NRunHistory>();
            await LiveVerifyContext.AwaitFrames(menu, 4);
            var selected = screen.FindChildren("*", "Control", true, false).OfType<NRunHistoryPlayerIcon>()
                .Single(icon => icon.Player.Id == 73);
            selected.EmitSignal(NClickableControl.SignalName.Released, selected);
            await LiveVerifyContext.AwaitFrames(menu, 2);
            var displayed = (RunHistory)AccessTools.Field(typeof(NRunHistory), "_history").GetValue(screen)!;
            string before = SaveManager.ToJson(displayed);
            string progress = SaveManager.ToJson(memory.Progress.ToSerializable());
            if (!ctx.ClickButton(Find(menu, "TrainModeWhatIfButton"), "History simulator")) return;
            var panel = (Control)NModalContainer.Instance!.OpenModal!;
            ctx.AssertActiveScreen(s => ReferenceEquals(s, panel), "Past run simulator");
            ctx.Assert(((Label)LiveVerifyContext.FindControlByName(panel, "TrainModeTargetOdds")!).Text
                .Contains("Final encounter") && Find(panel, "TrainModeWhatIfTargetSelect")!.Text.Contains(encounter.Title.GetFormattedText()),
                "Past run did not select its recorded final opponent");
            menu.VisibilityChanged += CheckHistoryProfile;
            ctx.ClickButton(Find(panel, "TrainModeWhatIfSimFresh"), "Simulate recorded defeat");
            if (!await ctx.WaitUntilAsync(() => NRun.Instance != null && CombatManager.Instance.IsInProgress,
                    20000, "Detached past-run combat")) return;
            var rm = RunManager.Instance;
            var state = rm.DebugOnlyGetState()!;
            var me = LocalContext.GetMe(state)!;
            ctx.Assert(!rm.ShouldSave && ((CombatRoom)state.CurrentRoom!).Encounter.Id == encounter.Id &&
                state.AscensionLevel == 1 && me.Creature.CurrentHp == 66 &&
                me.MaxPotionCount == 4 && me.Gold == 122 && me.Deck.Cards.Count == sp.Deck.Count &&
                me.Character.Id == sp.CharacterId && me.PotionSlots[2]?.Id == potionId &&
                me.Deck.Cards.Select(c => c.CurrentUpgradeLevel).SequenceEqual(sp.Deck.Select(c => c.CurrentUpgradeLevel)) &&
                me.Relics.Select(r => r.Id).SequenceEqual(sp.Relics.Select(r => r.Id)) &&
                !ReferenceEquals(memory, SaveManager.Instance),
                "Recorded player or isolated save context did not survive reconstruction");
            ctx.ClickButton(Find(NRun.Instance!, "TrainModeEndSandboxButton"), "End history trial");
            if (!await ctx.WaitUntilAsync(() => NModalContainer.Instance?.OpenModal == (IScreenContext)panel,
                    20000, "Return to history simulator")) return;
            ctx.Assert(hostTransitions == 2, "Expected one history suspension and one restoration");
            await VerifyComparisonAsync(ctx, panel);
            ctx.Assert(hostTransitions == 6, "Each compared attempt should suspend and restore the history exactly once");
            ctx.ClickButton(Find(panel, "TrainModeWhatIfClose"), "Close history simulator");
            await LiveVerifyContext.AwaitFrames(menu, 2);
            ctx.Assert(NGame.Instance!.MainMenu == menu && ActiveScreenContext.Instance.IsCurrent(screen) &&
                !rm.IsInProgress && NRun.Instance == null && ReferenceEquals(memory, SaveManager.Instance) &&
                SaveManager.ToJson(displayed) == before && SaveManager.ToJson(memory.Progress.ToSerializable()) == progress &&
                memory.GetRunHistoryCount() == 1, "History practice changed host state or profile");
        }
        finally
        {
            menu.VisibilityChanged -= CheckHistoryProfile;
            if (menu.SubmenuStack.Peek() is NRunHistory) menu.SubmenuStack.Pop();
            if (previous == null) SaveManager.ClearInstanceForTesting();
            else SaveManager.MockInstanceForTesting(previous);
        }
    }

    private static async Task VerifyComparisonAsync(LiveVerifyContext ctx, Control panel)
    {
        Control Get(string name) => LiveVerifyContext.FindControlByName(panel, name)!;
        ctx.Assert(!Get("TrainModeCompareAttempts").IsVisibleInTree(), "One attempt offered a comparison");
        string? seed = null;
        foreach (bool replay in new[] { false, true })
        {
            string button = replay ? "TrainModeWhatIfSimReplay" : "TrainModeWhatIfSimFresh";
            if (!ctx.ClickButton(Find(panel, button), button)) return;
            if (!await ctx.WaitUntilAsync(() => CombatManager.Instance.IsInProgress &&
                NCombatRoom.Instance?.Ui.EndTurnButton?.IsEnabled == true, 20000, "history comparison turn")) return;
            var rm = RunManager.Instance;
            if (!ctx.Assert(!rm.ShouldSave, "Comparison test requires a private run")) return;
            string current = rm.DebugOnlyGetState()!.Rng.StringSeed;
            if (replay) ctx.Assert(seed == current, "Comparison replay changed the draw");
            seed = current;
            var combat = CombatManager.Instance.DebugOnlyGetState()!;
            var player = combat.PlayerCreatures.Single();
            player.SetCurrentHpInternal(player.CurrentHp - (replay ? 10 : 15));
            await CreatureCmd.Kill(combat.Enemies.Where(e => e.IsAlive).ToList(), force: true);
            await CombatManager.Instance.CheckWinCondition();
            if (!await ctx.WaitUntilAsync(() => NModalContainer.Instance?.OpenModal == (IScreenContext)panel &&
                Find(panel, button)?.Disabled == false, 20000, "completed history fight")) return;
            await LiveVerifyContext.AwaitFrames(panel, 3);
        }
        var context = (Label)Get("TrainModeResultContext");
        var detail = (Label)Get("TrainModeAttemptDifference");
        var toggle = (Button)Get("TrainModeCompareAttempts");
        var rows = Get("TrialRows");
        ctx.Assert(context.IsVisibleInTree() && context.Text.Contains("Same seed") &&
            context.Text.Contains("5 more HP left") && detail.Text.StartsWith("#3 vs #2") &&
            detail.Text.Contains("5 more HP left") && rows.GetChildCount() == 3,
            $"Replay difference or original rows incorrect: {context.Text} / {detail.Text}");
        if (!ctx.ClickButton(toggle, "Compare attempts")) return;
        await LiveVerifyContext.AwaitFrames(panel, 3);
        var first = (OptionButton)Get("TrainModeCompareFirst");
        var second = (OptionButton)Get("TrainModeCompareSecond");
        ctx.Assert(rows.GetChildCount() == 2 && first.Selected == 2 && second.Selected == 1 &&
            detail.GetGlobalRect().HasArea() && !detail.GetGlobalRect().Intersects(second.GetGlobalRect()) &&
            panel.GetGlobalRect().Encloses(detail.GetGlobalRect()), "Pair selection or layout incorrect");
        ctx.SaveDebugScreenshot(panel, "simulator_pair");
        first.Select(1);
        first.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
        ctx.Assert(second.Selected == 2 && detail.Text.Contains("5 less HP left"), "Reversing the pair did not reverse HP");
        second.Select(0);
        second.EmitSignal(OptionButton.SignalName.ItemSelected, 0);
        ctx.Assert(detail.Text.Contains("Different seeds") && detail.Text.Contains("Stopped") &&
            !detail.Text.Contains("HP left"), "A stopped attempt received a win delta");
        ctx.ClickButton(toggle, "Full history");
        ctx.Assert(rows.GetChildCount() == 3 && !first.Visible && !second.Visible, "Full history was not restored");
        ctx.LogInfo("Compared fresh and replay wins, reversed the pair and restored three history rows");
    }

    internal static async Task VerifyGameOverAsync(LiveVerifyContext ctx)
    {
        var run = NRun.Instance!;
        var rm = RunManager.Instance;
        if (rm.ShouldSave) throw new InvalidOperationException("Game over fixture requires a non-saving run.");
        var shake = NGame.Instance!.ScreenshakeTarget;
        var result = PostRunProgressUpdateResult.Unsuccessful(rm.ToSave(null));
        var screen = NGameOverScreen.Create(rm.DebugOnlyGetState()!, result)!;
        NOverlayStack.Instance!.Push(screen);
        await LiveVerifyContext.AwaitFrames(run, 3);
        var before = LiveVerifyContext.SnapshotGameStateJson(rm);
        ctx.ClickButton(Find(run, "TrainModeWhatIfButton"), "Game over simulator");
        ctx.AssertActiveScreen(s => s is Control c && c.Name == "TrainModeWhatIfPanel", "Game over simulator");
        ctx.ClickButton(Find(run, "TrainModeWhatIfSimFresh"), "Simulate from game over");
        if (!await ctx.WaitUntilAsync(() => NRun.Instance != run && CombatManager.Instance.IsInProgress,
                20000, "Detached game over combat")) return;
        ctx.Assert(!rm.ShouldSave, "Game over practice permits saving");
        ctx.ClickButton(Find(NRun.Instance!, "TrainModeEndSandboxButton"), "End game over trial");
        if (!await ctx.WaitUntilAsync(() => NRun.Instance == run &&
                NOverlayStack.Instance?.Peek() is Control c && c.Name == "TrainModeWhatIfPanel",
                20000, "Restored game over simulator")) return;
        ctx.ClickButton(Find(run, "TrainModeWhatIfClose"), "Close game over simulator");
        ctx.Assert(ActiveScreenContext.Instance.IsCurrent(screen), "Lost game over screen");
        ctx.AssertGameStateUnchanged(rm, before, "Game over simulator");
        NOverlayStack.Instance.Remove(screen);
        if (shake != null) NGame.Instance.SetScreenShakeTarget(shake);
        else NGame.Instance.ClearScreenShakeTarget();
    }
}

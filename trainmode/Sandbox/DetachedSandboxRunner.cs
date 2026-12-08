using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;

namespace TrainMode.Sandbox;

/// <summary>
/// Runs an interactive practice combat, event, shop, treasure, or rest-site scenario inside a
/// detached NRun + sanitized RunState, mounts an End Test & Return banner, and restores the real
/// run identically when finished.
/// </summary>
internal static class DetachedSandboxRunner
{
    internal static async Task<SandboxRunSummary> RunAsync(SandboxScenario scenario)
    {
        if (SandboxSession.IsInSandbox)
            throw new InvalidOperationException("Cannot nest a sandbox session inside another sandbox session.");

        SandboxPreparedState prep = SandboxSanitizer.Prepare(scenario);
        RunContextSwapper.SavedContext? saved = null;
        CanvasLayer? hudLayer = null;

        SandboxSession.Begin();
        try
        {
            saved = await RunContextSwapper.EnterSandboxAsync(prep.SandboxState, prep.ClonedSave, prep.SandboxPlayer);

            // Safety-net subscription directly on sandbox CombatManager in case NCombatUi didn't fire OnCombatWon.
            CombatManager.Instance.CombatWon += OnSandboxCombatWon;

            hudLayer = MountSandboxBanner(saved.SandboxNRun!, scenario);

            // Execute hypothetical What-If mutations via STS2 Cmd pipelines inside the isolated sandbox.
            RunManager.Instance.ActionExecutor.Unpause();
            IReadOnlyList<string> appliedNotes = await SandboxSanitizer.ApplyMutationsAsync(
                prep.SandboxState, prep.SandboxPlayer, scenario);
            prep = prep.WithPostMutationBaseline(appliedNotes);

            AbstractRoom room = CreateSandboxRoom(prep, scenario);
            await RunManager.Instance.EnterRoom(room);

            // Guarantee CombatWon -> NotifyCombatVictory even if CombatRoom finished without rewards.
            SandboxOutcome outcome = await SandboxSession.WaitForCompletionAsync();

            // Let Godot frame settle cleanly before capturing diff & tearing down sandbox.
            if (saved.SandboxNRun != null && GodotObject.IsInstanceValid(saved.SandboxNRun))
                await saved.SandboxNRun.ToSignal(saved.SandboxNRun.GetTree(), SceneTree.SignalName.ProcessFrame);

            return BuildSummary(scenario, prep, outcome, room);
        }
        finally
        {
            CombatManager.Instance.CombatWon -= OnSandboxCombatWon;
            if (hudLayer != null && GodotObject.IsInstanceValid(hudLayer))
                hudLayer.QueueFree();
            if (saved != null)
                RunContextSwapper.Restore(saved);
            SandboxSession.End();
        }
    }

    private static void OnSandboxCombatWon(CombatRoom _)
    {
        SandboxSession.NotifyCombatVictory();
    }

    private static AbstractRoom CreateSandboxRoom(SandboxPreparedState prep, SandboxScenario scenario)
    {
        return scenario.RoomKind switch
        {
            SandboxRoomKind.Combat => new CombatRoom(prep.PreparedEncounter!, prep.SandboxState),
            SandboxRoomKind.Event => new EventRoom(prep.PreparedEvent!),
            SandboxRoomKind.Shop => new MerchantRoom(),
            SandboxRoomKind.Treasure => new TreasureRoom(prep.SandboxState.CurrentActIndex),
            SandboxRoomKind.RestSite => new RestSiteRoom(),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario.RoomKind)),
        };
    }

    private static CanvasLayer MountSandboxBanner(Control host, SandboxScenario scenario)
    {
        var layer = new CanvasLayer
        {
            Name = "TrainModeSandboxHud",
            Layer = 120,
        };

        var bar = new PanelContainer
        {
            AnchorLeft = 0.25f,
            AnchorRight = 0.75f,
            AnchorTop = 0f,
            AnchorBottom = 0f,
            OffsetTop = 6f,
            OffsetBottom = 48f,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.11f, 0.14f, 0.20f, 0.94f),
            BorderColor = new Color(0.88f, 0.68f, 0.24f, 0.95f),
            BorderWidthBottom = 2,
            BorderWidthLeft = 2,
            BorderWidthRight = 2,
            BorderWidthTop = 2,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
        };
        bar.AddThemeStyleboxOverride("panel", style);

        var hbox = new HBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
        };
        hbox.AddThemeConstantOverride("separation", 16);

        var label = new Label
        {
            Text = $"TRAINING SANDBOX  |  Alt Seed: {scenario.AltSeed}  |  {scenario.CandidateLabel} vs {scenario.TargetName}",
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.AddThemeColorOverride("font_color", new Color(0.96f, 0.89f, 0.70f));
        hbox.AddChild(label);

        var endBtn = new Button
        {
            Name = "TrainModeEndSandboxButton",
            Text = "End Test & Return",
            CustomMinimumSize = new Vector2(160f, 30f),
        };
        endBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => SandboxSession.NotifyEndedEarly()));
        hbox.AddChild(endBtn);

        bar.AddChild(hbox);
        layer.AddChild(bar);
        host.AddChild(layer);
        return layer;
    }

    private static SandboxRunSummary BuildSummary(
        SandboxScenario scenario,
        SandboxPreparedState prep,
        SandboxOutcome outcome,
        AbstractRoom room)
    {
        Player me = prep.SandboxPlayer;
        int endHpFinal = me.Creature.CurrentHp;
        int preHealHp = SandboxSession.PreHealEndHp >= 0 ? SandboxSession.PreHealEndHp : endHpFinal;

        int turns = me.PlayerCombatState?.TurnNumber ?? 0;
        if (turns == 0 && room is CombatRoom cr)
            turns = Math.Max(0, cr.CombatState.RoundNumber);

        // Diff potions (multiset counts so duplicate potions track accurately).
        var endPotions = me.PotionSlots.Where(p => p != null).Select(p => p!.Id.Entry).ToList();
        var (potionsUsed, potionsGained) = DiffLists(prep.PreStartPotions, endPotions);

        // Diff deck cards.
        var endDeckCounts = SandboxSanitizer.CountDeckEntries(me);
        var deckChanges = new List<string>(prep.AppliedMutationNotes);
        foreach (string key in prep.PreStartDeckCounts.Keys.Union(endDeckCounts.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            int before = prep.PreStartDeckCounts.GetValueOrDefault(key);
            int after = endDeckCounts.GetValueOrDefault(key);
            if (after > before)
                deckChanges.Add($"+{after - before} {key}");
            else if (after < before)
                deckChanges.Add($"-{before - after} {key}");
        }

        // Diff relic counters.
        var endRelics = SandboxSanitizer.CaptureRelicAmounts(me);
        var relicChanges = new List<string>();
        foreach (string key in prep.PreStartRelicAmounts.Keys.Union(endRelics.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            int before = prep.PreStartRelicAmounts.GetValueOrDefault(key);
            int after = endRelics.GetValueOrDefault(key);
            if (before != after)
                relicChanges.Add($"{key}: {before} -> {after}");
        }

        string remainingEnemies = "";
        if (outcome != SandboxOutcome.Victory && room is CombatRoom combatRoom)
        {
            var alive = combatRoom.CombatState.Enemies
                .Where(e => e.IsAlive)
                .Select(e => $"{(e.Monster?.Title.Exists() == true ? e.Monster.Title.GetFormattedText() : e.Name)} ({e.CurrentHp}/{e.MaxHp})")
                .ToList();
            if (alive.Count > 0)
                remainingEnemies = string.Join(", ", alive);
        }

        return new SandboxRunSummary(
            scenario.AltSeed,
            scenario.CandidateLabel,
            scenario.TargetName,
            outcome,
            turns,
            prep.PreStartHp,
            prep.PreStartMaxHp,
            preHealHp,
            endHpFinal,
            me.Creature.MaxHp,
            me.Gold - prep.PreStartGold,
            potionsUsed,
            potionsGained,
            deckChanges,
            relicChanges,
            remainingEnemies);
    }

    private static (List<string> Used, List<string> Gained) DiffLists(
        IReadOnlyList<string> before,
        IReadOnlyList<string> after)
    {
        var bCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string x in before) bCounts[x] = bCounts.GetValueOrDefault(x) + 1;
        var aCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string x in after) aCounts[x] = aCounts.GetValueOrDefault(x) + 1;

        var used = new List<string>();
        var gained = new List<string>();
        foreach (string k in bCounts.Keys.Union(aCounts.Keys).OrderBy(x => x, StringComparer.Ordinal))
        {
            int b = bCounts.GetValueOrDefault(k);
            int a = aCounts.GetValueOrDefault(k);
            for (int i = 0; i < b - a; i++) used.Add(k);
            for (int i = 0; i < a - b; i++) gained.Add(k);
        }
        return (used, gained);
    }
}

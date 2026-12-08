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
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;

namespace TrainMode.Sandbox;

/// <summary>
/// Runs an interactive practice combat, event, shop, treasure, or rest-site scenario inside a
/// detached NRun + sanitized RunState, mounts a compact upper-right Training pill inside
/// GlobalUi, and restores the real run identically when finished.
/// </summary>
internal static class DetachedSandboxRunner
{
    private const string SandboxBannerName = "TrainModeSandboxBanner";
    private const string SandboxBannerLabelName = "TrainModeSandboxBannerLabel";

    internal static async Task<SandboxRunSummary> RunAsync(SandboxScenario scenario)
    {
        if (SandboxSession.IsInSandbox)
            throw new InvalidOperationException("Cannot nest a sandbox session inside another sandbox session.");

        SandboxPreparedState prep = SandboxSanitizer.Prepare(scenario);
        RunContextSwapper.SavedContext? saved = null;
        PanelContainer? sandboxBanner = null;

        SandboxSession.Begin();
        try
        {
            saved = await RunContextSwapper.EnterSandboxAsync(prep.SandboxState, prep.ClonedSave, prep.SandboxPlayer);

            // Safety-net subscription directly on sandbox CombatManager in case NCombatUi didn't fire OnCombatWon.
            CombatManager.Instance.CombatWon += OnSandboxCombatWon;

            sandboxBanner = MountSandboxBanner(saved.SandboxNRun!.GlobalUi, scenario);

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
            if (sandboxBanner != null && GodotObject.IsInstanceValid(sandboxBanner))
            {
                sandboxBanner.GetParent()?.RemoveChild(sandboxBanner);
                sandboxBanner.QueueFree();
            }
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

    private static PanelContainer MountSandboxBanner(NGlobalUi globalUi, SandboxScenario scenario)
    {
        var banner = new PanelContainer
        {
            Name = SandboxBannerName,
            ZIndex = 45,
            MouseFilter = Control.MouseFilterEnum.Stop,
            ClipContents = true,
        };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.08f, 0.13f, 0.90f),
            BorderColor = new Color(0.94f, 0.78f, 0.32f, 0.78f),
            BorderWidthBottom = 1,
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 4,
            ContentMarginBottom = 4,
        };
        banner.AddThemeStyleboxOverride("panel", style);

        Font? kreon = ResourceLoader.Exists("res://themes/kreon_regular_shared.tres")
            ? GD.Load<Font>("res://themes/kreon_regular_shared.tres")
            : null;

        var hbox = new HBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Alignment = BoxContainer.AlignmentMode.Center,
        };
        hbox.AddThemeConstantOverride("separation", 8);

        var label = new Label
        {
            Name = SandboxBannerLabelName,
            Text = scenario.BuildBannerText(),
            VerticalAlignment = VerticalAlignment.Center,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        label.AddThemeFontSizeOverride("font_size", 13);
        label.AddThemeColorOverride("font_color", StsColors.cream);
        if (kreon != null)
            label.AddThemeFontOverride("font", kreon);
        hbox.AddChild(label);

        var endBtn = new Button
        {
            Name = "TrainModeEndSandboxButton",
            Text = "End Test",
            CustomMinimumSize = new Vector2(78f, 24f),
            FocusMode = Control.FocusModeEnum.None,
        };
        endBtn.AddThemeFontSizeOverride("font_size", 13);
        endBtn.AddThemeColorOverride("font_color", StsColors.cream);
        endBtn.AddThemeColorOverride("font_hover_color", StsColors.cream);
        endBtn.AddThemeColorOverride("font_pressed_color", StsColors.cream);
        if (kreon != null)
            endBtn.AddThemeFontOverride("font", kreon);
        ApplyPillButtonStyles(endBtn,
            normalBg: new Color("3C1B24"),
            hoverBg: new Color("572532"),
            pressedBg: new Color("2B1218"),
            borderColor: new Color("B65B6E"));
        endBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => SandboxSession.NotifyEndedEarly()));
        hbox.AddChild(endBtn);

        banner.AddChild(hbox);
        globalUi.AddChild(banner);

        Action updatePos = () => PositionBanner(globalUi, banner, label, endBtn, kreon);
        globalUi.Resized += updatePos;
        banner.TreeExiting += () =>
        {
            if (GodotObject.IsInstanceValid(globalUi))
                globalUi.Resized -= updatePos;
        };

        updatePos();
        Callable.From(updatePos).CallDeferred();
        return banner;
    }

    private static void PositionBanner(
        NGlobalUi globalUi,
        PanelContainer banner,
        Label label,
        Button endBtn,
        Font? font)
    {
        if (!GodotObject.IsInstanceValid(globalUi) || !GodotObject.IsInstanceValid(banner))
            return;

        Vector2 vp = globalUi.GetViewportRect().Size;
        if (vp.X <= 0f || vp.Y <= 0f)
            vp = new Vector2(1920f, 1080f);

        float topY = 82f;
        if (globalUi.TopBar != null && GodotObject.IsInstanceValid(globalUi.TopBar))
        {
            Rect2 tb = globalUi.TopBar.GetGlobalRect();
            if (tb.Size.Y > 10f && tb.End.Y < vp.Y * 0.4f)
                topY = Math.Max(82f, tb.End.Y + 6f);
        }

        // Keep clear to the left of STS2's upper-right DebugInfo strip (hash, MODDED, version).
        float leftmostDebugX = vp.X - 220f;
        if (globalUi.DebugInfo != null && GodotObject.IsInstanceValid(globalUi.DebugInfo))
            leftmostDebugX = FindLeftmostDebugTextX(globalUi.DebugInfo, vp.X, topY, leftmostDebugX);

        float rightEdge = Math.Clamp(Math.Min(vp.X - 235f, leftmostDebugX - 14f), Math.Min(vp.X - 16f, 440f), vp.X - 16f);
        float maxAllowedW = Math.Max(220f, rightEdge - Math.Min(420f, rightEdge - 220f));

        Font? measureFont = font ?? label.GetThemeDefaultFont();
        float textW = measureFont != null
            ? measureFont.GetStringSize(label.Text, HorizontalAlignment.Left, -1, 13).X + 4f
            : label.Text.Length * 7.5f;
        float btnW = Math.Max(78f, endBtn.GetCombinedMinimumSize().X);
        float desiredW = textW + btnW + 30f; // 20f margins + 8f separation + 2f border
        float w = Math.Min(desiredW, maxAllowedW);
        float labelCapW = Math.Max(60f, w - btnW - 30f);

        label.CustomMinimumSize = new Vector2(labelCapW, 0f);
        float h = Math.Max(32f, banner.GetCombinedMinimumSize().Y);
        banner.CustomMinimumSize = new Vector2(w, h);
        banner.Size = new Vector2(w, h);
        banner.GlobalPosition = new Vector2(Math.Max(16f, rightEdge - w), topY);
    }

    private static float FindLeftmostDebugTextX(Node root, float vpX, float topY, float initialMinX)
    {
        float minX = initialMinX;
        void Walk(Node node)
        {
            if (!GodotObject.IsInstanceValid(node))
                return;
            if (node is Control ctrl)
            {
                if (!ctrl.IsVisibleInTree())
                    return;

                Rect2 cr = ctrl.GetGlobalRect();
                if (cr.Size.X > 1f && cr.Size.Y > 1f && cr.End.X > vpX * 0.55f && cr.Position.Y < topY + 180f)
                {
                    if (ctrl is Label lbl && !string.IsNullOrWhiteSpace(lbl.Text))
                    {
                        float candidateX = cr.Position.X;
                        if (lbl.HorizontalAlignment == HorizontalAlignment.Right)
                        {
                            Font? f = lbl.GetThemeFont("font");
                            int fsz = lbl.GetThemeFontSize("font_size");
                            float maxLineW = 0f;
                            if (f != null && fsz > 0)
                            {
                                foreach (string line in lbl.Text.Split('\n'))
                                    maxLineW = Math.Max(maxLineW, f.GetStringSize(line, HorizontalAlignment.Left, -1, fsz).X);
                            }
                            if (maxLineW > 1f)
                                candidateX = Math.Max(cr.Position.X, cr.End.X - maxLineW - 8f);
                        }
                        if (candidateX > vpX * 0.55f)
                            minX = Math.Min(minX, candidateX);
                    }
                }
            }
            foreach (Node ch in node.GetChildren())
                Walk(ch);
        }
        Walk(root);
        return minX;
    }

    private static void ApplyPillButtonStyles(
        Button btn,
        Color normalBg,
        Color hoverBg,
        Color pressedBg,
        Color borderColor)
    {
        static StyleBoxFlat MakeStyle(Color bg, Color border) => new()
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthBottom = 1,
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 2,
            ContentMarginBottom = 2,
        };
        btn.AddThemeStyleboxOverride("normal", MakeStyle(normalBg, borderColor));
        btn.AddThemeStyleboxOverride("hover", MakeStyle(hoverBg, borderColor));
        btn.AddThemeStyleboxOverride("pressed", MakeStyle(pressedBg, borderColor));
        btn.AddThemeStyleboxOverride("focus", MakeStyle(hoverBg, borderColor));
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

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.UI;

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

    private sealed class ActiveSandbox
    {
        public RunContextSwapper.SavedContext? Saved;
        public PanelContainer? Banner;
        public bool CombatWonSubscribed;
        public bool Restored;
        public bool AbortedToMainMenu;
    }

    private static ActiveSandbox? _active;

    internal static async Task<SandboxRunSummary> RunAsync(SandboxScenario scenario)
    {
        if (SandboxSession.IsInSandbox)
            throw new InvalidOperationException("Cannot nest a sandbox session inside another sandbox session.");

        RunManager? realRm = RunManager.Instance;
        bool realShouldSave = realRm?.ShouldSave ?? false;
        RunState? realState = realRm?.DebugOnlyGetState();
        Player? realPlayer = realState != null ? LocalContext.GetMe(realState) : null;

        string targetId = scenario.CanonicalEncounter?.Id.Entry
            ?? scenario.CanonicalEvent?.Id.Entry
            ?? scenario.TargetName;
        var sw = Stopwatch.StartNew();
        Log.Info($"[TrainingMode] Sandbox enter: {scenario.RoomKind} {targetId} (seed={scenario.AltSeed}, whatIf={scenario.IsWhatIf}, candidate='{scenario.CandidateLabel}', floor={scenario.OriginFloor})");

        SandboxPreparedState prep = SandboxSanitizer.Prepare(scenario);
        var active = new ActiveSandbox();
        _active = active;

        SandboxSession.Begin();
        try
        {
            RunContextSwapper.SavedContext saved = await RunContextSwapper.EnterSandboxAsync(prep.SandboxState, prep.ClonedSave, prep.SandboxPlayer);
            active.Saved = saved;
            if (active.AbortedToMainMenu)
            {
                if (!active.Restored)
                {
                    active.Restored = true;
                    RunContextSwapper.Restore(saved);
                }
                return BuildSummary(scenario, prep, SandboxOutcome.Cancelled, room: null);
            }

            // Safety-net subscription directly on sandbox CombatManager in case NCombatUi didn't fire OnCombatWon.
            CombatManager.Instance.CombatWon += OnSandboxCombatWon;
            active.CombatWonSubscribed = true;

            active.Banner = MountSandboxBanner(saved.SandboxNRun!.GlobalUi, scenario);

            // Execute hypothetical What-If mutations via STS2 Cmd pipelines inside the isolated sandbox.
            RunManager.Instance.ActionExecutor.Unpause();
            IReadOnlyList<string> appliedNotes = await SandboxSanitizer.ApplyMutationsAsync(
                prep.SandboxState, prep.SandboxPlayer, scenario);
            if (active.AbortedToMainMenu)
                return BuildSummary(scenario, prep, SandboxOutcome.Cancelled, room: null);
            prep = prep.WithPostMutationBaseline(appliedNotes);

            StateSnapshot effectiveState = RunStateRecorder.BuildStateSnapshot(prep.SandboxState, prep.SandboxPlayer);

            AbstractRoom room = CreateSandboxRoom(prep, scenario);
            await RunManager.Instance.EnterRoom(room);
            if (active.AbortedToMainMenu)
                return BuildSummary(scenario, prep, SandboxOutcome.Cancelled, room);

            // Guarantee CombatWon -> NotifyCombatVictory even if CombatRoom finished without rewards.
            SandboxOutcome outcome = await SandboxSession.WaitForCompletionAsync();
            if (active.AbortedToMainMenu)
            {
                Log.Info($"[TrainingMode] Sandbox aborted to Main Menu: {targetId} ({sw.ElapsedMilliseconds}ms)");
                return BuildSummary(scenario, prep, SandboxOutcome.Cancelled, room);
            }

            // Let Godot frame settle cleanly before capturing diff & tearing down sandbox.
            if (saved.SandboxNRun != null && GodotObject.IsInstanceValid(saved.SandboxNRun))
                await saved.SandboxNRun.ToSignal(saved.SandboxNRun.GetTree(), SceneTree.SignalName.ProcessFrame);

            SandboxRunSummary summary = BuildSummary(scenario, prep, outcome, room);
            string stolenSuffix = summary.HasStolenCards ? $" stolen=[{string.Join(", ", summary.StolenCards)}]" : "";
            Log.Info($"[TrainingMode] Sandbox exit: {targetId} outcome={summary.Outcome} turns={summary.TurnsTaken} hp={summary.StartHp}->{summary.EndHpFinal}/{summary.EndMaxHp}{stolenSuffix} ({sw.ElapsedMilliseconds}ms)");
            return RunStateRecorder.RecordSandboxTrial(
                realState, realPlayer, realShouldSave, scenario, prep, effectiveState, summary);
        }
        catch (Exception ex)
        {
            if (active.AbortedToMainMenu)
            {
                Log.Info($"[TrainingMode] Sandbox interrupted by Main Menu exit ({ex.GetType().Name})");
                return BuildSummary(scenario, prep, SandboxOutcome.Cancelled, room: null);
            }
            Log.Error($"[TrainingMode] Sandbox error ({targetId}, seed={scenario.AltSeed}, {sw.ElapsedMilliseconds}ms): {ex}");
            throw;
        }
        finally
        {
            TeardownActiveSandbox(active, endSession: true);
        }
    }

    internal static void AbortForMainMenu()
    {
        ActiveSandbox? active = _active;
        Log.Info("[TrainingMode] Aborting active sandbox before returning to Main Menu");
        if (active != null)
        {
            active.AbortedToMainMenu = true;
            TeardownActiveSandbox(active, endSession: false);
        }
        SandboxSession.CompleteAndEnd(SandboxOutcome.Cancelled);
    }

    private static void TeardownActiveSandbox(ActiveSandbox active, bool endSession)
    {
        if (!active.Restored)
        {
            active.Restored = true;
            if (active.CombatWonSubscribed)
            {
                CombatManager.Instance.CombatWon -= OnSandboxCombatWon;
                active.CombatWonSubscribed = false;
            }
            if (active.Banner != null && GodotObject.IsInstanceValid(active.Banner))
            {
                active.Banner.GetParent()?.RemoveChild(active.Banner);
                active.Banner.QueueFree();
            }
            active.Banner = null;
            // Restore must run while SandboxSession.IsInSandbox is still true so rm.CleanUp(graceful: true)
            // stays guarded against writing real saves or replays.
            if (active.Saved != null)
                RunContextSwapper.Restore(active.Saved);
        }
        if (_active == active)
            _active = null;
        if (endSession)
            SandboxSession.End();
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

        Font? kreon = TrainModeStyle.Font;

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
            TooltipText = "Stop this practice run early and keep its partial result in stats.",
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

        var cancelBtn = new Button
        {
            Name = "TrainModeCancelSandboxButton",
            Text = "Cancel",
            TooltipText = "Cancel this sample run (misplay — marks it Cancelled and excludes it from stats).",
            CustomMinimumSize = new Vector2(64f, 24f),
            FocusMode = Control.FocusModeEnum.None,
        };
        cancelBtn.AddThemeFontSizeOverride("font_size", 13);
        cancelBtn.AddThemeColorOverride("font_color", StsColors.cream);
        cancelBtn.AddThemeColorOverride("font_hover_color", StsColors.cream);
        cancelBtn.AddThemeColorOverride("font_pressed_color", StsColors.cream);
        if (kreon != null)
            cancelBtn.AddThemeFontOverride("font", kreon);
        ApplyPillButtonStyles(cancelBtn,
            normalBg: new Color("232A36"),
            hoverBg: new Color("343E50"),
            pressedBg: new Color("191E28"),
            borderColor: new Color("748299"));
        cancelBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => SandboxSession.NotifyCancelled()));
        hbox.AddChild(cancelBtn);

        banner.AddChild(hbox);
        globalUi.AddChild(banner);

        Action updatePos = () => PositionBanner(globalUi, banner, label, endBtn, cancelBtn, kreon);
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
        Button cancelBtn,
        Font? font)
    {
        if (!GodotObject.IsInstanceValid(globalUi) || !GodotObject.IsInstanceValid(banner))
            return;

        TrainModeStyle.ComputeUpperRightDockBounds(globalUi, out float topY, out float rightEdge, out _);
        float maxAllowedW = Math.Max(260f, rightEdge - Math.Min(420f, rightEdge - 260f));

        Font? measureFont = font ?? label.GetThemeDefaultFont();
        float textW = measureFont != null
            ? measureFont.GetStringSize(label.Text, HorizontalAlignment.Left, -1, 13).X + 4f
            : label.Text.Length * 7.5f;
        float btnW = Math.Max(78f, endBtn.GetCombinedMinimumSize().X) + 8f + Math.Max(64f, cancelBtn.GetCombinedMinimumSize().X);
        float desiredW = textW + btnW + 30f; // 20f margins + 8f separation + 2f border
        float w = Math.Min(desiredW, maxAllowedW);
        float labelCapW = Math.Max(60f, w - btnW - 30f);

        label.CustomMinimumSize = new Vector2(labelCapW, 0f);
        float h = Math.Max(32f, banner.GetCombinedMinimumSize().Y);
        banner.CustomMinimumSize = new Vector2(w, h);
        banner.Size = new Vector2(w, h);
        banner.GlobalPosition = new Vector2(Math.Max(16f, rightEdge - w), topY);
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
        AbstractRoom? room)
    {
        Player me = prep.SandboxPlayer;
        int turns = me.PlayerCombatState?.TurnNumber ?? 0;
        if (turns == 0 && room is CombatRoom cr)
            turns = Math.Max(0, cr.CombatState.RoundNumber);

        string? encounterId = (room as CombatRoom)?.Encounter.Id.Entry
            ?? scenario.CanonicalEncounter?.Id.Entry
            ?? scenario.CanonicalEvent?.Id.Entry;

        int sourceFloor = scenario.OriginFloor > 0 ? scenario.OriginFloor : prep.SandboxState.TotalFloor;

        return CombatDiffHelper.BuildOutcomeSummary(
            scenario.AltSeed,
            scenario.CandidateLabel,
            scenario.TargetName,
            encounterId,
            outcome,
            turns,
            prep.PreStartHp,
            prep.PreStartMaxHp,
            SandboxSession.PreHealEndHp,
            prep.PreStartGold,
            prep.PreStartPotions,
            prep.PreStartDeckCounts,
            prep.PreStartRelicAmounts,
            prep.AppliedMutationNotes,
            me,
            (room as CombatRoom)?.CombatState,
            isReal: false,
            sourceFloor: sourceFloor,
            combatRoom: room as CombatRoom,
            runState: prep.SandboxState,
            preStartRemovedCardsCount: prep.PreStartRemovedCardsCount,
            preStartStolenLoot: prep.PreStartStolenLoot);
    }
}

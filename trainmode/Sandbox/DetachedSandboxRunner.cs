using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using TrainMode.Core;
using TrainMode.UI;

namespace TrainMode.Sandbox;

/// <summary>Owns one practice session from before the first write through rollback.</summary>
internal static class DetachedSandboxRunner
{
    private const string SandboxBannerName = "TrainModeSandboxBanner";
    private const string SandboxBannerLabelName = "TrainModeSandboxBannerLabel";

    private sealed class ActiveSandbox
    {
        public readonly RunContextSwapper.SavedContext Saved = new();
        public bool IsStatsModeAttempt;
        public bool AbandonRunRequested;
        public bool AbortedToMainMenu;
        public bool Stopped => AbortedToMainMenu || !ModRuntime.Enabled || !ReferenceEquals(this, _active);

        public void OnCombatWon(CombatRoom room)
        {
            if (!Stopped) SandboxSession.NotifyCombatVictory(room);
        }
    }

    private static ActiveSandbox? _active;

    internal static void ConfirmPracticeExit()
    {
        ActiveSandbox? active = _active;
        if (active?.Saved.SandboxNRun is not { } owner || active.Saved.Restoring) return;
        bool isStats = active.IsStatsModeAttempt;
        var dialog = new ConfirmationDialog
        {
            Name = "TrainModeExitPracticeDialog",
            Title = isStats ? "Abandon run?" : "Cancel practice?",
            DialogText = isStats ? "Abandon this Stats Mode run?" : "Leave this practice trial?",
            OkButtonText = isStats ? "Abandon run" : "Leave practice",
            CancelButtonText = "Keep playing",
        };
        dialog.Confirmed += () =>
        {
            if (ReferenceEquals(active, _active))
            {
                if (isStats)
                    active.AbandonRunRequested = true;
                SandboxSession.NotifyCancelled();
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        owner.AddChild(dialog);
        dialog.PopupCentered();
    }

    internal static async Task<SandboxRunSummary> RunAsync(SandboxScenario scenario) =>
        (await RunWithSnapshotAsync(scenario)).Summary;

    internal static async Task<(SandboxRunSummary Summary, string? PostCombatSaveJson, bool AbandonRequested)> RunWithSnapshotAsync(SandboxScenario scenario)
    {
        if (!ModRuntime.Enabled || SandboxSession.BlockPersistence || _active != null)
            throw new InvalidOperationException("Practice is disabled or already running.");

        string targetId = scenario.EffectiveEncounterId;
        var sw = Stopwatch.StartNew();
        ActiveSandbox? active = null;
        try
        {
            RunManager rm = RunManager.Instance;
            bool realShouldSave = scenario.Historical == null && rm.ShouldSave;
            RunState? realState = scenario.Historical?.State ?? rm.DebugOnlyGetState();
            if (realState?.Players.Count != 1 || (scenario.Historical != null
                    ? NGame.Instance?.MainMenu == null || rm.IsInProgress
                    : !rm.IsSingleplayerOrFakeMultiplayer || NRun.Instance == null || rm.DailyTime.HasValue))
                throw new InvalidOperationException("Practice requires a single-player run or a selected history player.");
            Player realPlayer = realState.Players.Single();

            active = new ActiveSandbox { IsStatsModeAttempt = scenario.IsStatsModeAttempt };
            RunContextSwapper.SavedContext saved = active.Saved;
            SandboxSession.Begin();
            _active = active;
            try
            {
                saved.MountProfile();
                saved.Checkpoint("profile");
                SandboxPreparedState prep = SandboxSanitizer.Prepare(scenario);
                (SandboxRunSummary, string?, bool) Cancelled() =>
                    (BuildSummary(scenario, prep, SandboxOutcome.Cancelled, room: null), null, active.AbandonRunRequested);

                await RunContextSwapper.EnterSandboxAsync(saved, prep);
                if (active.Stopped) return Cancelled();
                prep = SandboxSanitizer.PrepareRoom(prep, scenario);
                SpecialFightSession.Activate(scenario.EnemyHpMultiplier, prep.PreparedEncounter, prep.MultiEncounterGroups);
                CombatManager.Instance.CombatWon += active.OnCombatWon;
                MountSandboxBanner(saved.SandboxNRun!.GlobalUi, scenario, active);

                rm.ActionExecutor.Unpause();
                IReadOnlyList<string> notes = await SandboxSanitizer.ApplyMutationsAsync(
                    prep.SandboxState, prep.SandboxPlayer, scenario);
                if (active.Stopped) return Cancelled();
                prep = prep.WithPostMutationBaseline(notes);
                StateSnapshot effectiveState = RunStateRecorder.BuildStateSnapshot(prep.SandboxState, prep.SandboxPlayer);

                AbstractRoom room = CreateSandboxRoom(prep, scenario);
                await rm.EnterRoom(room);
                if (active.Stopped) return Cancelled();
                SandboxOutcome outcome = await SandboxSession.WaitForCompletionAsync();
                if (active.Stopped) return Cancelled();
                // Finish combat-end hooks before measuring the result.
                await saved.SandboxNRun.ToSignal(saved.SandboxNRun.GetTree(), SceneTree.SignalName.ProcessFrame);
                if (active.Stopped) return Cancelled();

                string? postCombatSaveJson = null;
                if (scenario.CapturePostCombatSave && room is CombatRoom combatRoom)
                {
                    if (outcome == SandboxOutcome.Victory)
                    {
                        combatRoom.MarkPreFinished();
                        postCombatSaveJson = SaveManager.ToJson(rm.ToSave(combatRoom));
                    }
                    else if (outcome == SandboxOutcome.Defeat)
                    {
                        postCombatSaveJson = SaveManager.ToJson(rm.ToSave(null));
                    }
                }

                SandboxRunSummary summary = BuildSummary(scenario, prep, outcome, room);
                Log.Info($"[TrainingMode] Practice {targetId} {summary.Outcome} in {sw.ElapsedMilliseconds}ms");
                SandboxRunSummary recorded = RunStateRecorder.RecordSandboxTrial(
                    realState, realPlayer, realShouldSave, scenario, prep, effectiveState, summary);
                return (recorded, postCombatSaveJson, active.AbandonRunRequested);
            }
            finally
            {
                try
                {
                    if (!active.AbortedToMainMenu)
                        await RunContextSwapper.RestoreAssetsAsync(saved);
                }
                finally
                {
                    TeardownActiveSandbox(active);
                }
            }
        }
        catch (RunContextSwapper.VerificationFault)
        {
            throw;
        }
        catch (Exception ex)
        {
            bool blocked = SandboxSession.IsInSandbox;
            Log.Error($"[TrainingMode] Practice failed (target={targetId}, blocked={blocked}, ms={sw.ElapsedMilliseconds}): {ex}");
            if (active?.AbortedToMainMenu != true || blocked)
                ShowFailure(blocked);
            throw;
        }
    }

    internal static bool AbortForMainMenu()
    {
        // A late transition from a disposed trial may never clean up a newer run.
        if (SandboxProfile.IsDetachedCall) return false;
        ActiveSandbox? active = _active;
        if (active == null) return true;
        if (active.Saved.Restoring) return false;
        if (active.Saved.HostScene is not NRun)
        {
            SandboxSession.NotifyCancelled();
            return false;
        }
        active.AbortedToMainMenu = true;
        try
        {
            TeardownActiveSandbox(active);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"[TrainingMode] Practice menu exit failed: {ex}");
            ShowFailure(SandboxSession.IsInSandbox);
            return false;
        }
    }

    private static void TeardownActiveSandbox(ActiveSandbox active)
    {
        RunContextSwapper.SavedContext saved = active.Saved;
        // A menu exit can complete this session from another callback before an await resumes.
        if (!ReferenceEquals(_active, active) || saved.Restoring || saved.Restored) return;
        SpecialFightSession.Clear();
        if (saved.SandboxNRun != null)
            CombatManager.Instance.CombatWon -= active.OnCombatWon;
        RunContextSwapper.Restore(saved);
        SandboxSession.CompleteAndEnd(SandboxOutcome.Cancelled);
        _active = null;
        RunContextSwapper.RefreshRestoredUi(saved);
    }

    private static void ShowFailure(bool blocked)
    {
        if (NGame.Instance is not { } game || !GodotObject.IsInstanceValid(game)) return;
        var dialog = new AcceptDialog
        {
            Title = "Training Mode",
            DialogText = blocked
                ? "Practice could not restore the run. Saving is blocked. Quit and reopen the game before continuing."
                : "Practice could not finish. Your run is unchanged. Close this message to return to play.",
        };
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        game.AddChild(dialog);
        dialog.PopupCentered();
    }

    private static AbstractRoom CreateSandboxRoom(SandboxPreparedState prep, SandboxScenario scenario)
    {
        if (scenario.RoomKind == SandboxRoomKind.Combat)
        {
            var cr = scenario.ParentEventIdOverride != null
                ? new CombatRoom(prep.PreparedEncounter!, prep.SandboxState)
                {
                    ParentEventId = scenario.ParentEventIdOverride,
                    ShouldResumeParentEventAfterCombat = scenario.ShouldResumeParentEventOverride,
                }
                : new CombatRoom(prep.PreparedEncounter!, prep.SandboxState);

            if (scenario.CombatRoomDescriptor is { ExtraRewards.Count: > 0 } desc)
            {
                foreach (var (netId, rewards) in desc.ExtraRewards)
                {
                    Player? p = prep.SandboxState.GetPlayer(netId);
                    if (p == null) continue;
                    foreach (var sr in rewards)
                        cr.AddExtraReward(p, MegaCrit.Sts2.Core.Rewards.Reward.FromSerializable(sr, p));
                }
            }
            return cr;
        }
        return scenario.RoomKind switch
        {
            SandboxRoomKind.Event => new EventRoom(prep.PreparedEvent!),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario.RoomKind)),
        };
    }

    private static void MountSandboxBanner(NGlobalUi globalUi, SandboxScenario scenario, ActiveSandbox active)
    {
        var banner = new PanelContainer
        {
            Name = SandboxBannerName,
            ZIndex = 45,
            MouseFilter = Control.MouseFilterEnum.Stop,
            ClipContents = true,
        };
        banner.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.FrameBg, TrainModeStyle.Gold, borderWidth: 1, radius: 6, padH: 12, padV: 4));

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
            ClipText = true,
            VerticalAlignment = VerticalAlignment.Center,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        banner.TooltipText = label.Text;
        TrainModeStyle.ApplyLabelStyle(label, TrainModeStyle.SizeCaption, TrainModeStyle.Cream, bold: true);
        hbox.AddChild(label);

        Button? endBtn = null;
        Button? cancelBtn = null;
        if (!scenario.IsStatsModeAttempt)
        {
            endBtn = new Button
            {
                Name = "TrainModeEndSandboxButton",
                Text = "End Test",
                TooltipText = "Stop and log a partial result.",
                CustomMinimumSize = new Vector2(88f, 30f),
                FocusMode = Control.FocusModeEnum.None,
            };
            TrainModeStyle.StyleActionButton(endBtn, ActionButtonRole.SafeTest, TrainModeStyle.SizeMicro, minHeight: 30f, radius: 5, padH: 10, padV: 2);
            endBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => { if (!active.Stopped) SandboxSession.NotifyEndedEarly(); }));
            hbox.AddChild(endBtn);

            cancelBtn = new Button
            {
                Name = "TrainModeCancelSandboxButton",
                Text = "Cancel",
                TooltipText = "Discard this trial from results.",
                CustomMinimumSize = new Vector2(74f, 30f),
                FocusMode = Control.FocusModeEnum.None,
            };
            TrainModeStyle.StyleActionButton(cancelBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeMicro, minHeight: 30f, radius: 5, padH: 10, padV: 2);
            cancelBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
            {
                if (ReferenceEquals(_active, active)) SandboxSession.NotifyCancelled();
            }));
            hbox.AddChild(cancelBtn);
        }

        banner.AddChild(hbox);
        globalUi.AddChild(banner);

        Font? measureFont = TrainModeStyle.FontBold;
        Action updatePos = () => PositionBanner(globalUi, banner, label, endBtn, cancelBtn, measureFont);
        globalUi.Resized += updatePos;
        banner.TreeExiting += () =>
        {
            if (GodotObject.IsInstanceValid(globalUi))
                globalUi.Resized -= updatePos;
        };

        updatePos();
        Callable.From(updatePos).CallDeferred();
    }

    private static void PositionBanner(
        NGlobalUi globalUi,
        PanelContainer banner,
        Label label,
        Button? endBtn,
        Button? cancelBtn,
        Font? font)
    {
        if (!GodotObject.IsInstanceValid(globalUi) || !GodotObject.IsInstanceValid(banner))
            return;

        TrainModeStyle.ComputeUpperRightDockBounds(globalUi, out float topY, out float rightEdge, out _);
        float maxAllowedW = Math.Max(300f, rightEdge - Math.Min(420f, rightEdge - 300f));

        Font? measureFont = font ?? label.GetThemeDefaultFont();
        float textW = measureFont != null
            ? measureFont.GetStringSize(label.Text, HorizontalAlignment.Left, -1, TrainModeStyle.SizeCaption).X + 6f
            : label.Text.Length * 9f;
        float btnW = 0f;
        if (endBtn != null && cancelBtn != null)
            btnW = Math.Max(88f, endBtn.GetCombinedMinimumSize().X) + 8f + Math.Max(74f, cancelBtn.GetCombinedMinimumSize().X);
        float desiredW = textW + btnW + 38f; // 24f margins + 8f separation + 6f buffer
        float w = Math.Min(desiredW, maxAllowedW);
        float labelCapW = Math.Max(60f, w - btnW - 38f);

        label.CustomMinimumSize = new Vector2(labelCapW, 0f);
        float h = Math.Clamp(banner.GetCombinedMinimumSize().Y, 36f, 44f);
        banner.CustomMinimumSize = new Vector2(w, h);
        banner.Size = new Vector2(w, h);
        banner.GlobalPosition = new Vector2(Math.Max(16f, rightEdge - w), topY);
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

        string encounterId = scenario.EffectiveEncounterId;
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
            preStartStolenLoot: prep.PreStartStolenLoot,
            isSameSeedReplay: scenario.PreserveRealSeed);
    }
}

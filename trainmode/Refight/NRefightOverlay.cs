using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.UI;

namespace TrainMode.Refight;

/// <summary>
/// Full-width IOverlayScreen for post-fight Refight analysis and optional opt-in result
/// acceptance. Keeps the pre-combat snapshot intact across unlimited alt-seed and same-seed
/// retries while displaying the actual REAL outcome row alongside all trials.
/// </summary>
internal sealed partial class NRefightOverlay : Control, IOverlayScreen
{
    public NetScreenType ScreenType => NetScreenType.None;
    public bool UseSharedBackstop => true;
    public Control? DefaultFocusedControl => _altSeedBtn;

    internal static NRefightOverlay? ActiveOverlay { get; private set; }

    private readonly RefightController.RefightSessionSnapshot _snapshot;
    private readonly RunState _runState;
    private readonly bool _isDefeatIntercept;
    private readonly CombatGuide _combatGuide;

    private Button _altSeedBtn = null!;
    private Button _sameSeedBtn = null!;
    private Button _rightBtn = null!;
    private PanelContainer? _acceptBestBar;
    private Button? _acceptBestBtn;
    private SandboxRunSummary? _bestWinningRefight;
    private NComparisonSummaryTable _comparisonTable = null!;
    private NOutcomeRangeStrip _rangeStrip = null!;
    private NTrialHistoryTable _historyTable = null!;
    private Label _emptyHintLabel = null!;
    private bool _busy;
    private bool _closed;

    public void AfterOverlayOpened() { }

    public void AfterOverlayShown()
    {
        Visible = true;
        ProcessMode = ProcessModeEnum.Inherit;
    }

    public void AfterOverlayHidden()
    {
        Visible = false;
        ProcessMode = ProcessModeEnum.Disabled;
        CombatMonsterHoverHost.HideAll();
    }

    public void AfterOverlayClosed()
    {
        _closed = true;
        Visible = false;
        ProcessMode = ProcessModeEnum.Disabled;
        CombatMonsterHoverHost.HideAll();
        if (ActiveOverlay == this)
            ActiveOverlay = null;
        RefightController.RefreshFloatingUi();
        this.QueueFreeSafely();
    }

    internal static void Open(
        RefightController.RefightSessionSnapshot snapshot,
        RunState runState,
        bool isDefeatIntercept)
    {
        if (ActiveOverlay != null && GodotObject.IsInstanceValid(ActiveOverlay))
            return;

        NOverlayStack? stack = NOverlayStack.Instance;
        if (stack == null)
            return;

        var overlay = new NRefightOverlay(snapshot, runState, isDefeatIntercept);
        ActiveOverlay = overlay;
        stack.Push(overlay);
    }

    private NRefightOverlay(
        RefightController.RefightSessionSnapshot snapshot,
        RunState runState,
        bool isDefeatIntercept)
    {
        _snapshot = snapshot;
        _runState = runState;
        _isDefeatIntercept = isDefeatIntercept;
        _combatGuide = GuideResolver.BuildCombatGuide(snapshot.CanonicalEncounter, runState);

        Name = "TrainModeRefightOverlay";
        AnchorLeft = 0f;
        AnchorTop = 0f;
        AnchorRight = 1f;
        AnchorBottom = 1f;
        OffsetTop = 80f;
        MouseFilter = MouseFilterEnum.Stop;

        BuildLayout();
        RefreshResults();
    }

    private void BuildLayout()
    {
        var backdrop = new ColorRect
        {
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
            Color = TrainModeStyle.BackdropColor,
            MouseFilter = MouseFilterEnum.Stop,
        };
        AddChild(backdrop);

        var outerMargin = new MarginContainer
        {
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
        };
        outerMargin.AddThemeConstantOverride("margin_left", 32);
        outerMargin.AddThemeConstantOverride("margin_right", 32);
        outerMargin.AddThemeConstantOverride("margin_top", 24);
        outerMargin.AddThemeConstantOverride("margin_bottom", 16);
        AddChild(outerMargin);

        var rootVbox = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        rootVbox.AddThemeConstantOverride("separation", 12);
        outerMargin.AddChild(rootVbox);

        BuildCondensedTopBar(rootVbox);
        BuildAcceptBestBar(rootVbox);
        BuildResultsCard(rootVbox);
    }

    private void BuildCondensedTopBar(VBoxContainer rootVbox)
    {
        var topCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        TrainModeStyle.StyleFramePanel(
            topCard,
            _isDefeatIntercept ? TrainModeStyle.LossRed : TrainModeStyle.FrameBorder,
            radius: 10, padH: 18, padV: 14);
        rootVbox.AddChild(topCard);

        var topHbox = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        topHbox.AddThemeConstantOverride("separation", 16);
        topCard.AddChild(topHbox);

        List<MonsterModel> previewModels = _combatGuide.Monsters
            .Where(m => m.CanonicalMonster != null)
            .Select(m => m.CanonicalMonster!)
            .ToList();
        if (previewModels.Count > 0)
        {
            const float portraitW = 104f;
            const float portraitH = 72f;
            Panel portraitFrame = MonsterPortraitHelper.CreatePortraitFrame(
                "TrainModeRefightPortrait",
                width: portraitW,
                height: portraitH,
                bgColor: TrainModeStyle.CardBg,
                borderColor: TrainModeStyle.FrameBorder,
                radius: 8,
                mouseFilter: MouseFilterEnum.Stop);
            portraitFrame.TooltipText = "Hover to view monster behavior graph";
            topHbox.AddChild(portraitFrame);
            MonsterPortraitHelper.PopulateWhenInTree(
                portraitFrame, previewModels, portraitW, portraitH, dimmed: false, maxShown: 3, pad: 4f, maxScale: 1.0f);
            CombatMonsterHoverHost.AttachPortraitHover(
                portraitFrame,
                () => _combatGuide.Monsters,
                this,
                _runState);
        }

        var infoCol = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        infoCol.AddThemeConstantOverride("separation", 6);
        topHbox.AddChild(infoCol);

        var hdrRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        hdrRow.AddThemeConstantOverride("separation", 10);
        infoCol.AddChild(hdrRow);

        hdrRow.AddChild(TrainModeStyle.MakeBadgePill(
            $"FLOOR {_snapshot.Floor.ToString(CultureInfo.InvariantCulture)}",
            new Color("162632"),
            TrainModeStyle.Gold,
            TrainModeStyle.Gold,
            TrainModeStyle.SizeCaption));

        var titleLbl = new Label
        {
            Text = _isDefeatIntercept
                ? $"Defeat Intercepted — Refight {_snapshot.EncounterName}"
                : $"Post-Fight Refight — {_snapshot.EncounterName}",
            VerticalAlignment = VerticalAlignment.Center,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        TrainModeStyle.ApplyLabelStyle(
            titleLbl,
            TrainModeStyle.SizePageTitle,
            _isDefeatIntercept ? TrainModeStyle.LossCoral : TrainModeStyle.Gold,
            bold: true,
            titleFont: true);
        hdrRow.AddChild(titleLbl);

        if (InvalidatedRunRegistry.IsCurrentRunInvalidated())
        {
            hdrRow.AddChild(TrainModeStyle.MakeBadgePill(
                "INVALID RUN",
                new Color("4A230D"),
                TrainModeStyle.WarnAmber,
                new Color("FFE5A3"),
                TrainModeStyle.SizeMicro));
        }

        // Real outcome line
        string realSummaryText = _snapshot.RealOutcome != null
            ? $"REAL FIGHT: {TrialTableLogic.FormatOutcome(_snapshot.RealOutcome)} · " +
              $"{TrialTableLogic.FormatHpDelta(_snapshot.RealOutcome)} HP " +
              $"({_snapshot.RealOutcome.StartHp}→{_snapshot.RealOutcome.EndHpFinal}/{_snapshot.RealOutcome.EndMaxHp}) · " +
              $"{_snapshot.RealOutcome.TurnsTaken}t"
            : "REAL FIGHT: recorded";
        var realLbl = new Label
        {
            Name = "TrainModeRefightRealSummary",
            Text = realSummaryText,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        Color realColor = _snapshot.RealOutcome?.Outcome == SandboxOutcome.Defeat
            ? TrainModeStyle.LossCoral
            : TrainModeStyle.HealAqua;
        TrainModeStyle.ApplyLabelStyle(realLbl, TrainModeStyle.SizeBody, realColor, bold: true);
        infoCol.AddChild(realLbl);

        // Universal Action Bar: LEFT SafeTest | MIDDLE Retry Same Seed | RIGHT RealCommit/Close
        var actionRow = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        actionRow.AddThemeConstantOverride("separation", 10);
        topHbox.AddChild(actionRow);

        _altSeedBtn = new Button
        {
            Name = "TrainModeRefightAltSeedBtn",
            Text = "Refight (Alt Seed)",
            TooltipText = "Replay this exact pre-combat state on a fresh alternative seed without changing your real run.",
            CustomMinimumSize = new Vector2(210f, 50f),
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.StyleActionButton(_altSeedBtn, ActionButtonRole.SafeTest, TrainModeStyle.SizeActionButton, minHeight: 50f);
        _altSeedBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => RunRefightAsync(sameSeed: false)));
        actionRow.AddChild(_altSeedBtn);

        _sameSeedBtn = new Button
        {
            Name = "TrainModeRefightSameSeedBtn",
            Text = "Retry Same Seed",
            TooltipText = "Replay this exact pre-combat state on the real fight's own seed to test another line.",
            CustomMinimumSize = new Vector2(180f, 50f),
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.StyleActionButton(_sameSeedBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeActionButton, minHeight: 50f);
        _sameSeedBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => RunRefightAsync(sameSeed: true)));
        actionRow.AddChild(_sameSeedBtn);

        if (_isDefeatIntercept)
        {
            _rightBtn = new Button
            {
                Name = "TrainModeRefightAcceptDefeatBtn",
                Text = "Accept Defeat (Game Over)",
                TooltipText = "Proceed to the normal Game Over screen and finalize this defeat.",
                CustomMinimumSize = new Vector2(246f, 50f),
                FocusMode = FocusModeEnum.None,
            };
            TrainModeStyle.StyleActionButton(_rightBtn, ActionButtonRole.RealCommit, TrainModeStyle.SizeActionButton, minHeight: 50f);
            _rightBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
            {
                if (!_busy)
                    RefightController.CommitRealDefeat(this);
            }));
        }
        else
        {
            _rightBtn = new Button
            {
                Name = "TrainModeRefightCloseBtn",
                Text = "Keep Real Result & Close",
                TooltipText = "Return to the real run without changing its outcome.",
                CustomMinimumSize = new Vector2(236f, 50f),
                FocusMode = FocusModeEnum.None,
            };
            TrainModeStyle.StyleActionButton(_rightBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 50f);
            _rightBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
            {
                if (!_busy && !_closed)
                    NOverlayStack.Instance?.Remove(this);
            }));
        }
        actionRow.AddChild(_rightBtn);
    }

    private void BuildAcceptBestBar(VBoxContainer rootVbox)
    {
        var bar = new PanelContainer
        {
            Name = "TrainModeRefightAcceptBestBar",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Visible = false,
        };
        TrainModeStyle.StyleCardPanel(bar, TrainModeStyle.WarnAmber, radius: 8, padH: 16, padV: 10);
        rootVbox.AddChild(bar);
        _acceptBestBar = bar;

        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 12);
        bar.AddChild(row);

        var noteLbl = new Label
        {
            Text = "Rule Override Active — Accepting a winning refight replaces this combat's outcome and permanently marks the run INVALID (no unlocks, achievements, run history, or metrics).",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
        };
        TrainModeStyle.ApplyLabelStyle(noteLbl, TrainModeStyle.SizeCaption, new Color("FFDCA0"), bold: true);
        row.AddChild(noteLbl);

        var acceptBtn = new Button
        {
            Name = "TrainModeRefightAcceptBestBtn",
            Text = "Accept Winning Refight & Continue",
            CustomMinimumSize = new Vector2(310f, 44f),
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.StyleActionButton(acceptBtn, ActionButtonRole.OverrideWarning, TrainModeStyle.SizeTableCell, minHeight: 44f);
        acceptBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            if (!_busy && _bestWinningRefight != null)
                AcceptRowAsync(_bestWinningRefight);
        }));
        row.AddChild(acceptBtn);
        _acceptBestBtn = acceptBtn;
    }

    private void BuildResultsCard(VBoxContainer rootVbox)
    {
        var card = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        TrainModeStyle.StyleFramePanel(card, TrainModeStyle.FrameBorder, radius: 10, padH: 18, padV: 14);
        rootVbox.AddChild(card);

        var vbox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        vbox.AddThemeConstantOverride("separation", 10);
        card.AddChild(vbox);

        var hdr = new Label
        {
            Text = "Refight Comparison & Trial History (100% Exact Pre-Combat Snapshot)",
        };
        TrainModeStyle.ApplyLabelStyle(hdr, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Gold, bold: true, titleFont: true);
        vbox.AddChild(hdr);

        _emptyHintLabel = new Label
        {
            Text = "No refights recorded yet. Click Refight (Alt Seed) or Retry Same Seed above to test alternative lines or luck.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(_emptyHintLabel, TrainModeStyle.SizeBody, TrainModeStyle.MutedGray);
        vbox.AddChild(_emptyHintLabel);

        _comparisonTable = new NComparisonSummaryTable();
        vbox.AddChild(_comparisonTable);

        _rangeStrip = new NOutcomeRangeStrip();
        vbox.AddChild(_rangeStrip);

        _historyTable = new NTrialHistoryTable(
            showCandidateColumn: true,
            showSourceColumn: true,
            onToggleCancelled: OnToggleCancelled,
            onAcceptRow: TrainModeConfig.AllowAcceptRefightResult ? OnAcceptRowClicked : null,
            canAcceptRow: CanAcceptSummary);
        vbox.AddChild(_historyTable);
    }

    internal void RefreshResults()
    {
        var nonRealTrials = _snapshot.AltSeeds.History.ToList();
        var allWithReal = new List<SandboxRunSummary>(1 + nonRealTrials.Count);
        if (_snapshot.RealOutcome != null)
            allWithReal.Add(_snapshot.RealOutcome);
        allWithReal.AddRange(nonRealTrials);

        bool canOptIn = TrainModeConfig.AllowAcceptRefightResult;
        _historyTable.SetAcceptHandler(
            canOptIn ? CanAcceptSummary : null,
            canOptIn ? OnAcceptRowClicked : null);

        SandboxRunSummary? latest = _snapshot.AltSeeds.LastSummary;
        _comparisonTable.UpdateGroups(allWithReal, highlightedTrial: latest);
        _rangeStrip.UpdateHistory(
            nonRealTrials,
            AltSeedSession.ComputeOutcomeRangeStats(nonRealTrials),
            highlightedTrial: latest,
            realOverlay: _snapshot.RealOutcome);
        _historyTable.SetHistory(allWithReal, highlightedTrial: latest);
        _emptyHintLabel.Visible = nonRealTrials.Count == 0;

        _bestWinningRefight = nonRealTrials
            .Where(CanAcceptSummary)
            .OrderByDescending(s => s.EndHpFinal)
            .ThenBy(s => s.PotionsUsed.Count)
            .ThenBy(s => s.TurnsTaken)
            .FirstOrDefault();

        if (_acceptBestBar != null && GodotObject.IsInstanceValid(_acceptBestBar))
        {
            _acceptBestBar.Visible = canOptIn && _bestWinningRefight != null;
            if (_bestWinningRefight != null && _acceptBestBtn != null && GodotObject.IsInstanceValid(_acceptBestBtn))
            {
                string kindTag = _bestWinningRefight.IsSameSeedReplay ? "Same Seed" : "Alt Seed";
                _acceptBestBtn.Text = $"Accept Best Win ({kindTag} · End {_bestWinningRefight.EndHpFinal} HP)";
            }
        }
    }

    private bool CanAcceptSummary(SandboxRunSummary s)
    {
        if (!TrainModeConfig.AllowAcceptRefightResult || s.IsReal || s.IsCancelledEffective)
            return false;
        if (s.Outcome != SandboxOutcome.Victory || string.IsNullOrEmpty(s.TrialId))
            return false;
        return _snapshot.WinningPostCombatSavesByTrialId.ContainsKey(s.TrialId);
    }

    private void OnToggleCancelled(SandboxRunSummary summary, bool isCancelled)
    {
        if (summary.IsReal)
            return;
        _snapshot.AltSeeds.SetTrialCancelled(summary, isCancelled);
        Core.RunStateRecorder.SetTrialCancelled(summary.TrialId, isCancelled);
        RefreshResults();
    }

    private void OnAcceptRowClicked(SandboxRunSummary summary)
    {
        if (!_busy && CanAcceptSummary(summary))
            AcceptRowAsync(summary);
    }

    private async void RunRefightAsync(bool sameSeed)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            await RefightController.RunRefightAsync(_snapshot, sameSeed);
            if (GodotObject.IsInstanceValid(this))
                RefreshResults();
        }
        catch (Exception ex)
        {
            Log.Error($"[TrainingMode] Post-fight refight failed: {ex}");
        }
        finally
        {
            if (GodotObject.IsInstanceValid(this))
                SetBusy(false);
        }
    }

    private async void AcceptRowAsync(SandboxRunSummary chosenWin)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            await RefightController.AcceptRefightAndContinueAsync(_snapshot, chosenWin, this);
        }
        catch (Exception ex)
        {
            Log.Error($"[TrainingMode] Accept refight failed: {ex}");
        }
        finally
        {
            if (GodotObject.IsInstanceValid(this))
                SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (GodotObject.IsInstanceValid(_altSeedBtn)) _altSeedBtn.Disabled = busy;
        if (GodotObject.IsInstanceValid(_sameSeedBtn)) _sameSeedBtn.Disabled = busy;
        if (GodotObject.IsInstanceValid(_rightBtn)) _rightBtn.Disabled = busy;
        if (_acceptBestBtn != null && GodotObject.IsInstanceValid(_acceptBestBtn))
            _acceptBestBtn.Disabled = busy;
    }
}

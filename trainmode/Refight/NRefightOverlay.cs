using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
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

internal sealed partial class NRefightOverlay : Control, IOverlayScreen
{
    public NetScreenType ScreenType => NetScreenType.None;
    public bool UseSharedBackstop => true;
    public Control? DefaultFocusedControl => _altSeedBtn;

    internal static NRefightOverlay? ActiveOverlay { get; private set; }

    private readonly RefightController.RefightSessionSnapshot _snapshot;
    private readonly RunState _runState;
    private CombatGuide _combatGuide;

    private OptionButton _enemyHpSelect = null!;
    private Button _altSeedBtn = null!;
    private Button _sameSeedBtn = null!;
    private Button _rightBtn = null!;
    private NComparisonSummaryTable _comparisonTable = null!;
    private NOutcomeRangeStrip _rangeStrip = null!;
    private NTrialHistoryTable _historyTable = null!;
    private Label _errorLabel = null!;
    private Label _emptyHintLabel = null!;
    private Label? _doubleOrNothingLabel;
    private bool _busy;
    private bool _closed;

    private decimal ActiveHpMultiplier => SpecialFightLogic.GetMultiplierAt(_snapshot.AltSeeds.SelectedHpMultiplierIndex);

    private string ActiveTargetEncounterId =>
        ActiveHpMultiplier > 1m
            ? SpecialFightLogic.BuildEncounterKey(new[] { _snapshot.EncounterId }, ActiveHpMultiplier)
            : _snapshot.EncounterId;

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
        RunState runState)
    {
        if (ActiveOverlay != null && GodotObject.IsInstanceValid(ActiveOverlay))
            return;

        NOverlayStack? stack = NOverlayStack.Instance;
        if (stack == null)
            return;

        var overlay = new NRefightOverlay(snapshot, runState);
        ActiveOverlay = overlay;
        stack.Push(overlay);
    }

    private NRefightOverlay(
        RefightController.RefightSessionSnapshot snapshot,
        RunState runState)
    {
        _snapshot = snapshot;
        _runState = runState;
        _combatGuide = GuideResolver.BuildCombatGuide(snapshot.CanonicalEncounter, runState, ActiveHpMultiplier);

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
        outerMargin.AddThemeConstantOverride("margin_top", 74);
        outerMargin.AddThemeConstantOverride("margin_bottom", 16);
        AddChild(outerMargin);

        var rootVbox = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        rootVbox.AddThemeConstantOverride("separation", 12);
        outerMargin.AddChild(rootVbox);

        BuildCondensedTopBar(rootVbox);
        _errorLabel = TrainModeStyle.CreateErrorNotice("TrainModeRefightError");
        rootVbox.AddChild(_errorLabel);
        BuildResultsCard(rootVbox);
    }

    private void BuildCondensedTopBar(VBoxContainer rootVbox)
    {
        var topCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        TrainModeStyle.StyleFramePanel(
            topCard,
            TrainModeStyle.FrameBorder,
            radius: 10, padH: 18, padV: 14);
        rootVbox.AddChild(topCard);

        var topHbox = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        topHbox.AddThemeConstantOverride("h_separation", 16);
        topHbox.AddThemeConstantOverride("v_separation", 8);
        topCard.AddChild(topHbox);

        List<MonsterModel> previewModels = _combatGuide.Monsters
            .Where(m => m.CanonicalMonster != null)
            .Select(m => m.CanonicalMonster!)
            .ToList();
        if (previewModels.Count > 0)
        {
            const float portraitW = 112f;
            const float portraitH = 74f;
            Panel portraitFrame = MonsterPortraitHelper.CreatePortraitFrame(
                "TrainModeRefightPortrait",
                width: portraitW,
                height: portraitH,
                bgColor: TrainModeStyle.CardBg,
                borderColor: TrainModeStyle.FrameBorder,
                radius: 8,
                mouseFilter: MouseFilterEnum.Stop);
            portraitFrame.TooltipText = "Hover to view enemy moves and HP";
            topHbox.AddChild(portraitFrame);
            MonsterPortraitHelper.PopulateWhenInTree(
                portraitFrame, previewModels, portraitW, portraitH, dimmed: false, maxShown: 3, pad: 4f, maxScale: 1.05f);
            CombatMonsterHoverHost.AttachPortraitHover(
                portraitFrame,
                () => _combatGuide.Monsters,
                this,
                _runState);
        }

        var infoCol = new VBoxContainer
        {
            CustomMinimumSize = new Vector2(280f, 0f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        infoCol.AddThemeConstantOverride("separation", 4);
        topHbox.AddChild(infoCol);

        var hdrRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        hdrRow.AddThemeConstantOverride("separation", 10);
        infoCol.AddChild(hdrRow);

        var titleLbl = new Label
        {
            Text = _snapshot.EncounterName,
            ClipText = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = _snapshot.EncounterName,
            VerticalAlignment = VerticalAlignment.Center,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        TrainModeStyle.ApplyLabelStyle(
            titleLbl,
            TrainModeStyle.SizePageTitle,
            TrainModeStyle.Cream,
            bold: true,
            titleFont: true);
        hdrRow.AddChild(titleLbl);

        if (StatsMode.StatsModeController.IsCurrentRunModified())
        {
            hdrRow.AddChild(TrainModeStyle.MakeBadgePill(
                StatsMode.StatsModeController.ActiveConfig.FormatBadgeText().ToUpperInvariant(),
                new Color("282414"),
                TrainModeStyle.Gold,
                TrainModeStyle.Gold,
                TrainModeStyle.SizeMicro));
        }
        else if (InvalidatedRunRegistry.IsCurrentRunInvalidated())
        {
            hdrRow.AddChild(TrainModeStyle.MakeBadgePill(
                "INVALID RUN",
                new Color("4A230D"),
                TrainModeStyle.WarnAmber,
                new Color("FFE5A3"),
                TrainModeStyle.SizeMicro));
        }

        // Real outcome line (always visible regardless of Practice HP multiplier)
        string realSummaryText;
        if (_snapshot.RealOutcome != null)
        {
            string turnsText = _snapshot.RealOutcome.TurnsTaken == 1
                ? "1 turn"
                : $"{_snapshot.RealOutcome.TurnsTaken.ToString(CultureInfo.InvariantCulture)} turns";
            realSummaryText =
                $"RESULT: {TrialTableLogic.FormatOutcome(_snapshot.RealOutcome)} · " +
                $"{TrialTableLogic.FormatHpDelta(_snapshot.RealOutcome)} HP · {turnsText}";
        }
        else
        {
            realSummaryText = "RESULT: recorded";
        }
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

        bool showDoubleOrNothing = _snapshot.RealOutcome?.IsWin == true &&
                                   !StatsMode.StatsModeController.ActiveConfig.UsesDoubleFight;
        if (showDoubleOrNothing)
        {
            _doubleOrNothingLabel = new Label
            {
                Name = "TrainModeRefightDoubleOrNothingStatus",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            TrainModeStyle.ApplyLabelStyle(_doubleOrNothingLabel, TrainModeStyle.SizeMicro, TrainModeStyle.Gold);
            infoCol.AddChild(_doubleOrNothingLabel);
        }

        var actionRow = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        actionRow.AddThemeConstantOverride("separation", 10);
        topHbox.AddChild(actionRow);

        var hpLbl = new Label
        {
            Text = "Practice HP",
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(hpLbl, TrainModeStyle.SizeMicro, TrainModeStyle.MutedGray);
        actionRow.AddChild(hpLbl);

        _enemyHpSelect = new OptionButton
        {
            Name = "TrainModeRefightEnemyHpSelect",
            TooltipText = "Practice enemy starting HP multiplier (1×, 1.5×, 2×, 3×, 5×). Your real fight result is unchanged.",
            CustomMinimumSize = new Vector2(106f, 52f),
            FocusMode = FocusModeEnum.All,
        };
        for (int i = 0; i < SpecialFightLogic.HpMultipliers.Count; i++)
            _enemyHpSelect.AddItem(SpecialFightLogic.FormatMultiplierOptionLabel(SpecialFightLogic.HpMultipliers[i]), i);
        TrainModeStyle.StyleOptionButton(_enemyHpSelect, TrainModeStyle.SizeCaption, minHeight: 52f);
        _enemyHpSelect.Select(_snapshot.AltSeeds.SelectedHpMultiplierIndex);
        _enemyHpSelect.Connect(OptionButton.SignalName.ItemSelected, Callable.From<long>(OnEnemyHpSelected));
        actionRow.AddChild(_enemyHpSelect);

        bool wonRealFight = _snapshot.RealOutcome?.IsWin == true &&
                            !StatsMode.StatsModeController.ActiveConfig.UsesDoubleFight;
        _altSeedBtn = new Button
        {
            Name = "TrainModeRefightAltSeedBtn",
            Text = wonRealFight ? "Double or Nothing (fresh seed)" : "Simulate (fresh seed)",
            TooltipText = wonRealFight
                ? "A second victory on a fresh seed tests repeatability under identical starting conditions. The original run is unchanged."
                : "Simulate this fight from the original pre-fight state on a new seed.",
            CustomMinimumSize = new Vector2(wonRealFight ? 260f : 210f, 52f),
            FocusMode = FocusModeEnum.All,
        };
        TrainModeStyle.StyleActionButton(_altSeedBtn, ActionButtonRole.SafeTest, TrainModeStyle.SizeActionButton, minHeight: 52f);
        _altSeedBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => RunRefightAsync(sameSeed: false)));
        actionRow.AddChild(_altSeedBtn);

        _sameSeedBtn = new Button
        {
            Name = "TrainModeRefightSameSeedBtn",
            Text = "Replay (original seed)",
            TooltipText = "Simulate this fight from the original pre-fight state using the real fight's seed.",
            CustomMinimumSize = new Vector2(214f, 52f),
            FocusMode = FocusModeEnum.All,
        };
        TrainModeStyle.StyleActionButton(_sameSeedBtn, ActionButtonRole.SafeTest, TrainModeStyle.SizeActionButton, minHeight: 52f);
        _sameSeedBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => RunRefightAsync(sameSeed: true)));
        actionRow.AddChild(_sameSeedBtn);

        _rightBtn = new Button
        {
            Name = "TrainModeRefightCloseBtn",
            Text = "Close",
            TooltipText = "Return to your run.",
            CustomMinimumSize = new Vector2(110f, 52f),
            FocusMode = FocusModeEnum.All,
        };
        TrainModeStyle.StyleActionButton(_rightBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 52f);
        _rightBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            if (!_busy && !_closed)
                NOverlayStack.Instance?.Remove(this);
        }));
        actionRow.AddChild(_rightBtn);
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
            Text = "Fight history",
        };
        TrainModeStyle.ApplyLabelStyle(hdr, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Gold, bold: true, titleFont: true);
        vbox.AddChild(hdr);

        _emptyHintLabel = new Label
        {
            Text = "No practice logged at this HP multiplier.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(_emptyHintLabel, TrainModeStyle.SizeBody, TrainModeStyle.MutedGray);
        vbox.AddChild(_emptyHintLabel);

        var results = TrainModeStyle.AddResultsScroll(vbox);
        _comparisonTable = new NComparisonSummaryTable(TablePresentationContext.Refight);
        results.AddChild(_comparisonTable);

        _rangeStrip = new NOutcomeRangeStrip(context: TablePresentationContext.Refight);
        results.AddChild(_rangeStrip);

        _historyTable = new NTrialHistoryTable(
            showCandidateColumn: false,
            showSourceColumn: true,
            onToggleCancelled: OnToggleCancelled);
        results.AddChild(_historyTable);
    }

    internal void RefreshResults()
    {
        string encounterId = ActiveTargetEncounterId;
        var practice = _snapshot.AltSeeds.History.Where(t => t.EncounterId == encounterId).ToList();
        SandboxRunSummary? real = _snapshot.RealOutcome?.EncounterId == encounterId ? _snapshot.RealOutcome : null;

        // Build in true chronological order: pre-fight practice -> real fight -> post-fight refights.
        var allWithReal = new List<SandboxRunSummary>(practice.Count + (real != null ? 1 : 0));
        foreach (SandboxRunSummary p in practice)
        {
            if (p.SourceKind is not (TrialSourceKind.PostFightRefight or TrialSourceKind.PostFightSameSeed))
                allWithReal.Add(p);
        }
        if (real != null)
            allWithReal.Add(real);
        foreach (SandboxRunSummary p in practice)
        {
            if (p.SourceKind is TrialSourceKind.PostFightRefight or TrialSourceKind.PostFightSameSeed)
                allWithReal.Add(p);
        }

        SandboxRunSummary? latest = practice.LastOrDefault();
        _comparisonTable.UpdateGroups(allWithReal, highlightedTrial: latest);
        _rangeStrip.UpdateHistory(practice, AltSeedSession.ComputeOutcomeRangeStats(practice),
            highlightedTrial: latest, realOverlay: real);
        _historyTable.SetHistory(allWithReal, highlightedTrial: latest);
        _emptyHintLabel.Visible = practice.Count == 0;
        if (_doubleOrNothingLabel != null && GodotObject.IsInstanceValid(_doubleOrNothingLabel))
        {
            string? realEncId = _snapshot.RealOutcome?.EncounterId;
            bool sameMultiplier = string.Equals(realEncId, encounterId, StringComparison.Ordinal);
            if (sameMultiplier)
            {
                DoubleOrNothingSummary don = StatsModeLogic.SummarizeDoubleOrNothing(practice, encounterId);
                _doubleOrNothingLabel.Text = don.FreshCompleted > 0
                    ? $"{don.FormatHeader()} · {don.FormatRecord()}"
                    : $"{don.FormatHeader()} · Original victory on original seed";
                _doubleOrNothingLabel.Visible = true;
            }
            else
            {
                _doubleOrNothingLabel.Text = "Double or Nothing applies at the real fight's enemy HP multiplier.";
                _doubleOrNothingLabel.Visible = true;
            }
        }
    }

    private void OnEnemyHpSelected(long idx)
    {
        _snapshot.AltSeeds.SelectedHpMultiplierIndex = checked((int)idx);
        _combatGuide = GuideResolver.BuildCombatGuide(_snapshot.CanonicalEncounter, _runState, ActiveHpMultiplier);
        RefreshResults();
    }

    private void OnToggleCancelled(SandboxRunSummary summary, bool isCancelled)
    {
        if (summary.IsReal)
            return;
        _snapshot.AltSeeds.SetTrialCancelled(summary, isCancelled);
        Core.RunStateRecorder.SetTrialCancelled(summary.TrialId, isCancelled);
        Staging.PostCombatDebriefHost.RefreshAfterPracticeMutation(_snapshot.EncounterId, _snapshot.AltSeeds.History);
        RefreshResults();
    }

    private async void RunRefightAsync(bool sameSeed)
    {
        if (_busy || _closed) return;
        _errorLabel.Visible = false;
        SetBusy(true);
        try
        {
            await RefightController.RunRefightAsync(_snapshot, sameSeed, ActiveHpMultiplier);
            if (!_closed && GodotObject.IsInstanceValid(this))
                RefreshResults();
        }
        catch (Exception ex)
        {
            Log.Error($"[TrainingMode] Post-fight refight failed: {ex}");
            TrainModeStyle.ShowFailure(_errorLabel, "Refight failed", ex);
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
        if (GodotObject.IsInstanceValid(_enemyHpSelect)) _enemyHpSelect.Disabled = busy;
        if (GodotObject.IsInstanceValid(_altSeedBtn)) _altSeedBtn.Disabled = busy;
        if (GodotObject.IsInstanceValid(_sameSeedBtn)) _sameSeedBtn.Disabled = busy;
        if (GodotObject.IsInstanceValid(_rightBtn)) _rightBtn.Disabled = busy;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;
using TrainMode.UI;
using TrainMode.WhatIf;

namespace TrainMode.Staging;

/// <summary>
/// Pre-entry staging UI displayed after committing to a map node / event fight and before any
/// real-seed room/combat/event RNG executes. Implements STS2's IOverlayScreen and integrates with
/// NOverlayStack / ActiveScreenContext while leaving TopBar interactive.
/// </summary>
internal sealed partial class NStagingScreen : Control, IOverlayScreen
{
    public NetScreenType ScreenType => NetScreenType.None;
    public bool UseSharedBackstop => true;
    public Control? DefaultFocusedControl => _enterRealBtn;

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
    }

    public void AfterOverlayClosed()
    {
        Visible = false;
        ProcessMode = ProcessModeEnum.Disabled;
        this.QueueFreeSafely();
    }
    private readonly AbstractRoom _room;
    private readonly RunState _runState;
    private readonly AltSeedSession _altSeeds;
    private readonly Action _onEnterReal;
    private readonly Func<string, bool, System.Threading.Tasks.Task> _onRunAltSeed;
    private readonly StateSnapshot _currentStateSnapshot;
    private readonly string? _encounterId;
    private readonly LastCardChoiceContext? _lastCardChoice;

    private RichTextLabel _guideLabel = null!;
    private NMatchScopeBar _scopeBar = null!;
    private StateMatchScope _activeScope = StateMatchScope.CurrentSession;
    private Label _emptyHintLabel = null!;
    private NComparisonSummaryTable _comparisonTable = null!;
    private NOutcomeRangeStrip _rangeStrip = null!;
    private NTrialHistoryTable _historyTable = null!;
    private Button _practiceBtn = null!;
    private Button _replayBtn = null!;
    private Button? _lastChoiceBtn;
    private Button _enterRealBtn = null!;
    private bool _busy;

    public NStagingScreen(
        AbstractRoom room,
        RunState runState,
        AltSeedSession altSeeds,
        string guideText,
        Action onEnterReal,
        Func<string, bool, System.Threading.Tasks.Task> onRunAltSeed)
    {
        _room = room;
        _runState = runState;
        _altSeeds = altSeeds;
        _onEnterReal = onEnterReal;
        _onRunAltSeed = onRunAltSeed;
        Player me = LocalContext.GetMe(runState)!;
        _currentStateSnapshot = RunStateRecorder.BuildStateSnapshot(runState, me);
        _encounterId = (_room as CombatRoom)?.Encounter?.Id.Entry;
        _lastCardChoice = _room is CombatRoom ? LastCardChoiceResolver.TryResolve(runState, me) : null;

        Name = "TrainModeStagingScreen";
        AnchorLeft = 0f;
        AnchorTop = 0f;
        AnchorRight = 1f;
        AnchorBottom = 1f;
        OffsetTop = 80f; // Leave TopBar interactive (Deck, Map, Settings, Potions, Relics).
        MouseFilter = MouseFilterEnum.Stop;

        BuildLayout(guideText);
        RefreshSummary();
    }

    private void BuildLayout(string guideText)
    {
        var backdrop = new ColorRect
        {
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
            Color = new Color(0.06f, 0.08f, 0.12f, 0.96f),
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
        outerMargin.AddThemeConstantOverride("margin_left", 40);
        outerMargin.AddThemeConstantOverride("margin_right", 40);
        outerMargin.AddThemeConstantOverride("margin_top", 84);
        outerMargin.AddThemeConstantOverride("margin_bottom", 26);
        AddChild(outerMargin);

        var rootVbox = new VBoxContainer();
        rootVbox.AddThemeConstantOverride("separation", 14);
        outerMargin.AddChild(rootVbox);

        // Header bar
        string roomBadge = GetRoomBadge(_room);
        string roomTitle = GetRoomTitle(_room);
        var header = new Label
        {
            Name = "TrainModeStagingHeader",
            Text = $"FLOOR {_runState.TotalFloor}  —  {roomBadge}: {roomTitle}    [Committed Floor — Real Seed Unrolled]",
        };
        header.AddThemeFontSizeOverride("font_size", 24);
        header.AddThemeColorOverride("font_color", new Color(0.97f, 0.85f, 0.52f));
        rootVbox.AddChild(header);

        var subNote = new Label
        {
            Text = "No real-seed combat draw, enemy HP, variable spawn, or event roll has executed. " +
                   "Practice on fresh randomized seeds or enter the real room once.",
        };
        subNote.AddThemeFontSizeOverride("font_size", 14);
        subNote.AddThemeColorOverride("font_color", new Color(0.75f, 0.80f, 0.88f));
        rootVbox.AddChild(subNote);

        // Two-column body
        var hSplit = new HBoxContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        hSplit.AddThemeConstantOverride("separation", 24);
        rootVbox.AddChild(hSplit);

        // Left: DLL-extracted Guide & Odds
        var leftPanel = CreateCardPanel(0.50f);
        hSplit.AddChild(leftPanel);

        var leftBox = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        leftBox.AddThemeConstantOverride("separation", 8);
        leftPanel.AddChild(leftBox);

        var guideTitle = new Label { Text = "Intel & Odds (DLL + Public State)" };
        guideTitle.AddThemeFontSizeOverride("font_size", 18);
        guideTitle.AddThemeColorOverride("font_color", new Color(0.62f, 0.86f, 0.98f));
        leftBox.AddChild(guideTitle);

        var guideScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        leftBox.AddChild(guideScroll);

        _guideLabel = new RichTextLabel
        {
            BbcodeEnabled = false,
            FitContent = true,
            ScrollActive = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Text = guideText,
        };
        _guideLabel.AddThemeFontSizeOverride("normal_font_size", 15);
        _guideLabel.AddThemeColorOverride("default_color", new Color(0.90f, 0.92f, 0.96f));
        guideScroll.AddChild(_guideLabel);

        // Right: Actions + Outcome Range Strip + Sortable Trial DataTable
        var rightPanel = CreateCardPanel(0.50f);
        hSplit.AddChild(rightPanel);

        var rightBox = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        rightBox.AddThemeConstantOverride("separation", 10);
        rightPanel.AddChild(rightBox);

        var actionTitle = new Label { Text = "Training Controls" };
        actionTitle.AddThemeFontSizeOverride("font_size", 18);
        actionTitle.AddThemeColorOverride("font_color", new Color(0.62f, 0.86f, 0.98f));
        rightBox.AddChild(actionTitle);

        _practiceBtn = new Button
        {
            Name = "TrainModeStagingPracticeBtn",
            Text = GetPracticeButtonText(_room),
            CustomMinimumSize = new Vector2(0f, 44f),
        };
        _practiceBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnPracticePressed));
        rightBox.AddChild(_practiceBtn);

        _replayBtn = new Button
        {
            Name = "TrainModeStagingReplayBtn",
            Text = "Replay Last Alt Seed",
            CustomMinimumSize = new Vector2(0f, 36f),
            Visible = false,
        };
        _replayBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnReplayPressed));
        rightBox.AddChild(_replayBtn);

        if (_lastCardChoice != null && _room is CombatRoom)
        {
            _lastChoiceBtn = new Button
            {
                Name = "TrainModeStagingLastChoiceBtn",
                Text = $"What If Last Card Choice? (F{_lastCardChoice.Floor})",
                TooltipText = _lastCardChoice.SummaryTooltip,
                CustomMinimumSize = new Vector2(0f, 36f),
            };
            _lastChoiceBtn.AddThemeColorOverride("font_color", new Color(0.66f, 0.88f, 1.0f));
            _lastChoiceBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnLastCardChoicePressed));
            rightBox.AddChild(_lastChoiceBtn);
        }

        _enterRealBtn = new Button
        {
            Name = "TrainModeStagingEnterRealBtn",
            Text = $"Enter Real {roomBadge} (One-Time, Real Seed)",
            CustomMinimumSize = new Vector2(0f, 48f),
        };
        _enterRealBtn.AddThemeColorOverride("font_color", new Color(1.0f, 0.90f, 0.60f));
        _enterRealBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnEnterRealPressed));
        rightBox.AddChild(_enterRealBtn);

        var summaryHeader = new Label { Text = "Test Fights & Outcome Spread" };
        summaryHeader.AddThemeFontSizeOverride("font_size", 16);
        summaryHeader.AddThemeColorOverride("font_color", new Color(0.80f, 0.86f, 0.94f));
        rightBox.AddChild(summaryHeader);

        _scopeBar = new NMatchScopeBar();
        _scopeBar.ScopeChanged += scope =>
        {
            _activeScope = scope;
            RefreshSummary();
        };
        rightBox.AddChild(_scopeBar);

        _emptyHintLabel = new Label
        {
            Text = "No test runs yet on this floor.\n\n" +
                   "Practice fights use a completely fresh randomized seed (draw order, " +
                   "reshuffles, enemy AI, enemy HPs, variable spawns, and reward rolls) " +
                   "and leave your real HP, potions, relics, deck, and save untouched.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(_emptyHintLabel, 14, TrainModeStyle.MutedGray);
        rightBox.AddChild(_emptyHintLabel);

        _comparisonTable = new NComparisonSummaryTable();
        rightBox.AddChild(_comparisonTable);

        _rangeStrip = new NOutcomeRangeStrip();
        rightBox.AddChild(_rangeStrip);

        _historyTable = new NTrialHistoryTable(
            showCandidateColumn: false,
            onToggleCancelled: OnToggleTrialCancelled);
        rightBox.AddChild(_historyTable);
    }

    private void OnToggleTrialCancelled(SandboxRunSummary summary, bool isCancelled)
    {
        _altSeeds.SetTrialCancelled(summary, isCancelled);
        RunStateRecorder.SetTrialCancelled(summary.TrialId, isCancelled);
        RefreshSummary();
    }

    internal void RefreshSummary()
    {
        bool hasSeed = !string.IsNullOrEmpty(_altSeeds.LastAltSeed);
        _replayBtn.Visible = hasSeed;
        if (hasSeed)
        {
            int count = _altSeeds.History.Count;
            _replayBtn.Text = count > 0 ? $"Replay Last Alt Seed (#{count})" : "Replay Last Alt Seed";
            _replayBtn.TooltipText = $"Alt Seed: {_altSeeds.LastAltSeed}";
        }

        IReadOnlyList<SandboxRunSummary> sessionHistory = _altSeeds.History;
        var exactMatches = new List<SandboxRunSummary>();
        var nearHpMatches = new List<SandboxRunSummary>();
        if (!string.IsNullOrEmpty(_encounterId))
        {
            foreach (MatchedTrial m in RunStateRecorder.Store.QueryMatchingTrials(_currentStateSnapshot, _encounterId, StateMatchScope.ExactState))
                exactMatches.Add(StateTrialStore.ToSandboxRunSummary(m));
            foreach (MatchedTrial m in RunStateRecorder.Store.QueryMatchingTrials(_currentStateSnapshot, _encounterId, StateMatchScope.SameLoadoutWithinHp, maxHpDiff: 5))
                nearHpMatches.Add(StateTrialStore.ToSandboxRunSummary(m));
        }

        List<SandboxRunSummary> exactMerged = TrialTableLogic.MergeWithMatches(sessionHistory, exactMatches);
        List<SandboxRunSummary> nearMerged = TrialTableLogic.MergeWithMatches(sessionHistory, nearHpMatches);
        _scopeBar.UpdateCounts(sessionHistory.Count, exactMerged.Count, nearMerged.Count);

        IReadOnlyList<SandboxRunSummary> displayed = _activeScope switch
        {
            StateMatchScope.ExactState => exactMerged,
            StateMatchScope.SameLoadoutWithinHp => nearMerged,
            _ => sessionHistory,
        };

        bool hasMultiCandidates = displayed.Select(s => s.CandidateLabel).Distinct(StringComparer.Ordinal).Count() > 1;
        _comparisonTable.UpdateGroups(hasMultiCandidates ? displayed : Array.Empty<SandboxRunSummary>());
        _historyTable.SetShowCandidateColumn(hasMultiCandidates);
        _historyTable.SetShowSourceColumn(_activeScope != StateMatchScope.CurrentSession);
        _emptyHintLabel.Visible = displayed.Count == 0;
        _rangeStrip.UpdateHistory(displayed, AltSeedSession.ComputeOutcomeRangeStats(displayed));
        _historyTable.SetHistory(displayed);
    }

    private void OnLastCardChoicePressed()
    {
        if (_busy || _lastCardChoice == null || _room is not CombatRoom cr)
            return;

        Player? me = LocalContext.GetMe(_runState);
        int hp = me?.Creature.CurrentHp ?? 1;
        var pinned = new WhatIfTarget(
            $"This Staged Fight: {GetRoomTitle(_room)}",
            IsRandomWeighted: false,
            FixedEncounterId: cr.Encounter.CanonicalInstance.Id.Entry,
            WeightedPool: null);

        var session = new WhatIfDecisionSession(
            $"Last Card Choice (Floor {_lastCardChoice.Floor})",
            _altSeeds,
            _lastCardChoice.Candidates,
            hp,
            pinnedPrimaryTarget: pinned,
            onClosedCallback: RefreshSummary);

        NWhatIfPanel.OpenForSession(session, _runState);
    }

    private async void OnPracticePressed()
    {
        await RunPracticeAsync(replayLast: false);
    }

    private async void OnReplayPressed()
    {
        await RunPracticeAsync(replayLast: true);
    }

    private async System.Threading.Tasks.Task RunPracticeAsync(bool replayLast)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            string seed = replayLast && !string.IsNullOrEmpty(_altSeeds.LastAltSeed)
                ? _altSeeds.LastAltSeed!
                : _altSeeds.NextFreshSeed();
            await _onRunAltSeed(seed, replayLast);
            RefreshSummary();
        }
        catch (Exception ex)
        {
            Log.Error($"[TrainingMode] Staging practice run failed: {ex}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnEnterRealPressed()
    {
        if (_busy) return;
        SetBusy(true);
        _onEnterReal();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _practiceBtn.Disabled = busy;
        _replayBtn.Disabled = busy;
        if (_lastChoiceBtn != null && GodotObject.IsInstanceValid(_lastChoiceBtn))
            _lastChoiceBtn.Disabled = busy;
        _enterRealBtn.Disabled = busy;
    }

    private static PanelContainer CreateCardPanel(float stretchRatio)
    {
        var panel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = stretchRatio,
        };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.10f, 0.13f, 0.19f, 0.96f),
            BorderColor = new Color(0.28f, 0.35f, 0.48f, 0.85f),
            BorderWidthBottom = 2,
            BorderWidthLeft = 2,
            BorderWidthRight = 2,
            BorderWidthTop = 2,
            CornerRadiusBottomLeft = 8,
            CornerRadiusBottomRight = 8,
            CornerRadiusTopLeft = 8,
            CornerRadiusTopRight = 8,
            ContentMarginLeft = 16,
            ContentMarginRight = 16,
            ContentMarginTop = 14,
            ContentMarginBottom = 14,
        };
        panel.AddThemeStyleboxOverride("panel", style);
        return panel;
    }

    private static string GetRoomBadge(AbstractRoom room) => room switch
    {
        CombatRoom cr => cr.RoomType switch
        {
            RoomType.Boss => "Boss Fight",
            RoomType.Elite => "Elite Fight",
            _ => "Combat",
        },
        EventRoom er => er.CanonicalEvent is AncientEventModel ? "Ancient Event" : "Event",
        _ => room.RoomType.ToString(),
    };

    private static string GetRoomTitle(AbstractRoom room) => room switch
    {
        CombatRoom cr => GuideResolver.SafeLocText(cr.Encounter.Title, cr.Encounter.Id.Entry),
        EventRoom er => GuideResolver.SafeLocText(er.CanonicalEvent.Title, er.CanonicalEvent.Id.Entry),
        _ => room.RoomType.ToString(),
    };

    private static string GetPracticeButtonText(AbstractRoom room) => room switch
    {
        CombatRoom => "Practice Fight with Alternative Seed",
        EventRoom => "Preview Event with Alternative Seed",
        _ => "Test with Alternative Seed",
    };
}

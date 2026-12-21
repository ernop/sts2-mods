using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;
using TrainMode.UI;

namespace TrainMode.WhatIf;

internal sealed partial class NWhatIfPanel : Control, IOverlayScreen
{
    public NetScreenType ScreenType => NetScreenType.None;
    public bool UseSharedBackstop => true;
    public Control? DefaultFocusedControl => _simFreshBtn;

    private readonly WhatIfDecisionSession _session;
    private readonly RunState _runState;
    private readonly List<Button> _candidateButtons = new();
    private readonly NModalContainer? _modal;
    private readonly Player _player;
    private NCardRewardChoiceStrip? _cards;
    private NTargetPickerControl _targets = null!;
    private NStateAdjustmentStrip _adjustments = null!;
    private NSimulatorResults _results = null!;
    private Button _simFreshBtn = null!;
    private Button _simReplayBtn = null!;
    private Button _closeBtn = null!;
    private readonly ScrollContainer _scroll = new()
    {
        Name = "TrainModeSimulatorScroll", SizeFlagsVertical = SizeFlags.ExpandFill, FollowFocus = true,
        HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
    };
    private readonly Label _latest = new()
    {
        Name = "TrainModeLatestResult", ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        MouseFilter = MouseFilterEnum.Stop, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Label _comparisonHint = new()
    {
        Name = "TrainModeResultContext", ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        MouseFilter = MouseFilterEnum.Stop,
    };
    private string? _lastPlayedId;
    private bool _hasResults;
    private Button _jump = null!;
    private Label _errorLabel = null!;
    private NShopPackageBuilder? _shopBuilder;
    private bool _busy;
    private bool _closed;

    internal static NWhatIfPanel? ActivePanel { get; private set; }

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
        if (_closed) return;
        _closed = true;
        Visible = false;
        ProcessMode = ProcessModeEnum.Disabled;
        CombatMonsterHoverHost.HideAll();
        if (ActivePanel == this)
            ActivePanel = null;
        _cards?.ReleaseCards();
        _session.OnClosedCallback?.Invoke();
        if (_modal == null || GetParent() == null) this.QueueFreeSafely();
    }

    internal static void OpenForSession(WhatIfDecisionSession session, RunState runState)
    {
        if (ActivePanel != null && GodotObject.IsInstanceValid(ActivePanel))
            return;

        // Both map and menu outrank the run overlay stack. The native modal takes
        // priority over both, preserving the map's scroll, drawings and travel state.
        bool needsModal = session.Historical != null || ActiveScreenContext.Instance.GetCurrentScreen() is NMapScreen;
        NModalContainer? modal = needsModal ? NModalContainer.Instance
            ?? throw new InvalidOperationException("Missing modal container.") : null;
        if (modal?.OpenModal != null || (!needsModal && NOverlayStack.Instance == null))
            throw new InvalidOperationException("The game is changing screens.");
        var panel = new NWhatIfPanel(session, runState, modal);
        ActivePanel = panel;
        if (modal != null) modal.Add(panel);
        else NOverlayStack.Instance!.Push(panel);
    }

    internal void ClosePanel()
    {
        if (_closed) return;
        if (_modal != null)
        {
            AfterOverlayClosed();
            _modal.ClearIfOpen(this);
        }
        else NOverlayStack.Instance!.Remove(this);
    }

    private NWhatIfPanel(WhatIfDecisionSession session, RunState runState, NModalContainer? modal)
    {
        _session = session;
        _runState = runState;
        _player = runState.Players.Single();
        _modal = modal;
        if (_modal != null)
            TreeExiting += () =>
            {
                // Clear() also runs when an unrelated transition dismisses native modals.
                if (!_busy && !_closed)
                {
                    AfterOverlayClosed();
                    WhatIfHost.OnActiveScreenChanged();
                }
            };

        Name = "TrainModeWhatIfPanel";
        AnchorLeft = 0f;
        AnchorTop = 0f;
        AnchorRight = 1f;
        AnchorBottom = 1f;
        OffsetTop = modal == null ? 88f : 0f; // Keep TopBar interactive (Deck, Map, Settings, Potions, Relics).
        MouseFilter = MouseFilterEnum.Stop;

        BuildLayout();
        SyncSelections();
        RefreshScorecard();
    }

    private void BuildLayout()
    {
        var dim = new ColorRect
        {
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
            Color = TrainModeStyle.BackdropColor,
            MouseFilter = MouseFilterEnum.Stop,
        };
        AddChild(dim);

        var centerMargin = new MarginContainer
        {
            AnchorRight = 1f,
            AnchorBottom = 1f,
            OffsetLeft = 32f, OffsetRight = -32f,
            OffsetTop = _modal == null ? 74f : 32f, OffsetBottom = -16f,
        };
        AddChild(centerMargin);

        var frame = new PanelContainer();
        TrainModeStyle.StyleFramePanel(frame, TrainModeStyle.FrameBorder, radius: 10, padH: 18, padV: 12);
        centerMargin.AddChild(frame);

        var rootVbox = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        rootVbox.AddThemeConstantOverride("separation", 12);
        frame.AddChild(rootVbox);

        // Header
        var topRow = new HBoxContainer();
        topRow.AddThemeConstantOverride("separation", 12);
        rootVbox.AddChild(topRow);

        var titleLbl = new Label
        {
            Text = _session.ScreenTitle,
            TooltipText = _session.ScreenTitle,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        TrainModeStyle.ApplyLabelStyle(titleLbl, TrainModeStyle.SizePageTitle, TrainModeStyle.Gold, bold: true, titleFont: true);
        topRow.AddChild(titleLbl);
        void FitTitle()
        {
            float textWidth = titleLbl.GetThemeFont("font").GetStringSize(titleLbl.Text,
                HorizontalAlignment.Left, -1, titleLbl.GetThemeFontSize("font_size")).X;
            titleLbl.CustomMinimumSize = new Vector2(Math.Min(MathF.Ceiling(textWidth) + 4f, topRow.Size.X / 3f), 0);
        }
        topRow.Resized += FitTitle;
        var feedback = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        feedback.AddThemeConstantOverride("separation", 0);
        TrainModeStyle.ApplyLabelStyle(_latest, TrainModeStyle.SizeTableCell, TrainModeStyle.Cream, bold: true);
        TrainModeStyle.ApplyLabelStyle(_comparisonHint, TrainModeStyle.SizeCaption, TrainModeStyle.LightSlate);
        feedback.AddChild(_latest);
        feedback.AddChild(_comparisonHint);
        topRow.AddChild(feedback);
        _jump = NPickerPopup.Action("Results", JumpToSection, "TrainModeResultsJump");
        _jump.CustomMinimumSize = new Vector2(116, 40);
        topRow.AddChild(_jump);

        _closeBtn = new Button
        {
            Name = "TrainModeWhatIfClose",
            Text = "Close",
            CustomMinimumSize = new Vector2(108f, 40f),
            FocusMode = FocusModeEnum.All,
        };
        TrainModeStyle.StyleActionButton(_closeBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 40f, radius: 6, padH: 14, padV: 4);
        _closeBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => { if (!_busy) ClosePanel(); }));
        topRow.AddChild(_closeBtn);

        rootVbox.AddChild(_scroll);
        var content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", 10);
        _scroll.AddChild(content);

        bool hasShop = _session.ShopCatalog != null;
        bool hasChoiceSection = hasShop || _session.CardChoices || _session.Candidates.Count > 1;
        if (hasChoiceSection)
        {
            var choiceCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            TrainModeStyle.StyleCardPanel(choiceCard, TrainModeStyle.CardBorder, radius: 8, padH: 14, padV: 6);
            content.AddChild(choiceCard);

            var choiceVbox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            choiceVbox.AddThemeConstantOverride("separation", 8);
            choiceCard.AddChild(choiceVbox);

            if (hasShop)
            {
                _shopBuilder = new NShopPackageBuilder(_session.ShopCatalog!, _player)
                {
                    CustomMinimumSize = new Vector2(0f, 250f),
                    SizeFlagsVertical = SizeFlags.ShrinkBegin,
                };
                choiceVbox.AddChild(_shopBuilder);
            }
            else if (_session.CardChoices)
            {
                _cards = new NCardRewardChoiceStrip(_session, _player);
                choiceVbox.AddChild(_cards);
            }
            else
            {
                var candFlow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                candFlow.AddThemeConstantOverride("h_separation", 8);
                candFlow.AddThemeConstantOverride("v_separation", 6);
                var candidateScroll = new ScrollContainer
                {
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                };
                choiceVbox.AddChild(candidateScroll);
                candidateScroll.AddChild(candFlow);
                // Large upgrade lists must leave the encounter controls and results reachable.
                void FitCandidates()
                {
                    if (GodotObject.IsInstanceValid(this) && GodotObject.IsInstanceValid(candidateScroll) &&
                        GodotObject.IsInstanceValid(candFlow) && Size.Y > 0)
                        candidateScroll.CustomMinimumSize = new Vector2(0, Math.Min(Size.Y / 3f, candFlow.GetCombinedMinimumSize().Y));
                }
                candFlow.MinimumSizeChanged += FitCandidates;
                Resized += FitCandidates;
                Ready += FitCandidates;

                for (int i = 0; i < _session.Candidates.Count; i++)
                {
                    int idx = i;
                    WhatIfCandidate c = _session.Candidates[i];
                    Texture2D? portrait = c.PreviewCard?.Portrait;
                    string label = TrialTableLogic.ChoiceName(c.Label);
                    var btn = new Button
                    {
                        Name = $"TrainModeWhatIfCandidateBtn_{idx}",
                        Text = string.IsNullOrEmpty(c.DetailNote) ? label : $"{label} ({c.DetailNote})",
                        Icon = portrait,
                        ExpandIcon = portrait != null,
                        ToggleMode = true,
                        FocusMode = FocusModeEnum.All,
                        CustomMinimumSize = new Vector2(180f, 40f),
                    };
                    btn.TooltipText = btn.Text;
                    btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
                    {
                        _session.SelectedCandidateIndex = idx;
                        SyncSelections();
                    }));
                    candFlow.AddChild(btn);
                    _candidateButtons.Add(btn);
                }
            }
        }

        var controlCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        TrainModeStyle.StyleCardPanel(controlCard, TrainModeStyle.CardBorder, radius: 8, padH: 14, padV: 12);
        content.AddChild(controlCard);

        var controlVbox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        controlVbox.AddThemeConstantOverride("separation", 10);
        controlCard.AddChild(controlVbox);

        var actionBar = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actionBar.AddThemeConstantOverride("separation", 18);
        controlVbox.AddChild(actionBar);
        _targets = new NTargetPickerControl(this, _runState, _session);
        if (_cards != null)
            _targets.SelectionChanged += () => _cards.UpdateEvidence(DecisionHistory(), _targets.Selected);
        actionBar.AddChild(_targets);
        var launch = new VBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        actionBar.AddChild(launch);
        _adjustments = new NStateAdjustmentStrip(this, _player, _session, AdjustmentsChanged);
        controlVbox.AddChild(_adjustments);

        _simReplayBtn = new Button
        {
            Name = "TrainModeWhatIfSimReplay",
            Text = "Replay (last seed)",
            CustomMinimumSize = new Vector2(126f, 46f),
            FocusMode = FocusModeEnum.All,
            Visible = false,
        };
        TrainModeStyle.StyleActionButton(_simReplayBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 46f, radius: 6, padH: 12, padV: 4);
        _simReplayBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => RunSimulationAsync(replayLast: true)));


        _simFreshBtn = new Button
        {
            Name = "TrainModeWhatIfSimFresh",
            Text = "Simulate (fresh seed)",
            CustomMinimumSize = new Vector2(226f, 46f),
            FocusMode = FocusModeEnum.All,
        };
        TrainModeStyle.StyleActionButton(_simFreshBtn, ActionButtonRole.SafeTest, TrainModeStyle.SizeActionButton, minHeight: 46f);
        _simFreshBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => RunSimulationAsync(replayLast: false)));
        launch.AddChild(_simFreshBtn);
        launch.AddChild(_simReplayBtn);

        _errorLabel = TrainModeStyle.CreateErrorNotice("TrainModeWhatIfError");
        controlVbox.AddChild(_errorLabel);

        _results = new NSimulatorResults(this, _runState, _session);
        content.AddChild(_results);
        var bar = _scroll.GetVScrollBar();
        bar.ValueChanged += _ => UpdateJump();
        bar.Changed += UpdateJump;
        content.SortChildren += UpdateJump;
    }

    private bool AtResults
    {
        get
        {
            var bar = _scroll.GetVScrollBar();
            return bar.Value > 0 && bar.Value + 1 >= Math.Min(_results.Position.Y, bar.MaxValue - bar.Page);
        }
    }

    private void UpdateJump()
    {
        var bar = _scroll.GetVScrollBar();
        _jump.Visible = _hasResults && bar.MaxValue > bar.Page;
        _jump.Text = AtResults ? "Setup" : "Results";
    }

    private void JumpToSection()
    {
        _scroll.ScrollVertical = AtResults ? 0 : (int)Math.Ceiling(_results.Position.Y);
    }

    private void AdjustmentsChanged()
    {
        _shopBuilder?.SetStartingPotions(_player.Potions.Count() + _adjustments.AddedCount);
        RefreshScorecard();
    }

    private void SyncSelections()
    {
        for (int i = 0; i < _candidateButtons.Count; i++)
        {
            bool sel = i == _session.SelectedCandidateIndex;
            Button btn = _candidateButtons[i];
            btn.ButtonPressed = sel;
            Color bg = sel ? new Color("153240") : TrainModeStyle.RowEvenBg;
            Color border = sel ? TrainModeStyle.Gold : TrainModeStyle.CardBorder;
            btn.AddThemeStyleboxOverride("normal", TrainModeStyle.MakeFlatBox(bg, border, sel ? 2 : 1, 6, 12, 4));
            btn.AddThemeStyleboxOverride("pressed", TrainModeStyle.MakeFlatBox(bg, TrainModeStyle.Gold, 2, 6, 12, 4));
            btn.AddThemeStyleboxOverride("hover", TrainModeStyle.MakeFlatBox(TrainModeStyle.RowHoverBg, TrainModeStyle.Gold, sel ? 2 : 1, 6, 12, 4));
            TrainModeStyle.ApplyButtonTextStyle(btn, TrainModeStyle.SizeCaption, sel ? TrainModeStyle.Gold : TrainModeStyle.Cream, TrainModeStyle.Gold);
        }
    }

    private List<SandboxRunSummary> DecisionHistory()
    {
        // The live top bar still permits potion discards while this panel is open.
        StateSnapshot origin = RunStateRecorder.BuildStateSnapshot(_runState, _player);
        return TrialComparison.ForDecision(_session.AltSeeds.History, origin,
            _session.UseHpOverride ? _session.HpOverride : origin.CurrentHp, _session.CurrentDeckOnly, _adjustments.PotionKey);
    }

    internal void RefreshScorecard()
    {
        List<SandboxRunSummary> sessionHistory = DecisionHistory();
        _cards?.UpdateEvidence(sessionHistory, _targets.Selected);
        // The previous draw stays available when HP, the choice or the belt changes.
        var previous = TrialComparison.LastPractice(_session.AltSeeds.History);
        _simReplayBtn.Visible = previous != null;
        if (previous != null)
            _simReplayBtn.TooltipText = $"Seed from {TrialTableLogic.ChoiceName(previous.CandidateLabel)} vs {previous.TargetName}. " +
                "The current setup applies. Replays stay out of fresh averages.";

        _hasResults = sessionHistory.Count > 0;
        _results.Refresh(sessionHistory);
        // HP and potion changes filter the history, but must not silently replace the last result.
        var last = _lastPlayedId == null ? sessionHistory.LastOrDefault() :
            _session.AltSeeds.History.Single(t => t.TrialId == _lastPlayedId);
        _latest.Text = last == null ? "" : TrialTableLogic.FormatLatestResult(last);
        _latest.TooltipText = _latest.Text;
        if (last != null) _latest.AddThemeColorOverride("font_color", TrainModeStyle.OutcomeColor(last));
        _comparisonHint.Text = ResultContext(last, sessionHistory);
        _comparisonHint.TooltipText = _comparisonHint.Text;
        _comparisonHint.Visible = _comparisonHint.Text.Length > 0;
        UpdateJump();
    }

    private static string ResultContext(SandboxRunSummary? last, IReadOnlyList<SandboxRunSummary> history)
    {
        if (last == null) return "";
        if (!history.Any(t => TrialTableLogic.IsSameTrial(t, last)))
            return "Previous setup · Results below match the current HP and potions.";
        if (!last.IsReplay || last.IsCancelledEffective || string.IsNullOrEmpty(last.ParentTrialId)) return "";
        var parent = history.SingleOrDefault(t => t.TrialId == last.ParentTrialId);
        if (parent == null || parent.IsCancelledEffective) return "Replay excluded from fresh averages";
        if (parent.EncounterId != last.EncounterId) return $"Seed reused from {parent.TargetName} · Different fight";
        return $"{AttemptPair.Describe(last, parent)} · Previous choice was {TrialTableLogic.ChoiceName(parent.CandidateLabel)}";
    }

    private async Task<SandboxRunSummary> RunDetachedAsync(SandboxScenario scenario)
    {
        // RunManager.CleanUp clears global modals, including children. Detach ours
        // before the swap and reattach only after the original scene has returned.
        if (_modal == null) return await DetachedSandboxRunner.RunAsync(scenario);
        if (!ReferenceEquals(_modal.OpenModal, this)) throw new InvalidOperationException("The simulator lost focus.");
        var host = MegaCrit.Sts2.Core.Nodes.NGame.Instance!.RootSceneContainer.CurrentScene;
        _modal.RemoveChild(this);
        _modal.Clear();
        try
        {
            return await DetachedSandboxRunner.RunAsync(scenario);
        }
        finally
        {
            if (!_closed && ModRuntime.Enabled && !SandboxSession.IsInSandbox &&
                MegaCrit.Sts2.Core.Nodes.NGame.Instance?.RootSceneContainer.CurrentScene == host)
                _modal.Add(this);
            else if (!_closed) AfterOverlayClosed();
        }
    }

    private async void RunSimulationAsync(bool replayLast)
    {
        if (_busy) return;

        _busy = true;
        SetControlsDisabled(true);
        try
        {
            _errorLabel.Visible = false;
            if ((_shopBuilder == null && _session.Candidates.Count == 0) || _targets.Targets.Count == 0)
                throw new InvalidOperationException("No eligible choice or opponent is available.");
            WhatIfCandidate cand = _shopBuilder != null
                ? _shopBuilder.BuildActiveCandidate()
                : _session.Candidates[_session.SelectedCandidateIndex];
            cand = _adjustments.Apply(cand);
            WhatIfTarget target = _targets.Selected;
            SandboxRunSummary? parent = replayLast
                ? TrialComparison.LastPractice(_session.AltSeeds.History) ?? throw new InvalidOperationException("No practice seed in this session.")
                : null;
            string seed = parent?.AltSeed ?? _session.AltSeeds.NextFreshSeed();

            List<EncounterModel> encounters = TargetCatalog.Resolve(target, seed);
            if (encounters.Count == 0)
                throw new InvalidOperationException("The chosen encounter is unavailable.");

            decimal hpMult = SpecialFightLogic.GetMultiplierAt(_session.AltSeeds.SelectedHpMultiplierIndex);
            string[] encNames = encounters.Select(e => GuideResolver.SafeLocText(e.Title, e.Id.Entry)).ToArray();
            string targetName = SpecialFightLogic.FormatTargetName(encNames, hpMult);

            string? contextTag = encounters.Count == 1 && encounters[0].RoomType == MegaCrit.Sts2.Core.Rooms.RoomType.Boss
                ? "Boss"
                : null;

            var scenario = new SandboxScenario
            {
                Historical = _session.Historical,
                TargetAct = target.Owner,
                TestPotionKey = _adjustments.PotionKey,
                Reward = _cards == null ? null : new RewardPick(_cards.TestFor(target), _session.SelectedCandidateIndex),
                RoomKind = SandboxRoomKind.Combat,
                CanonicalEncounter = encounters[0],
                AdditionalCanonicalEncounters = encounters.Count > 1 ? encounters.Skip(1).ToArray() : Array.Empty<EncounterModel>(),
                EnemyHpMultiplier = hpMult,
                ParentEventIdOverride = target.ParentEventId,
                ShouldResumeParentEventOverride = target.ShouldResumeParentEvent,
                AltSeed = seed,
                ReusePracticeSeed = replayLast,
                ParentTrialId = parent?.TrialId,
                CandidateLabel = cand.Label,
                TargetName = targetName,
                IsWhatIf = true,
                OriginFloor = _runState.TotalFloor,
                TargetContextTag = contextTag,
                Mutations = cand.Mutations,
                OverrideStartHp = _session.UseHpOverride ? _session.HpOverride : null,
            };

            SandboxRunSummary summary = await RunDetachedAsync(scenario);
            if (_closed || !GodotObject.IsInstanceValid(this) || !IsInsideTree())
                return;
            _session.AltSeeds.RecordSummary(summary);
            _lastPlayedId = summary.TrialId;
            _results.ShowLatest(summary);
            RefreshScorecard();
        }
        catch (Exception ex)
        {
            Log.Error($"[TrainingMode] What-If simulation failed: {ex}");
            TrainModeStyle.ShowFailure(_errorLabel, replayLast ? "Replay failed" : "Choice test failed", ex);
        }
        finally
        {
            _busy = false;
            if (GodotObject.IsInstanceValid(this))
            {
                SetControlsDisabled(false);
                SyncSelections();
                if (IsVisibleInTree()) _simFreshBtn.GrabFocus();
            }
        }
    }

    private void SetControlsDisabled(bool disabled)
    {
        _simFreshBtn.Disabled = disabled;
        _simReplayBtn.Disabled = disabled;
        _closeBtn.Disabled = disabled;
        _jump.Disabled = disabled;
        _targets.SetDisabled(disabled);
        _cards?.SetDisabled(disabled);
        _adjustments.SetDisabled(disabled);
        _shopBuilder?.SetControlsDisabled(disabled);
        foreach (Button b in _candidateButtons) b.Disabled = disabled;
    }
}

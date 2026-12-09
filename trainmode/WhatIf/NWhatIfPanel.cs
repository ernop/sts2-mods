using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Context;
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

/// <summary>
/// Native IOverlayScreen launched via NOverlayStack from decision screens (Card Rewards, Rewards,
/// Shop, Rest Site, Events) letting the player test hypothetical choices against public-legal
/// encounters on alternative seeds without obscuring sandboxed NRun visuals or leaking state.
/// </summary>
internal sealed partial class NWhatIfPanel : Control, IOverlayScreen
{
    public NetScreenType ScreenType => NetScreenType.None;
    public bool UseSharedBackstop => true;
    public Control? DefaultFocusedControl => _simFreshBtn;

    private readonly WhatIfDecisionSession _session;
    private readonly RunState _runState;
    private readonly List<WhatIfTarget> _targets;
    private readonly Action _onClosed;
    private readonly StateSnapshot _originStateSnapshot;
    private readonly Dictionary<string, (TrialSortColumn Col, bool Desc)> _perTargetSorts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedTargets = new(StringComparer.Ordinal);

    private readonly List<Button> _candidateButtons = new();
    private readonly List<Button> _targetButtons = new();
    private Label _hpLabel = null!;
    private CheckBox _hpOverrideCheck = null!;
    private Button _hpMinusBtn = null!;
    private Button _hpPlusBtn = null!;
    private Button _simFreshBtn = null!;
    private Button _simReplayBtn = null!;
    private Button _closeBtn = null!;
    private NMatchScopeBar _scopeBar = null!;
    private StateMatchScope _activeScope = StateMatchScope.CurrentSession;
    private Label _emptyHintLabel = null!;
    private ScrollContainer _targetSectionsScroll = null!;
    private VBoxContainer _targetSectionsBox = null!;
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
    }

    public void AfterOverlayClosed()
    {
        _closed = true;
        Visible = false;
        ProcessMode = ProcessModeEnum.Disabled;
        if (ActivePanel == this)
            ActivePanel = null;
        _session.OnClosedCallback?.Invoke();
        this.QueueFreeSafely();
    }

    internal static void OpenForSession(WhatIfDecisionSession session, RunState runState)
    {
        if (ActivePanel != null && GodotObject.IsInstanceValid(ActivePanel))
            return;

        NOverlayStack? stack = NOverlayStack.Instance;
        if (stack == null) return;

        NWhatIfPanel? panel = null;
        panel = new NWhatIfPanel(session, runState, () =>
        {
            if (panel != null && !panel._closed && GodotObject.IsInstanceValid(panel))
                NOverlayStack.Instance?.Remove(panel);
        });

        ActivePanel = panel;
        stack.Push(panel);
    }

    private NWhatIfPanel(WhatIfDecisionSession session, RunState runState, Action onClosed)
    {
        _session = session;
        _runState = runState;
        _onClosed = onClosed;
        _originStateSnapshot = RunStateRecorder.BuildStateSnapshot(runState, LocalContext.GetMe(runState)!);
        _targets = BuildTargets(runState, session.PinnedPrimaryTarget);

        Name = "TrainModeWhatIfPanel";
        AnchorLeft = 0f;
        AnchorTop = 0f;
        AnchorRight = 1f;
        AnchorBottom = 1f;
        OffsetTop = 88f; // Keep TopBar interactive (Deck, Map, Settings, Potions, Relics).
        MouseFilter = MouseFilterEnum.Stop;

        BuildLayout();
        SyncSelections();
        RefreshScorecard();
    }

    private static List<WhatIfTarget> BuildTargets(RunState state, WhatIfTarget? pinnedPrimary)
    {
        var targets = new List<WhatIfTarget>();
        ActModel act = state.Act;

        string? pinnedFixedId = (pinnedPrimary != null && !pinnedPrimary.IsRandomWeighted) ? pinnedPrimary.FixedEncounterId : null;
        if (pinnedPrimary != null)
            targets.Add(pinnedPrimary);

        EncounterModel boss = act.BossEncounter.CanonicalInstance;
        if (!string.Equals(boss.Id.Entry, pinnedFixedId, StringComparison.Ordinal))
        {
            targets.Add(new WhatIfTarget(
                $"Act Boss: {GuideResolver.SafeLocText(boss.Title, boss.Id.Entry)}",
                IsRandomWeighted: false,
                FixedEncounterId: boss.Id.Entry,
                WeightedPool: null));
        }

        if (act.SecondBossEncounter != null)
        {
            EncounterModel b2 = act.SecondBossEncounter.CanonicalInstance;
            if (!string.Equals(b2.Id.Entry, pinnedFixedId, StringComparison.Ordinal))
            {
                targets.Add(new WhatIfTarget(
                    $"2nd Boss: {GuideResolver.SafeLocText(b2.Title, b2.Id.Entry)}",
                    IsRandomWeighted: false,
                    FixedEncounterId: b2.Id.Entry,
                    WeightedPool: null));
            }
        }

        PublicElitePoolState elitePool = PublicPoolReader.GetCurrentElitePoolState(state);
        if (elitePool.Distribution.Count > 0)
        {
            var activeElites = elitePool.Distribution.Where(x => x.Probability > 0.0).ToList();
            if (activeElites.Count > 1)
            {
                targets.Add(new WhatIfTarget(
                    $"Random Legal Elite ({activeElites.Count} in bag)",
                    IsRandomWeighted: true,
                    FixedEncounterId: null,
                    WeightedPool: activeElites));
            }
            foreach (EncounterProbability ep in activeElites)
            {
                targets.Add(new WhatIfTarget(
                    $"Elite: {ep.DisplayName} ({ep.Probability * 100.0:0.#}%)",
                    IsRandomWeighted: false,
                    FixedEncounterId: ep.Id,
                    WeightedPool: null));
            }
        }

        PublicMonsterPoolState monsterPool = PublicPoolReader.GetCurrentMonsterPoolState(state);
        if (monsterPool.Distribution.Count > 0)
        {
            var activeMonsters = monsterPool.Distribution.Where(x => x.Probability > 0.0).ToList();
            string poolTag = monsterPool.IsWeakPool ? "Weak" : "Regular";
            if (activeMonsters.Count > 1)
            {
                targets.Add(new WhatIfTarget(
                    $"Random Legal Hallway ({poolTag}, {activeMonsters.Count} left)",
                    IsRandomWeighted: true,
                    FixedEncounterId: null,
                    WeightedPool: activeMonsters));
            }
            string itemPrefix = monsterPool.IsWeakPool ? "Weak" : "Hallway";
            foreach (EncounterProbability mp in activeMonsters)
            {
                targets.Add(new WhatIfTarget(
                    $"{itemPrefix}: {mp.DisplayName} ({mp.Probability * 100.0:0.#}%)",
                    IsRandomWeighted: false,
                    FixedEncounterId: mp.Id,
                    WeightedPool: null));
            }
        }

        return targets;
    }

    private void BuildLayout()
    {
        var dim = new ColorRect
        {
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
            Color = new Color(0.03f, 0.04f, 0.07f, 0.86f),
            MouseFilter = MouseFilterEnum.Stop,
        };
        AddChild(dim);

        var centerMargin = new MarginContainer
        {
            AnchorLeft = 0.05f,
            AnchorTop = 0.085f,
            AnchorRight = 0.95f,
            AnchorBottom = 0.94f,
        };
        AddChild(centerMargin);

        var frame = new PanelContainer();
        var frameStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.08f, 0.11f, 0.16f, 0.98f),
            BorderColor = new Color(0.45f, 0.68f, 0.92f, 0.95f),
            BorderWidthBottom = 2,
            BorderWidthLeft = 2,
            BorderWidthRight = 2,
            BorderWidthTop = 2,
            CornerRadiusBottomLeft = 10,
            CornerRadiusBottomRight = 10,
            CornerRadiusTopLeft = 10,
            CornerRadiusTopRight = 10,
            ContentMarginLeft = 20,
            ContentMarginRight = 20,
            ContentMarginTop = 16,
            ContentMarginBottom = 16,
        };
        frame.AddThemeStyleboxOverride("panel", frameStyle);
        centerMargin.AddChild(frame);

        var rootVbox = new VBoxContainer();
        rootVbox.AddThemeConstantOverride("separation", 12);
        frame.AddChild(rootVbox);

        // Header
        var topRow = new HBoxContainer();
        rootVbox.AddChild(topRow);
        var titleLbl = new Label
        {
            Text = $"What-If Combat Simulator — {_session.ScreenTitle}",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        titleLbl.AddThemeFontSizeOverride("font_size", 22);
        titleLbl.AddThemeColorOverride("font_color", new Color(0.98f, 0.87f, 0.54f));
        topRow.AddChild(titleLbl);

        _closeBtn = new Button
        {
            Name = "TrainModeWhatIfClose",
            Text = "Close & Return",
            CustomMinimumSize = new Vector2(150f, 36f),
        };
        _closeBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => { if (!_busy) _onClosed(); }));
        topRow.AddChild(_closeBtn);

        var desc = new Label
        {
            Text = "Tests hypothetical choices on fresh alternative seeds against public-legal encounters. Your real run & rewards stay untouched.",
        };
        desc.AddThemeFontSizeOverride("font_size", 13);
        desc.AddThemeColorOverride("font_color", new Color(0.76f, 0.81f, 0.89f));
        rootVbox.AddChild(desc);

        // Three-column body: Candidates (or Shop Package Builder) | Target Encounters | Controls & Scorecard
        bool hasShop = _session.ShopCatalog != null;
        var columns = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("separation", 16);
        rootVbox.AddChild(columns);

        // Col 1: Candidates / Visual Shop Package + HP Override
        var col1 = CreateSectionVBox(columns, hasShop ? "1. Build Shop Package" : "1. Hypothetical Choice", hasShop ? 0.45f : 0.27f);
        if (hasShop)
        {
            _shopBuilder = new NShopPackageBuilder(_session.ShopCatalog!, LocalContext.GetMe(_runState)!);
            col1.AddChild(_shopBuilder);
        }
        else
        {
            var candScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
            col1.AddChild(candScroll);
            var candList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            candList.AddThemeConstantOverride("separation", 6);
            candScroll.AddChild(candList);
            for (int i = 0; i < _session.Candidates.Count; i++)
            {
                int idx = i;
                WhatIfCandidate c = _session.Candidates[i];
                Texture2D? portrait = c.PreviewCard?.Portrait;
                var btn = new Button
                {
                    Name = $"TrainModeWhatIfCandidateBtn_{idx}",
                    Text = string.IsNullOrEmpty(c.DetailNote) ? c.Label : $"{c.Label} ({c.DetailNote})",
                    Icon = portrait,
                    ExpandIcon = portrait != null,
                    ToggleMode = true,
                    Alignment = HorizontalAlignment.Left,
                    CustomMinimumSize = new Vector2(0f, portrait != null ? 36f : 32f),
                };
                btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
                {
                    _session.SelectedCandidateIndex = idx;
                    SyncSelections();
                }));
                candList.AddChild(btn);
                _candidateButtons.Add(btn);
            }
        }

        // HP Override controls
        var hpBox = new HBoxContainer();
        hpBox.AddThemeConstantOverride("separation", 6);
        col1.AddChild(hpBox);

        _hpOverrideCheck = new CheckBox
        {
            Text = "Custom HP",
            ButtonPressed = _session.UseHpOverride,
        };
        _hpOverrideCheck.Connect(BaseButton.SignalName.Toggled, Callable.From<bool>(v =>
        {
            _session.UseHpOverride = v;
            SyncSelections();
            RefreshScorecard();
        }));
        hpBox.AddChild(_hpOverrideCheck);

        _hpMinusBtn = new Button { Text = "-5", CustomMinimumSize = new Vector2(36f, 28f) };
        _hpMinusBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => AdjustHp(-5)));
        hpBox.AddChild(_hpMinusBtn);

        _hpLabel = new Label { Text = $"{_session.HpOverride}" };
        hpBox.AddChild(_hpLabel);

        _hpPlusBtn = new Button { Text = "+5", CustomMinimumSize = new Vector2(36f, 28f) };
        _hpPlusBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => AdjustHp(5)));
        hpBox.AddChild(_hpPlusBtn);

        // Col 2: Target Encounters
        var col2 = CreateSectionVBox(columns, "2. Target Encounter (Public Legal Pools)", hasShop ? 0.21f : 0.30f);
        var tgtScroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        col2.AddChild(tgtScroll);
        var tgtList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        tgtList.AddThemeConstantOverride("separation", 6);
        tgtScroll.AddChild(tgtList);
        for (int i = 0; i < _targets.Count; i++)
        {
            int idx = i;
            var btn = new Button
            {
                Name = $"TrainModeWhatIfTargetBtn_{idx}",
                Text = _targets[i].Label,
                TooltipText = _targets[i].Label,
                ToggleMode = true,
                Alignment = HorizontalAlignment.Left,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0f, 32f),
            };
            btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
            {
                _session.SelectedTargetIndex = idx;
                SyncSelections();
                RefreshScorecard();
            }));
            tgtList.AddChild(btn);
            _targetButtons.Add(btn);
        }

        // Col 3: Run Controls, Comparison Scorecard, Outcome Strip & Trial DataTable
        var col3 = CreateSectionVBox(columns, "3. Simulate & Compare", hasShop ? 0.34f : 0.43f);
        _simFreshBtn = new Button
        {
            Name = "TrainModeWhatIfSimFresh",
            Text = "Simulate (Fresh Alt Seed)",
            CustomMinimumSize = new Vector2(0f, 40f),
        };
        _simFreshBtn.AddThemeColorOverride("font_color", new Color(0.98f, 0.90f, 0.60f));
        _simFreshBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => RunSimulationAsync(replayLast: false)));
        col3.AddChild(_simFreshBtn);

        _simReplayBtn = new Button
        {
            Text = "Replay Last Alt Seed",
            CustomMinimumSize = new Vector2(0f, 32f),
            Visible = false,
        };
        _simReplayBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => RunSimulationAsync(replayLast: true)));
        col3.AddChild(_simReplayBtn);

        _scopeBar = new NMatchScopeBar();
        _scopeBar.ScopeChanged += scope =>
        {
            _activeScope = scope;
            RefreshScorecard();
        };
        col3.AddChild(_scopeBar);

        _emptyHintLabel = new Label
        {
            Text = "No simulations run yet.\n\n" +
                   "Pick a candidate choice on the left, pick a Boss / Elite / Hallway target in the middle, " +
                   "and click Simulate. Each target enemy renders in its own independent scorecard and trial table.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(_emptyHintLabel, 13, TrainModeStyle.MutedGray);
        col3.AddChild(_emptyHintLabel);

        _targetSectionsScroll = new ScrollContainer
        {
            Name = "TrainModeWhatIfTargetSectionsScroll",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            Visible = false,
        };
        col3.AddChild(_targetSectionsScroll);

        _targetSectionsBox = new VBoxContainer
        {
            Name = "TrainModeWhatIfTargetSections",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _targetSectionsBox.AddThemeConstantOverride("separation", 10);
        _targetSectionsScroll.AddChild(_targetSectionsBox);
    }

    private static VBoxContainer CreateSectionVBox(HBoxContainer parent, string heading, float ratio)
    {
        var panel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = ratio,
        };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.11f, 0.14f, 0.21f, 0.95f),
            BorderColor = new Color(0.27f, 0.35f, 0.48f, 0.75f),
            BorderWidthBottom = 1,
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            ContentMarginLeft = 12,
            ContentMarginRight = 12,
            ContentMarginTop = 10,
            ContentMarginBottom = 10,
        };
        panel.AddThemeStyleboxOverride("panel", style);
        parent.AddChild(panel);

        var vbox = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        vbox.AddThemeConstantOverride("separation", 8);
        panel.AddChild(vbox);

        var lbl = new Label { Text = heading };
        lbl.AddThemeFontSizeOverride("font_size", 16);
        lbl.AddThemeColorOverride("font_color", new Color(0.62f, 0.86f, 0.98f));
        vbox.AddChild(lbl);
        return vbox;
    }

    private void AdjustHp(int delta)
    {
        Player? me = LocalContext.GetMe(_runState);
        int maxHp = me?.Creature.MaxHp ?? 999;
        _session.HpOverride = Math.Clamp(_session.HpOverride + delta, 1, maxHp);
        _session.UseHpOverride = true;
        _hpOverrideCheck.ButtonPressed = true;
        SyncSelections();
        RefreshScorecard();
    }

    private void SyncSelections()
    {
        _session.SelectedCandidateIndex = Math.Clamp(_session.SelectedCandidateIndex, 0, Math.Max(0, _candidateButtons.Count - 1));
        _session.SelectedTargetIndex = Math.Clamp(_session.SelectedTargetIndex, 0, Math.Max(0, _targetButtons.Count - 1));

        for (int i = 0; i < _candidateButtons.Count; i++)
            _candidateButtons[i].ButtonPressed = i == _session.SelectedCandidateIndex;
        for (int i = 0; i < _targetButtons.Count; i++)
            _targetButtons[i].ButtonPressed = i == _session.SelectedTargetIndex;

        Player? me = LocalContext.GetMe(_runState);
        int realHp = me?.Creature.CurrentHp ?? _session.HpOverride;
        int maxHp = me?.Creature.MaxHp ?? _session.HpOverride;
        _hpLabel.Text = _session.UseHpOverride ? $"{_session.HpOverride}/{maxHp}" : $"Live ({realHp}/{maxHp})";
        _hpMinusBtn.Disabled = _busy;
        _hpPlusBtn.Disabled = _busy;
    }

    private void RefreshScorecard()
    {
        bool hasSeed = !string.IsNullOrEmpty(_session.AltSeeds.LastAltSeed);
        _simReplayBtn.Visible = hasSeed;
        if (hasSeed)
        {
            _simReplayBtn.Text = "Replay Last Alt Seed";
            _simReplayBtn.TooltipText = $"Alt Seed: {_session.AltSeeds.LastAltSeed}";
        }

        foreach (Node ch in _targetSectionsBox.GetChildren())
        {
            _targetSectionsBox.RemoveChild(ch);
            ch.QueueFree();
        }

        IReadOnlyList<SandboxRunSummary> sessionHistory = _session.AltSeeds.History;
        var candidateEncounterIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (SandboxRunSummary s in sessionHistory)
        {
            if (!string.IsNullOrEmpty(s.EncounterId))
                candidateEncounterIds.Add(s.EncounterId);
        }

        if (_session.SelectedTargetIndex >= 0 && _session.SelectedTargetIndex < _targets.Count)
        {
            WhatIfTarget selectedTarget = _targets[_session.SelectedTargetIndex];
            if (!selectedTarget.IsRandomWeighted && !string.IsNullOrEmpty(selectedTarget.FixedEncounterId))
            {
                string encId = PublicPoolReader.FindEncounterById(_runState.Act, selectedTarget.FixedEncounterId)?.Id.Entry
                    ?? selectedTarget.FixedEncounterId;
                candidateEncounterIds.Add(encId);
            }
            else if (selectedTarget.WeightedPool != null)
            {
                foreach (EncounterProbability ep in selectedTarget.WeightedPool)
                {
                    if (!string.IsNullOrEmpty(ep.Id))
                        candidateEncounterIds.Add(ep.Id);
                }
            }
        }

        StateSnapshot querySnapshot = _session.UseHpOverride
            ? StateSnapshotHasher.PreviewMutatedState(_originStateSnapshot, overrideHp: _session.HpOverride)
            : _originStateSnapshot;

        var exactMatches = new List<SandboxRunSummary>();
        var nearHpMatches = new List<SandboxRunSummary>();
        foreach (string encId in candidateEncounterIds)
        {
            foreach (MatchedTrial m in RunStateRecorder.Store.QueryMatchingTrials(querySnapshot, encId, StateMatchScope.ExactState))
                exactMatches.Add(StateTrialStore.ToSandboxRunSummary(m));
            foreach (MatchedTrial m in RunStateRecorder.Store.QueryMatchingTrials(querySnapshot, encId, StateMatchScope.SameLoadoutWithinHp, maxHpDiff: 5))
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

        bool hasDisplayed = displayed.Count > 0;
        _emptyHintLabel.Visible = !hasDisplayed;
        _targetSectionsScroll.Visible = hasDisplayed;
        if (!hasDisplayed)
            return;

        bool showSourceCol = _activeScope != StateMatchScope.CurrentSession;
        SandboxRunSummary? latestTrial = _session.AltSeeds.LastSummary;
        List<(string TargetKey, string TargetName, List<SandboxRunSummary> Trials)> groups =
            TrialTableLogic.GroupByTarget(displayed);

        for (int idx = 0; idx < groups.Count; idx++)
        {
            (string targetKey, string targetName, List<SandboxRunSummary> groupTrials) = groups[idx];
            bool isCollapsed = _collapsedTargets.Contains(targetKey);
            bool containsLatest = latestTrial != null && groupTrials.Any(t => TrialTableLogic.IsSameTrial(t, latestTrial));
            OutcomeRangeStats groupStats = AltSeedSession.ComputeOutcomeRangeStats(groupTrials);

            var sectionPanel = new PanelContainer
            {
                Name = $"TrainModeTargetSection_{idx}",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            Color sectionBorder = containsLatest
                ? new Color(TrainModeStyle.Gold.R, TrainModeStyle.Gold.G, TrainModeStyle.Gold.B, 0.75f)
                : TrainModeStyle.CardBorder;
            sectionPanel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
                new Color(0.08f, 0.11f, 0.17f, 0.94f),
                sectionBorder,
                borderWidth: 1,
                radius: 6,
                padH: 8,
                padV: 8));
            _targetSectionsBox.AddChild(sectionPanel);

            var sectionVbox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            sectionVbox.AddThemeConstantOverride("separation", 6);
            sectionPanel.AddChild(sectionVbox);

            var headerRow = new HBoxContainer();
            headerRow.AddThemeConstantOverride("separation", 8);
            sectionVbox.AddChild(headerRow);

            var toggleBtn = new Button
            {
                Name = $"TrainModeTargetToggle_{idx}",
                Text = isCollapsed ? "▸" : "▾",
                FocusMode = FocusModeEnum.None,
                CustomMinimumSize = new Vector2(26f, 26f),
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                TooltipText = isCollapsed ? $"Expand {targetName} results" : $"Collapse {targetName} results",
            };
            toggleBtn.AddThemeStyleboxOverride("normal", TrainModeStyle.MakeFlatBox(TrainModeStyle.RowEvenBg, TrainModeStyle.CardBorder, 1, 4, 0, 0));
            toggleBtn.AddThemeStyleboxOverride("hover", TrainModeStyle.MakeFlatBox(TrainModeStyle.RowHoverBg, TrainModeStyle.Gold, 1, 4, 0, 0));
            toggleBtn.AddThemeStyleboxOverride("pressed", TrainModeStyle.MakeFlatBox(TrainModeStyle.RowOddBg, TrainModeStyle.Gold, 1, 4, 0, 0));
            TrainModeStyle.ApplyButtonTextStyle(toggleBtn, 14, TrainModeStyle.Gold, TrainModeStyle.Cream);
            headerRow.AddChild(toggleBtn);

            EncounterModel? targetEnc = !string.IsNullOrEmpty(targetKey)
                ? PublicPoolReader.FindEncounterById(_runState.Act, targetKey)
                : null;
            List<MonsterModel> miniMonsters = targetEnc != null
                ? targetEnc.CanonicalInstance.AllPossibleMonsters.GroupBy(m => m.GetType()).Select(g => g.First()).ToList()
                : new List<MonsterModel>();
            if (miniMonsters.Count > 0)
            {
                const float miniW = 46f;
                const float miniH = 30f;
                Panel miniFrame = MonsterPortraitHelper.CreatePortraitFrame(
                    $"TrainModeTargetPortrait_{idx}",
                    width: miniW,
                    height: miniH,
                    radius: 4);
                headerRow.AddChild(miniFrame);
                MonsterPortraitHelper.PopulateWhenInTree(miniFrame, miniMonsters, miniW, miniH, maxShown: 2, pad: 2f, maxScale: 0.8f);
            }

            var titleLbl = new Label
            {
                Name = "TrainModeTargetSectionTitle",
                Text = targetName,
                VerticalAlignment = VerticalAlignment.Center,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            };
            TrainModeStyle.ApplyLabelStyle(titleLbl, 14, TrainModeStyle.Gold);
            headerRow.AddChild(titleLbl);

            string collapsedBriefText = groupStats.Trials > 0
                ? $"{groupStats.Wins}W/{groupStats.Defeats}L · med -{TrainModeStyle.FormatCompactNumber(groupStats.MedianHpLost)} HP"
                : "all cancelled";
            var collapsedBriefLbl = new Label
            {
                Name = $"TrainModeTargetCollapsedSummary_{idx}",
                Text = collapsedBriefText,
                VerticalAlignment = VerticalAlignment.Center,
                Visible = isCollapsed,
            };
            TrainModeStyle.ApplyLabelStyle(collapsedBriefLbl, 12,
                groupStats.Defeats > 0 ? TrainModeStyle.WarnAmber : TrainModeStyle.MutedGray);
            headerRow.AddChild(collapsedBriefLbl);

            var countLbl = new Label
            {
                Name = "TrainModeTargetSectionCount",
                Text = $"{groupTrials.Count}x",
                VerticalAlignment = VerticalAlignment.Center,
            };
            TrainModeStyle.ApplyLabelStyle(countLbl, 13, TrainModeStyle.LightSlate);
            headerRow.AddChild(countLbl);

            var bodyBox = new VBoxContainer
            {
                Name = $"TrainModeTargetBody_{idx}",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                Visible = !isCollapsed,
            };
            bodyBox.AddThemeConstantOverride("separation", 6);
            sectionVbox.AddChild(bodyBox);

            var comparisonTable = new NComparisonSummaryTable();
            comparisonTable.UpdateGroups(groupTrials, highlightedTrial: latestTrial);
            bodyBox.AddChild(comparisonTable);

            var rangeStrip = new NOutcomeRangeStrip();
            rangeStrip.UpdateHistory(groupTrials, groupStats, highlightedTrial: latestTrial);
            bodyBox.AddChild(rangeStrip);

            var historyTable = new NTrialHistoryTable(
                showCandidateColumn: true,
                showSourceColumn: showSourceCol,
                embedWithoutInnerScroll: true,
                onToggleCancelled: OnToggleTrialCancelled);
            if (_perTargetSorts.TryGetValue(targetKey, out (TrialSortColumn Col, bool Desc) savedSort))
                historyTable.SetSort(savedSort.Col, savedSort.Desc);
            string capturedTargetKey = targetKey;
            string capturedTargetName = targetName;
            historyTable.SortChanged += (col, desc) => _perTargetSorts[capturedTargetKey] = (col, desc);
            historyTable.SetHistory(groupTrials, highlightedTrial: latestTrial);
            bodyBox.AddChild(historyTable);

            toggleBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
            {
                bool nowCollapsed = _collapsedTargets.Add(capturedTargetKey);
                if (!nowCollapsed)
                    _collapsedTargets.Remove(capturedTargetKey);
                bodyBox.Visible = !nowCollapsed;
                collapsedBriefLbl.Visible = nowCollapsed;
                toggleBtn.Text = nowCollapsed ? "▸" : "▾";
                toggleBtn.TooltipText = nowCollapsed ? $"Expand {capturedTargetName} results" : $"Collapse {capturedTargetName} results";
            }));
        }
    }

    private void OnToggleTrialCancelled(SandboxRunSummary summary, bool isCancelled)
    {
        _session.AltSeeds.SetTrialCancelled(summary, isCancelled);
        RunStateRecorder.SetTrialCancelled(summary.TrialId, isCancelled);
        RefreshScorecard();
    }

    private async void RunSimulationAsync(bool replayLast)
    {
        if (_busy || (_shopBuilder == null && _session.Candidates.Count == 0) || _targets.Count == 0)
            return;

        _busy = true;
        SetControlsDisabled(true);
        try
        {
            WhatIfCandidate cand = _shopBuilder != null
                ? _shopBuilder.BuildActiveCandidate()
                : _session.Candidates[_session.SelectedCandidateIndex];
            WhatIfTarget target = _targets[_session.SelectedTargetIndex];
            string seed = replayLast && !string.IsNullOrEmpty(_session.AltSeeds.LastAltSeed)
                ? _session.AltSeeds.LastAltSeed!
                : _session.AltSeeds.NextFreshSeed();

            EncounterModel? encounter = ResolveTargetEncounter(target, seed);
            if (encounter == null)
                return;

            string? contextTag = (target.Label.StartsWith("Act Boss", StringComparison.Ordinal)
                               || target.Label.StartsWith("2nd Boss", StringComparison.Ordinal))
                ? "Boss"
                : null;

            var scenario = new SandboxScenario
            {
                RoomKind = SandboxRoomKind.Combat,
                CanonicalEncounter = encounter,
                AltSeed = seed,
                CandidateLabel = cand.Label,
                TargetName = GuideResolver.SafeLocText(encounter.Title, encounter.Id.Entry),
                IsWhatIf = true,
                OriginFloor = _runState.TotalFloor,
                TargetContextTag = contextTag,
                Mutations = cand.Mutations,
                OverrideStartHp = _session.UseHpOverride ? _session.HpOverride : null,
            };

            SandboxRunSummary summary = await DetachedSandboxRunner.RunAsync(scenario);
            if (!GodotObject.IsInstanceValid(this))
                return;
            _session.AltSeeds.RecordSummary(summary);
            _collapsedTargets.Remove(TrialTableLogic.GetTargetKey(summary));
            RefreshScorecard();
        }
        catch (Exception ex)
        {
            Log.Error($"[TrainingMode] What-If simulation failed: {ex}");
        }
        finally
        {
            _busy = false;
            if (GodotObject.IsInstanceValid(this))
            {
                SetControlsDisabled(false);
                SyncSelections();
            }
        }
    }

    private EncounterModel? ResolveTargetEncounter(WhatIfTarget target, string seed)
    {
        if (!target.IsRandomWeighted && target.FixedEncounterId != null)
            return PublicPoolReader.FindEncounterById(_runState.Act, target.FixedEncounterId);

        if (target.WeightedPool == null || target.WeightedPool.Count == 0)
            return null;

        // Deterministic per (altSeed, targetLabel) weighted sample from public distribution.
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed + "|" + target.Label));
        ulong u64 = BitConverter.ToUInt64(hash, 0);
        double u = (u64 >> 11) * (1.0 / (1UL << 53));
        double total = target.WeightedPool.Sum(x => x.Probability);
        double targetVal = u * total;
        double cum = 0.0;
        string pickedId = target.WeightedPool[^1].Id;
        foreach (EncounterProbability ep in target.WeightedPool)
        {
            cum += ep.Probability;
            if (targetVal <= cum)
            {
                pickedId = ep.Id;
                break;
            }
        }
        return PublicPoolReader.FindEncounterById(_runState.Act, pickedId);
    }

    private void SetControlsDisabled(bool disabled)
    {
        _simFreshBtn.Disabled = disabled;
        _simReplayBtn.Disabled = disabled;
        _closeBtn.Disabled = disabled;
        _shopBuilder?.SetControlsDisabled(disabled);
        foreach (Button b in _candidateButtons) b.Disabled = disabled;
        foreach (Button b in _targetButtons) b.Disabled = disabled;
    }
}

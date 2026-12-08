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

    private readonly List<Button> _candidateButtons = new();
    private readonly List<Button> _targetButtons = new();
    private Label _hpLabel = null!;
    private CheckBox _hpOverrideCheck = null!;
    private Button _hpMinusBtn = null!;
    private Button _hpPlusBtn = null!;
    private Button _simFreshBtn = null!;
    private Button _simReplayBtn = null!;
    private Button _closeBtn = null!;
    private Label _emptyHintLabel = null!;
    private PanelContainer _comparisonPanel = null!;
    private VBoxContainer _comparisonRowsBox = null!;
    private NOutcomeRangeStrip _rangeStrip = null!;
    private NTrialHistoryTable _historyTable = null!;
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
        _targets = BuildTargets(runState);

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

    private static List<WhatIfTarget> BuildTargets(RunState state)
    {
        var targets = new List<WhatIfTarget>();
        ActModel act = state.Act;

        EncounterModel boss = act.BossEncounter.CanonicalInstance;
        targets.Add(new WhatIfTarget(
            $"Act Boss: {GuideResolver.SafeLocText(boss.Title, boss.Id.Entry)}",
            IsRandomWeighted: false,
            FixedEncounterId: boss.Id.Entry,
            WeightedPool: null));

        if (act.SecondBossEncounter != null)
        {
            EncounterModel b2 = act.SecondBossEncounter.CanonicalInstance;
            targets.Add(new WhatIfTarget(
                $"2nd Boss: {GuideResolver.SafeLocText(b2.Title, b2.Id.Entry)}",
                IsRandomWeighted: false,
                FixedEncounterId: b2.Id.Entry,
                WeightedPool: null));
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
            foreach (EncounterProbability mp in activeMonsters)
            {
                targets.Add(new WhatIfTarget(
                    $"Hallway ({poolTag}): {mp.DisplayName} ({mp.Probability * 100.0:0.#}%)",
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
            AnchorTop = 0.06f,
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

        // Three-column body: Candidates | Target Encounters | Controls & Scorecard
        var columns = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("separation", 16);
        rootVbox.AddChild(columns);

        // Col 1: Candidates + HP Override
        var col1 = CreateSectionVBox(columns, "1. Hypothetical Choice", 0.27f);
        var candScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        col1.AddChild(candScroll);
        var candList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        candList.AddThemeConstantOverride("separation", 6);
        candScroll.AddChild(candList);
        for (int i = 0; i < _session.Candidates.Count; i++)
        {
            int idx = i;
            WhatIfCandidate c = _session.Candidates[i];
            var btn = new Button
            {
                Text = string.IsNullOrEmpty(c.DetailNote) ? c.Label : $"{c.Label} ({c.DetailNote})",
                ToggleMode = true,
                Alignment = HorizontalAlignment.Left,
                CustomMinimumSize = new Vector2(0f, 32f),
            };
            btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
            {
                _session.SelectedCandidateIndex = idx;
                SyncSelections();
            }));
            candList.AddChild(btn);
            _candidateButtons.Add(btn);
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
        var col2 = CreateSectionVBox(columns, "2. Target Encounter (Public Legal Pools)", 0.30f);
        var tgtScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        col2.AddChild(tgtScroll);
        var tgtList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        tgtList.AddThemeConstantOverride("separation", 6);
        tgtScroll.AddChild(tgtList);
        for (int i = 0; i < _targets.Count; i++)
        {
            int idx = i;
            var btn = new Button
            {
                Text = _targets[i].Label,
                ToggleMode = true,
                Alignment = HorizontalAlignment.Left,
                CustomMinimumSize = new Vector2(0f, 32f),
            };
            btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
            {
                _session.SelectedTargetIndex = idx;
                SyncSelections();
            }));
            tgtList.AddChild(btn);
            _targetButtons.Add(btn);
        }

        // Col 3: Run Controls, Comparison Scorecard, Outcome Strip & Trial DataTable
        var col3 = CreateSectionVBox(columns, "3. Simulate & Compare", 0.43f);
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

        _emptyHintLabel = new Label
        {
            Text = "No simulations run yet.\n\n" +
                   "Pick a candidate choice on the left, pick a Boss / Elite / Hallway target in the middle, " +
                   "and click Simulate. Use Replay Last Alt Seed to compare Candidate A vs Candidate B on the exact same RNG roll.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(_emptyHintLabel, 13, TrainModeStyle.MutedGray);
        col3.AddChild(_emptyHintLabel);

        _comparisonPanel = BuildComparisonSummaryCard(out _comparisonRowsBox);
        col3.AddChild(_comparisonPanel);

        _rangeStrip = new NOutcomeRangeStrip();
        col3.AddChild(_rangeStrip);

        _historyTable = new NTrialHistoryTable(showCandidateColumn: true);
        col3.AddChild(_historyTable);
    }

    private static PanelContainer BuildComparisonSummaryCard(out VBoxContainer rowsBox)
    {
        var panel = new PanelContainer
        {
            Name = "TrainModeWhatIfComparisonTable",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Visible = false,
        };
        panel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.CardBg, TrainModeStyle.CardBorder, borderWidth: 1, radius: 6, padH: 8, padV: 6));

        var vbox = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 4);
        panel.AddChild(vbox);

        var headerPad = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        headerPad.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.HeaderBg, TrainModeStyle.CardBorder, borderWidth: 0, radius: 3, padH: 4, padV: 2));
        vbox.AddChild(headerPad);

        var header = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        header.AddThemeConstantOverride("separation", 6);
        header.AddChild(TrainModeStyle.MakeCellLabel("Choice", 110f, true, HorizontalAlignment.Left, TrainModeStyle.MutedGray, 12));
        header.AddChild(TrainModeStyle.MakeCellLabel("N", 30f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
        header.AddChild(TrainModeStyle.MakeCellLabel("W/L", 44f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
        header.AddChild(TrainModeStyle.MakeCellLabel("Avg", 48f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
        header.AddChild(TrainModeStyle.MakeCellLabel("Range", 72f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
        header.AddChild(TrainModeStyle.MakeCellLabel("Turns", 42f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
        headerPad.AddChild(header);

        rowsBox = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        rowsBox.AddThemeConstantOverride("separation", 2);
        vbox.AddChild(rowsBox);
        return panel;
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

        IReadOnlyList<SandboxRunSummary> history = _session.AltSeeds.History;
        bool hasHistory = history.Count > 0;
        _emptyHintLabel.Visible = !hasHistory;
        _comparisonPanel.Visible = hasHistory;

        if (!hasHistory)
        {
            _rangeStrip.UpdateHistory(history, _session.AltSeeds.GetOutcomeRangeStats());
            _historyTable.SetHistory(history);
            return;
        }

        foreach (Node ch in _comparisonRowsBox.GetChildren())
        {
            _comparisonRowsBox.RemoveChild(ch);
            ch.QueueFree();
        }

        var groups = history.GroupBy(h => (h.CandidateLabel, h.TargetName)).ToList();
        bool multipleTargets = groups.Select(g => g.Key.TargetName).Distinct(StringComparer.Ordinal).Count() > 1;
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            OutcomeRangeStats st = _session.AltSeeds.GetOutcomeRangeStats(g.Key.CandidateLabel, g.Key.TargetName);
            string choiceLabel = multipleTargets ? $"{g.Key.CandidateLabel} ({g.Key.TargetName})" : g.Key.CandidateLabel;

            var rowPanel = new PanelContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0f, 24f),
                MouseFilter = MouseFilterEnum.Stop,
                TooltipText = $"{g.Key.CandidateLabel} vs {g.Key.TargetName}: {st.Trials} trial(s), HP lost {st.MinHpLost}–{st.MaxHpLost} (med {TrainModeStyle.FormatCompactNumber(st.MedianHpLost)}, avg {st.AvgHpLost.ToString("0.0", CultureInfo.InvariantCulture)})",
            };
            rowPanel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
                (i & 1) == 1 ? TrainModeStyle.RowOddBg : TrainModeStyle.RowEvenBg,
                Colors.Transparent,
                borderWidth: 0,
                radius: 3,
                padH: 4,
                padV: 2));

            var hbox = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            hbox.AddThemeConstantOverride("separation", 6);
            rowPanel.AddChild(hbox);

            string avgStr = TrainModeStyle.FormatCompactNumber(st.AvgNetHpDelta);
            if (st.AvgNetHpDelta > 0.05) avgStr = "+" + avgStr;
            string rangeStr = st.BestNetHpDelta == st.WorstNetHpDelta
                ? TrainModeStyle.FormatSignedInt(st.BestNetHpDelta)
                : $"{TrainModeStyle.FormatSignedInt(st.BestNetHpDelta)}..{TrainModeStyle.FormatSignedInt(st.WorstNetHpDelta)}";

            hbox.AddChild(TrainModeStyle.MakeCellLabel(choiceLabel, 110f, true, HorizontalAlignment.Left, TrainModeStyle.Cream, 12));
            hbox.AddChild(TrainModeStyle.MakeCellLabel($"{st.Trials}x", 30f, false, HorizontalAlignment.Right, TrainModeStyle.Gold, 12));
            hbox.AddChild(TrainModeStyle.MakeCellLabel($"{st.Wins}/{st.Defeats}", 44f, false, HorizontalAlignment.Right, st.Defeats > 0 ? TrainModeStyle.WarnAmber : TrainModeStyle.WinGreen, 12));
            hbox.AddChild(TrainModeStyle.MakeCellLabel(avgStr, 48f, false, HorizontalAlignment.Right, TrainModeStyle.SeverityColorForDamageValue(st.AvgHpLost), 12));
            hbox.AddChild(TrainModeStyle.MakeCellLabel(rangeStr, 72f, false, HorizontalAlignment.Right, TrainModeStyle.LightSlate, 12));
            hbox.AddChild(TrainModeStyle.MakeCellLabel(st.AvgTurns.ToString("0.0", CultureInfo.InvariantCulture), 42f, false, HorizontalAlignment.Right, TrainModeStyle.LightSlate, 12));
            _comparisonRowsBox.AddChild(rowPanel);
        }

        _rangeStrip.UpdateHistory(history, _session.AltSeeds.GetOutcomeRangeStats());
        _historyTable.SetHistory(history);
    }

    private async void RunSimulationAsync(bool replayLast)
    {
        if (_busy || _session.Candidates.Count == 0 || _targets.Count == 0)
            return;

        _busy = true;
        SetControlsDisabled(true);
        try
        {
            WhatIfCandidate cand = _session.Candidates[_session.SelectedCandidateIndex];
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
            _session.AltSeeds.RecordSummary(summary);
            RefreshScorecard();
        }
        finally
        {
            _busy = false;
            SetControlsDisabled(false);
            SyncSelections();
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
        foreach (Button b in _candidateButtons) b.Disabled = disabled;
        foreach (Button b in _targetButtons) b.Disabled = disabled;
    }
}

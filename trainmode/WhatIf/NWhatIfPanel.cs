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
/// Shop, Rest Site, Events) using a condensed top control bar (wrapping candidate chips or visual
/// shop rug + target OptionButton + SafeTest Simulate button) and 100% width per-target tables below.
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
    private OptionButton _targetSelect = null!;
    private Panel _targetPortraitFrame = null!;
    private IReadOnlyList<MonsterGuide> _activeTargetGuides = Array.Empty<MonsterGuide>();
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
        CombatMonsterHoverHost.HideAll();
    }

    public void AfterOverlayClosed()
    {
        _closed = true;
        Visible = false;
        ProcessMode = ProcessModeEnum.Disabled;
        CombatMonsterHoverHost.HideAll();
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
        RefreshTargetPortrait();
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
            Color = TrainModeStyle.BackdropColor,
            MouseFilter = MouseFilterEnum.Stop,
        };
        AddChild(dim);

        var centerMargin = new MarginContainer
        {
            AnchorLeft = 0.025f,
            AnchorTop = 0.04f,
            AnchorRight = 0.975f,
            AnchorBottom = 0.96f,
        };
        AddChild(centerMargin);

        var frame = new PanelContainer();
        TrainModeStyle.StyleFramePanel(frame, TrainModeStyle.FrameBorder, radius: 10, padH: 20, padV: 16);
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
            Text = $"What-If Combat Simulator — {_session.ScreenTitle}",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        TrainModeStyle.ApplyLabelStyle(titleLbl, TrainModeStyle.SizePageTitle, TrainModeStyle.Gold, bold: true, titleFont: true);
        topRow.AddChild(titleLbl);

        _closeBtn = new Button
        {
            Name = "TrainModeWhatIfClose",
            Text = "Close & Return",
            CustomMinimumSize = new Vector2(168f, 40f),
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.StyleActionButton(_closeBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 40f, radius: 6, padH: 14, padV: 4);
        _closeBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => { if (!_busy) _onClosed(); }));
        topRow.AddChild(_closeBtn);

        // Condensed Top Control Card (Candidate picks or Shop rug + Single horizontal Target/HP/Simulate bar)
        var controlCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        TrainModeStyle.StyleCardPanel(controlCard, TrainModeStyle.CardBorder, radius: 8, padH: 14, padV: 12);
        rootVbox.AddChild(controlCard);

        var controlVbox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        controlVbox.AddThemeConstantOverride("separation", 10);
        controlCard.AddChild(controlVbox);

        bool hasShop = _session.ShopCatalog != null;
        if (hasShop)
        {
            _shopBuilder = new NShopPackageBuilder(_session.ShopCatalog!, LocalContext.GetMe(_runState)!)
            {
                CustomMinimumSize = new Vector2(0f, 250f),
                SizeFlagsVertical = SizeFlags.ShrinkBegin,
            };
            controlVbox.AddChild(_shopBuilder);
        }
        else
        {
            var candFlow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            candFlow.AddThemeConstantOverride("h_separation", 8);
            candFlow.AddThemeConstantOverride("v_separation", 6);
            controlVbox.AddChild(candFlow);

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
                    FocusMode = FocusModeEnum.None,
                    CustomMinimumSize = new Vector2(180f, 40f),
                };
                btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
                {
                    _session.SelectedCandidateIndex = idx;
                    SyncSelections();
                }));
                candFlow.AddChild(btn);
                _candidateButtons.Add(btn);
            }
        }

        // Single Horizontal Bar: [Hoverable Portrait] [Target OptionButton] [HP Override] [Simulate (Alt Seed)] [Replay]
        var actionBar = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actionBar.AddThemeConstantOverride("separation", 12);
        controlVbox.AddChild(actionBar);

        _targetPortraitFrame = MonsterPortraitHelper.CreatePortraitFrame(
            "TrainModeWhatIfTargetPortrait",
            width: 84f,
            height: 50f,
            bgColor: TrainModeStyle.CardBg,
            borderColor: TrainModeStyle.FrameBorder,
            radius: 6,
            mouseFilter: MouseFilterEnum.Stop);
        _targetPortraitFrame.TooltipText = "Hover to view target monster behavior graph";
        actionBar.AddChild(_targetPortraitFrame);
        CombatMonsterHoverHost.AttachPortraitHover(
            _targetPortraitFrame,
            () => _activeTargetGuides,
            this,
            _runState);

        var targetLbl = new Label
        {
            Text = "Target:",
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(targetLbl, TrainModeStyle.SizeTableCell, TrainModeStyle.MutedGray, bold: true);
        actionBar.AddChild(targetLbl);

        _targetSelect = new OptionButton
        {
            Name = "TrainModeWhatIfTargetSelect",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(280f, 46f),
            FocusMode = FocusModeEnum.None,
        };
        for (int i = 0; i < _targets.Count; i++)
            _targetSelect.AddItem(_targets[i].Label, i);
        TrainModeStyle.StyleOptionButton(_targetSelect, TrainModeStyle.SizeTableCell, minHeight: 46f);
        _targetSelect.Connect(OptionButton.SignalName.ItemSelected, Callable.From<long>(idx =>
        {
            _session.SelectedTargetIndex = (int)idx;
            SyncSelections();
            RefreshTargetPortrait();
            RefreshScorecard();
        }));
        actionBar.AddChild(_targetSelect);

        // Compact HP Override group
        var hpBox = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        hpBox.AddThemeConstantOverride("separation", 6);
        actionBar.AddChild(hpBox);

        _hpOverrideCheck = new CheckBox
        {
            Text = "HP",
            ButtonPressed = _session.UseHpOverride,
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.ApplyButtonTextStyle(_hpOverrideCheck, TrainModeStyle.SizeCaption, TrainModeStyle.LightSlate, TrainModeStyle.Cream);
        _hpOverrideCheck.Connect(BaseButton.SignalName.Toggled, Callable.From<bool>(v =>
        {
            _session.UseHpOverride = v;
            SyncSelections();
            RefreshScorecard();
        }));
        hpBox.AddChild(_hpOverrideCheck);

        _hpMinusBtn = new Button { Text = "-5", CustomMinimumSize = new Vector2(44f, 38f), FocusMode = FocusModeEnum.None };
        TrainModeStyle.StyleActionButton(_hpMinusBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 38f, radius: 5, padH: 8, padV: 2);
        _hpMinusBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => AdjustHp(-5)));
        hpBox.AddChild(_hpMinusBtn);

        _hpLabel = new Label
        {
            Text = $"{_session.HpOverride}",
            VerticalAlignment = VerticalAlignment.Center,
            CustomMinimumSize = new Vector2(96f, 0f),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        TrainModeStyle.ApplyLabelStyle(_hpLabel, TrainModeStyle.SizeCaption, TrainModeStyle.Cream, bold: true);
        hpBox.AddChild(_hpLabel);

        _hpPlusBtn = new Button { Text = "+5", CustomMinimumSize = new Vector2(44f, 38f), FocusMode = FocusModeEnum.None };
        TrainModeStyle.StyleActionButton(_hpPlusBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 38f, radius: 5, padH: 8, padV: 2);
        _hpPlusBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => AdjustHp(5)));
        hpBox.AddChild(_hpPlusBtn);

        _simReplayBtn = new Button
        {
            Text = "Replay Last",
            CustomMinimumSize = new Vector2(126f, 46f),
            FocusMode = FocusModeEnum.None,
            Visible = false,
        };
        TrainModeStyle.StyleActionButton(_simReplayBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 46f, radius: 6, padH: 12, padV: 4);
        _simReplayBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => RunSimulationAsync(replayLast: true)));
        actionBar.AddChild(_simReplayBtn);

        // Universal SafeTest styling for Simulate Fight
        _simFreshBtn = new Button
        {
            Name = "TrainModeWhatIfSimFresh",
            Text = "Simulate (Alt Seed)",
            CustomMinimumSize = new Vector2(226f, 46f),
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.StyleActionButton(_simFreshBtn, ActionButtonRole.SafeTest, TrainModeStyle.SizeActionButton, minHeight: 46f);
        _simFreshBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => RunSimulationAsync(replayLast: false)));
        actionBar.AddChild(_simFreshBtn);

        // 100% Full-Width Per-Target Results Area below
        var resultsPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        TrainModeStyle.StyleCardPanel(resultsPanel, TrainModeStyle.CardBorder, radius: 8, padH: 16, padV: 12);
        rootVbox.AddChild(resultsPanel);

        var resultsVbox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        resultsVbox.AddThemeConstantOverride("separation", 10);
        resultsPanel.AddChild(resultsVbox);

        var resultsHeader = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        resultsHeader.AddThemeConstantOverride("separation", 12);
        resultsVbox.AddChild(resultsHeader);

        var resultsTitle = new Label
        {
            Text = "Results by Target",
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(resultsTitle, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Gold, bold: true, titleFont: true);
        resultsHeader.AddChild(resultsTitle);

        _scopeBar = new NMatchScopeBar();
        _scopeBar.ScopeChanged += scope =>
        {
            _activeScope = scope;
            RefreshScorecard();
        };
        resultsHeader.AddChild(_scopeBar);

        _emptyHintLabel = new Label
        {
            Text = "No simulations run yet. Pick an option and target above, then click Simulate (Alt Seed). Each target renders in its own full-width table below.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(_emptyHintLabel, TrainModeStyle.SizeBody, TrainModeStyle.MutedGray);
        resultsVbox.AddChild(_emptyHintLabel);

        _targetSectionsScroll = new ScrollContainer
        {
            Name = "TrainModeWhatIfTargetSectionsScroll",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            Visible = false,
        };
        resultsVbox.AddChild(_targetSectionsScroll);

        _targetSectionsBox = new VBoxContainer
        {
            Name = "TrainModeWhatIfTargetSections",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _targetSectionsBox.AddThemeConstantOverride("separation", 12);
        _targetSectionsScroll.AddChild(_targetSectionsBox);
    }

    private void RefreshTargetPortrait()
    {
        if (!GodotObject.IsInstanceValid(_targetPortraitFrame))
            return;

        foreach (Node ch in _targetPortraitFrame.GetChildren())
        {
            _targetPortraitFrame.RemoveChild(ch);
            ch.QueueFree();
        }
        _activeTargetGuides = Array.Empty<MonsterGuide>();

        if (_session.SelectedTargetIndex < 0 || _session.SelectedTargetIndex >= _targets.Count)
            return;

        WhatIfTarget tgt = _targets[_session.SelectedTargetIndex];
        string? encId = !tgt.IsRandomWeighted
            ? tgt.FixedEncounterId
            : tgt.WeightedPool?.FirstOrDefault()?.Id;
        if (string.IsNullOrEmpty(encId))
            return;

        EncounterModel? enc = PublicPoolReader.FindEncounterById(_runState.Act, encId);
        if (enc == null)
            return;

        CombatGuide guide = GuideResolver.BuildCombatGuide(enc, _runState);
        _activeTargetGuides = guide.Monsters;
        List<MonsterModel> models = guide.Monsters
            .Where(m => m.CanonicalMonster != null)
            .Select(m => m.CanonicalMonster!)
            .ToList();
        if (models.Count > 0)
        {
            MonsterPortraitHelper.PopulateWhenInTree(
                _targetPortraitFrame, models, 84f, 50f, dimmed: false, maxShown: 2, pad: 2f, maxScale: 0.9f);
        }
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
        _session.SelectedTargetIndex = Math.Clamp(_session.SelectedTargetIndex, 0, Math.Max(0, _targets.Count - 1));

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

        if (_targets.Count > 0 && _targetSelect.Selected != _session.SelectedTargetIndex)
            _targetSelect.Select(_session.SelectedTargetIndex);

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
            _simReplayBtn.TooltipText = $"Alt Seed: {_session.AltSeeds.LastAltSeed}";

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
            Color sectionBorder = containsLatest ? TrainModeStyle.Gold : TrainModeStyle.CardBorder;
            TrainModeStyle.StyleFramePanel(sectionPanel, sectionBorder, radius: 8, padH: 12, padV: 10);
            _targetSectionsBox.AddChild(sectionPanel);

            var sectionVbox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            sectionVbox.AddThemeConstantOverride("separation", 8);
            sectionPanel.AddChild(sectionVbox);

            var headerRow = new HBoxContainer();
            headerRow.AddThemeConstantOverride("separation", 10);
            sectionVbox.AddChild(headerRow);

            var toggleBtn = new Button
            {
                Name = $"TrainModeTargetToggle_{idx}",
                Text = isCollapsed ? "▸" : "▾",
                FocusMode = FocusModeEnum.None,
                CustomMinimumSize = new Vector2(32f, 32f),
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                TooltipText = isCollapsed ? $"Expand {targetName} results" : $"Collapse {targetName} results",
            };
            TrainModeStyle.StyleActionButton(toggleBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeTableCell, minHeight: 32f, radius: 5, padH: 4, padV: 2);
            headerRow.AddChild(toggleBtn);

            EncounterModel? targetEnc = !string.IsNullOrEmpty(targetKey)
                ? PublicPoolReader.FindEncounterById(_runState.Act, targetKey)
                : null;
            List<MonsterModel> miniMonsters = targetEnc != null
                ? targetEnc.CanonicalInstance.AllPossibleMonsters.GroupBy(m => m.GetType()).Select(g => g.First()).ToList()
                : new List<MonsterModel>();
            if (miniMonsters.Count > 0 && targetEnc != null)
            {
                const float miniW = 58f;
                const float miniH = 38f;
                Panel miniFrame = MonsterPortraitHelper.CreatePortraitFrame(
                    $"TrainModeTargetPortrait_{idx}",
                    width: miniW,
                    height: miniH,
                    radius: 5,
                    mouseFilter: MouseFilterEnum.Stop);
                miniFrame.TooltipText = "Hover for monster behavior graph";
                headerRow.AddChild(miniFrame);
                MonsterPortraitHelper.PopulateWhenInTree(miniFrame, miniMonsters, miniW, miniH, maxShown: 2, pad: 2f, maxScale: 0.85f);
                EncounterModel capturedEnc = targetEnc;
                CombatMonsterHoverHost.AttachPortraitHover(
                    miniFrame,
                    () => GuideResolver.BuildCombatGuide(capturedEnc, _runState).Monsters,
                    this,
                    _runState);
            }

            var titleLbl = new Label
            {
                Name = "TrainModeTargetSectionTitle",
                Text = targetName,
                VerticalAlignment = VerticalAlignment.Center,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            };
            TrainModeStyle.ApplyLabelStyle(titleLbl, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Gold, bold: true, titleFont: true);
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
            TrainModeStyle.ApplyLabelStyle(collapsedBriefLbl, TrainModeStyle.SizeCaption,
                groupStats.Defeats > 0 ? TrainModeStyle.WarnAmber : TrainModeStyle.MutedGray);
            headerRow.AddChild(collapsedBriefLbl);

            var countLbl = new Label
            {
                Name = "TrainModeTargetSectionCount",
                Text = $"{groupTrials.Count}x",
                VerticalAlignment = VerticalAlignment.Center,
            };
            TrainModeStyle.ApplyLabelStyle(countLbl, TrainModeStyle.SizeTableCell, TrainModeStyle.LightSlate, bold: true);
            headerRow.AddChild(countLbl);

            var bodyBox = new VBoxContainer
            {
                Name = $"TrainModeTargetBody_{idx}",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                Visible = !isCollapsed,
            };
            bodyBox.AddThemeConstantOverride("separation", 8);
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
        _targetSelect.Disabled = disabled;
        _shopBuilder?.SetControlsDisabled(disabled);
        foreach (Button b in _candidateButtons) b.Disabled = disabled;
    }
}

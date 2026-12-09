using System;
using System.Collections.Generic;
using System.Globalization;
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
/// Pre-entry staging UI displayed after committing to a combat or regular event room and before
/// any real-seed room/combat/event RNG executes. Uses STS2 native fonts/palette with a condensed
/// top room/action bar (monster portrait hover reveals the full behavior graph) and 100% width
/// Past Results tables below.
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
        CombatMonsterHoverHost.HideAll();
    }

    public void AfterOverlayClosed()
    {
        Visible = false;
        ProcessMode = ProcessModeEnum.Disabled;
        CombatMonsterHoverHost.HideAll();
        this.QueueFreeSafely();
    }

    private readonly AbstractRoom _room;
    private readonly RunState _runState;
    private readonly AltSeedSession _altSeeds;
    private readonly CombatGuide? _combatGuide;
    private readonly EventGuide? _eventGuide;
    private readonly Action _onEnterReal;
    private readonly Func<string, bool, System.Threading.Tasks.Task> _onRunAltSeed;
    private readonly StateSnapshot _currentStateSnapshot;
    private readonly string? _encounterId;
    private readonly LastCardChoiceContext? _lastCardChoice;

    private NMatchScopeBar _scopeBar = null!;
    private StateMatchScope _activeScope = StateMatchScope.CurrentSession;
    private Label _emptyHintLabel = null!;
    private NComparisonSummaryTable _comparisonTable = null!;
    private NOutcomeRangeStrip _rangeStrip = null!;
    private NTrialHistoryTable _historyTable = null!;
    private Button _practiceBtn = null!;
    private Button? _lastChoiceBtn;
    private Button _enterRealBtn = null!;
    private bool _busy;

    public NStagingScreen(
        AbstractRoom room,
        RunState runState,
        AltSeedSession altSeeds,
        CombatGuide? combatGuide,
        EventGuide? eventGuide,
        Action onEnterReal,
        Func<string, bool, System.Threading.Tasks.Task> onRunAltSeed)
    {
        _room = room;
        _runState = runState;
        _altSeeds = altSeeds;
        _combatGuide = combatGuide;
        _eventGuide = eventGuide;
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

        BuildLayout();
        RefreshSummary();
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

        if (_eventGuide != null)
            BuildCompactEventCard(rootVbox, _eventGuide);

        BuildFullWidthResultsCard(rootVbox);
        BuildFooterRow(rootVbox);
    }

    private void BuildCondensedTopBar(VBoxContainer rootVbox)
    {
        var topCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        TrainModeStyle.StyleFramePanel(topCard, TrainModeStyle.FrameBorder, radius: 10, padH: 18, padV: 14);
        rootVbox.AddChild(topCard);

        var topHbox = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        topHbox.AddThemeConstantOverride("separation", 16);
        topCard.AddChild(topHbox);

        CombatGuide? activeCombat = _combatGuide ?? _eventGuide?.LinkedCombatGuide;
        List<MonsterModel> previewModels = activeCombat?.Monsters
            .Where(m => m.CanonicalMonster != null)
            .Select(m => m.CanonicalMonster!)
            .ToList() ?? new List<MonsterModel>();

        if (previewModels.Count > 0)
        {
            const float heroW = 112f;
            const float heroH = 74f;
            Panel heroFrame = MonsterPortraitHelper.CreatePortraitFrame(
                "TrainModeStagingHeroPortrait",
                width: heroW,
                height: heroH,
                bgColor: TrainModeStyle.CardBg,
                borderColor: TrainModeStyle.FrameBorder,
                radius: 8,
                mouseFilter: MouseFilterEnum.Stop);
            heroFrame.TooltipText = "Hover to view monster move behavior graph";
            topHbox.AddChild(heroFrame);
            MonsterPortraitHelper.PopulateWhenInTree(
                heroFrame,
                previewModels,
                frameW: heroW,
                frameH: heroH,
                dimmed: false,
                maxShown: 3,
                pad: 4f,
                maxScale: 1.05f);
            CombatMonsterHoverHost.AttachPortraitHover(
                heroFrame,
                () => activeCombat?.Monsters ?? Array.Empty<MonsterGuide>(),
                this,
                _runState);
        }

        // Middle condensed room info & odds strip
        var infoCol = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        infoCol.AddThemeConstantOverride("separation", 6);
        topHbox.AddChild(infoCol);

        var headerRow = new HBoxContainer
        {
            Name = "TrainModeStagingHeader",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        headerRow.AddThemeConstantOverride("separation", 10);
        infoCol.AddChild(headerRow);

        headerRow.AddChild(TrainModeStyle.MakeBadgePill(
            $"FLOOR {_runState.TotalFloor.ToString(CultureInfo.InvariantCulture)}",
            bg: new Color("162632"),
            border: TrainModeStyle.Gold,
            fg: TrainModeStyle.Gold,
            fontSize: TrainModeStyle.SizeCaption));

        var titleLbl = new Label
        {
            Text = GetRoomTitle(_room),
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        TrainModeStyle.ApplyLabelStyle(titleLbl, TrainModeStyle.SizePageTitle, TrainModeStyle.Cream, bold: true, titleFont: true);
        headerRow.AddChild(titleLbl);

        if (_combatGuide != null)
        {
            Color poolBorder = _room.RoomType switch
            {
                RoomType.Boss => TrainModeStyle.LossRed,
                RoomType.Elite => TrainModeStyle.WarnAmber,
                _ => TrainModeStyle.FrameBorder,
            };
            Color poolFg = _room.RoomType switch
            {
                RoomType.Boss => TrainModeStyle.LossCoral,
                RoomType.Elite => TrainModeStyle.WarnAmber,
                _ => TrainModeStyle.HealAqua,
            };
            headerRow.AddChild(TrainModeStyle.MakeBadgePill(
                _combatGuide.RoomTypeLabel,
                bg: TrainModeStyle.CardBg,
                border: poolBorder,
                fg: poolFg,
                fontSize: TrainModeStyle.SizeCaption));

            for (int i = 0; i < _combatGuide.Monsters.Count; i++)
            {
                MonsterGuide mg = _combatGuide.Monsters[i];
                string hpText = mg.MinHp == mg.MaxHp
                    ? $"{mg.MinHp} HP"
                    : $"{mg.MinHp}–{mg.MaxHp} HP";
                string chipText = _combatGuide.Monsters.Count > 1 ? $"{mg.Name}: {hpText}" : hpText;
                PanelContainer chip = TrainModeStyle.MakeBadgePill(
                    chipText,
                    bg: new Color("261318"),
                    border: TrainModeStyle.LossRed,
                    fg: new Color("FFAEB7"),
                    fontSize: TrainModeStyle.SizeCaption);
                chip.Name = $"TrainModeMonsterChip_{i}";
                chip.MouseFilter = MouseFilterEnum.Stop;
                chip.TooltipText = $"Hover to view {mg.Name} move behavior graph";
                MonsterGuide capturedMg = mg;
                chip.Connect(Control.SignalName.MouseEntered, Callable.From(() =>
                    CombatMonsterHoverHost.ShowOnOverlay(this, chip, capturedMg)));
                chip.Connect(Control.SignalName.MouseExited, Callable.From(() =>
                    CombatMonsterHoverHost.HideOverlayFor(chip)));
                headerRow.AddChild(chip);
            }
        }
        else if (_eventGuide != null)
        {
            headerRow.AddChild(TrainModeStyle.MakeBadgePill(
                "Event",
                bg: TrainModeStyle.CardBg,
                border: TrainModeStyle.FrameBorder,
                fg: TrainModeStyle.HealAqua,
                fontSize: TrainModeStyle.SizeCaption));
        }

        // Compact single-line odds / context row under the room title
        if (activeCombat != null)
        {
            var oddsRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            oddsRow.AddThemeConstantOverride("separation", 18);
            infoCol.AddChild(oddsRow);

            oddsRow.AddChild(MakeOddsChip("Gold", activeCombat.GoldRangeText, TrainModeStyle.Gold,
                tooltip: "Combat gold reward range."));

            string potVal = activeCombat.PotionPercent.HasValue
                ? PublicDistributionMath.FormatPercent(activeCombat.PotionPercent.Value)
                : "N/A";
            oddsRow.AddChild(MakeOddsChip("Potion", potVal, TrainModeStyle.PotionBlue,
                tooltip: $"Potion drop chance: {activeCombat.PotionChanceText}"));

            if (activeCombat.RarePercent.HasValue && activeCombat.UncommonPercent.HasValue && activeCombat.CommonPercent.HasValue)
            {
                string raritySummary =
                    $"R {PublicDistributionMath.FormatPercent(activeCombat.RarePercent.Value)} · " +
                    $"U {PublicDistributionMath.FormatPercent(activeCombat.UncommonPercent.Value)} · " +
                    $"C {PublicDistributionMath.FormatPercent(activeCombat.CommonPercent.Value)}";
                oddsRow.AddChild(MakeOddsChip("Cards", raritySummary, TrainModeStyle.LightSlate,
                    tooltip: activeCombat.CardRarityOddsText));
            }

            if (activeCombat.HasVariableComposition)
            {
                var varLbl = new Label
                {
                    Text = "Variable encounter (rolls on entry)",
                    MouseFilter = MouseFilterEnum.Ignore,
                };
                TrainModeStyle.ApplyLabelStyle(varLbl, TrainModeStyle.SizeMicro, TrainModeStyle.WarnAmber, bold: true);
                oddsRow.AddChild(varLbl);
            }
        }

        // Right-aligned universal two-button control pair: LEFT SafeTest | RIGHT RealCommit
        bool isCombat = _room is CombatRoom;
        var actionRow = new HBoxContainer
        {
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        actionRow.AddThemeConstantOverride("separation", 12);
        topHbox.AddChild(actionRow);

        _practiceBtn = new Button
        {
            Name = "TrainModeStagingPracticeBtn",
            Text = isCombat ? "Practice Fight (Alt Seed)" : "Preview Event (Alt Seed)",
            TooltipText = "Run an isolated practice attempt using a fresh randomized seed. Real run state stays untouched.",
            CustomMinimumSize = new Vector2(246f, 52f),
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.StyleActionButton(_practiceBtn, ActionButtonRole.SafeTest, TrainModeStyle.SizeActionButton, minHeight: 52f);
        _practiceBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnPracticePressed));
        actionRow.AddChild(_practiceBtn);

        _enterRealBtn = new Button
        {
            Name = "TrainModeStagingEnterRealBtn",
            Text = isCombat ? "Do the Real Fight" : "Enter Real Event",
            TooltipText = "Commit and enter the real room once on your actual run seed.",
            CustomMinimumSize = new Vector2(218f, 52f),
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.StyleActionButton(_enterRealBtn, ActionButtonRole.RealCommit, TrainModeStyle.SizeActionButton, minHeight: 52f);
        _enterRealBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnEnterRealPressed));
        actionRow.AddChild(_enterRealBtn);
    }

    private void BuildCompactEventCard(VBoxContainer rootVbox, EventGuide ev)
    {
        var evPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 120f),
        };
        TrainModeStyle.StyleCardPanel(evPanel, TrainModeStyle.CardBorder, radius: 8, padH: 16, padV: 12);
        rootVbox.AddChild(evPanel);

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkBegin,
            CustomMinimumSize = new Vector2(0f, 120f),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        evPanel.AddChild(scroll);

        var vb = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        vb.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(vb);

        if (!string.IsNullOrEmpty(ev.IsAllowedNote))
        {
            vb.AddChild(TrainModeStyle.MakeBadgePill(
                $"Condition: {ev.IsAllowedNote}",
                TrainModeStyle.HeaderBg,
                TrainModeStyle.FrameBorder,
                TrainModeStyle.Gold,
                TrainModeStyle.SizeMicro));
        }

        if (!string.IsNullOrEmpty(ev.Description))
        {
            var desc = new Label
            {
                Text = ev.Description,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            TrainModeStyle.ApplyLabelStyle(desc, TrainModeStyle.SizeBody, TrainModeStyle.LightSlate);
            vb.AddChild(desc);
        }

        if (ev.OptionSummaries.Count > 0)
        {
            var optsRow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            optsRow.AddThemeConstantOverride("h_separation", 8);
            optsRow.AddThemeConstantOverride("v_separation", 6);
            vb.AddChild(optsRow);

            foreach (string opt in ev.OptionSummaries)
            {
                optsRow.AddChild(TrainModeStyle.MakeBadgePill(
                    "• " + opt,
                    TrainModeStyle.RowEvenBg,
                    TrainModeStyle.CardBorder,
                    TrainModeStyle.Cream,
                    TrainModeStyle.SizeCaption,
                    bold: false));
            }
        }
        else
        {
            var dyn = new Label
            {
                Text = "Procedural options — use Preview Event (Alt Seed) to inspect choices without committing.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            TrainModeStyle.ApplyLabelStyle(dyn, TrainModeStyle.SizeCaption, TrainModeStyle.MutedGray);
            vb.AddChild(dyn);
        }
    }

    private void BuildFullWidthResultsCard(VBoxContainer rootVbox)
    {
        var resultsPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        TrainModeStyle.StyleFramePanel(resultsPanel, TrainModeStyle.FrameBorder, radius: 10, padH: 18, padV: 14);
        rootVbox.AddChild(resultsPanel);

        var resultsBox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        resultsBox.AddThemeConstantOverride("separation", 10);
        resultsPanel.AddChild(resultsBox);

        bool isCombat = _room is CombatRoom;
        var summaryHeaderRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        summaryHeaderRow.AddThemeConstantOverride("separation", 12);
        resultsBox.AddChild(summaryHeaderRow);

        var summaryTitle = new Label
        {
            Text = isCombat ? "Past Results & Practice Trials" : "Event Preview Trials",
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(summaryTitle, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Gold, bold: true, titleFont: true);
        summaryHeaderRow.AddChild(summaryTitle);

        if (_lastCardChoice != null && isCombat)
        {
            _lastChoiceBtn = new Button
            {
                Name = "TrainModeStagingLastChoiceBtn",
                Text = $"What If Last Card? (F{_lastCardChoice.Floor.ToString(CultureInfo.InvariantCulture)})",
                TooltipText = _lastCardChoice.SummaryTooltip,
                CustomMinimumSize = new Vector2(215f, 38f),
                FocusMode = FocusModeEnum.None,
            };
            TrainModeStyle.StyleActionButton(_lastChoiceBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 38f, radius: 6, padH: 12, padV: 4);
            _lastChoiceBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnLastCardChoicePressed));
            summaryHeaderRow.AddChild(_lastChoiceBtn);
        }

        _scopeBar = new NMatchScopeBar(compact: false);
        _scopeBar.ScopeChanged += scope =>
        {
            _activeScope = scope;
            RefreshSummary();
        };
        summaryHeaderRow.AddChild(_scopeBar);

        _emptyHintLabel = new Label
        {
            Text = isCombat
                ? "No practice runs yet. Click Practice Fight (Alt Seed) above to test this encounter, or hover the monster portrait to inspect its full behavior state graph."
                : "No preview runs yet. Click Preview Event (Alt Seed) above to try this event without risking your real run.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(_emptyHintLabel, TrainModeStyle.SizeBody, TrainModeStyle.MutedGray);
        resultsBox.AddChild(_emptyHintLabel);

        _comparisonTable = new NComparisonSummaryTable();
        resultsBox.AddChild(_comparisonTable);

        _rangeStrip = new NOutcomeRangeStrip();
        resultsBox.AddChild(_rangeStrip);

        _historyTable = new NTrialHistoryTable(
            showCandidateColumn: false,
            onToggleCancelled: OnToggleTrialCancelled);
        resultsBox.AddChild(_historyTable);
    }

    private void BuildFooterRow(VBoxContainer rootVbox)
    {
        var footer = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        footer.AddThemeConstantOverride("separation", 12);
        rootVbox.AddChild(footer);

        var noteLbl = new Label
        {
            Text = "Hover enemy portrait for move behavior graph · Practice uses fresh alt seeds; real run RNG and save stay untouched.",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(noteLbl, TrainModeStyle.SizeMicro, TrainModeStyle.MutedGray);
        footer.AddChild(noteLbl);
    }

    private void OnToggleTrialCancelled(SandboxRunSummary summary, bool isCancelled)
    {
        _altSeeds.SetTrialCancelled(summary, isCancelled);
        RunStateRecorder.SetTrialCancelled(summary.TrialId, isCancelled);
        RefreshSummary();
    }

    internal void RefreshSummary()
    {
        IReadOnlyList<SandboxRunSummary> sessionHistory = _altSeeds.History;
        var exactMatches = new List<SandboxRunSummary>();
        if (!string.IsNullOrEmpty(_encounterId))
        {
            foreach (MatchedTrial m in RunStateRecorder.Store.QueryMatchingTrials(_currentStateSnapshot, _encounterId, StateMatchScope.ExactState))
                exactMatches.Add(StateTrialStore.ToSandboxRunSummary(m));
        }

        List<SandboxRunSummary> exactMerged = TrialTableLogic.MergeWithMatches(sessionHistory, exactMatches);
        _scopeBar.UpdateCounts(sessionHistory.Count, exactMerged.Count);

        IReadOnlyList<SandboxRunSummary> displayed = _activeScope == StateMatchScope.ExactState
            ? exactMerged
            : sessionHistory;

        SandboxRunSummary? latestTrial = _altSeeds.LastSummary;
        bool hasMultiCandidates = displayed.Select(s => s.CandidateLabel).Distinct(StringComparer.Ordinal).Count() > 1;
        _comparisonTable.UpdateGroups(hasMultiCandidates ? displayed : Array.Empty<SandboxRunSummary>(), highlightedTrial: latestTrial);
        _historyTable.SetShowCandidateColumn(hasMultiCandidates);
        _historyTable.SetShowSourceColumn(_activeScope != StateMatchScope.CurrentSession);
        _emptyHintLabel.Visible = displayed.Count == 0;
        _rangeStrip.UpdateHistory(displayed, AltSeedSession.ComputeOutcomeRangeStats(displayed), highlightedTrial: latestTrial);
        _historyTable.SetHistory(displayed, highlightedTrial: latestTrial);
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
        await RunPracticeAsync();
    }

    private async System.Threading.Tasks.Task RunPracticeAsync()
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            string seed = _altSeeds.NextFreshSeed();
            await _onRunAltSeed(seed, false);
            if (!GodotObject.IsInstanceValid(this))
                return;
            RefreshSummary();
        }
        catch (Exception ex)
        {
            Log.Error($"[TrainingMode] Staging practice run failed: {ex}");
        }
        finally
        {
            if (GodotObject.IsInstanceValid(this))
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
        if (GodotObject.IsInstanceValid(_practiceBtn))
            _practiceBtn.Disabled = busy;
        if (_lastChoiceBtn != null && GodotObject.IsInstanceValid(_lastChoiceBtn))
            _lastChoiceBtn.Disabled = busy;
        if (GodotObject.IsInstanceValid(_enterRealBtn))
            _enterRealBtn.Disabled = busy;
    }

    private static Control MakeOddsChip(string key, string value, Color valueColor, string? tooltip = null)
    {
        var row = new HBoxContainer
        {
            MouseFilter = tooltip != null ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            TooltipText = tooltip ?? "",
        };
        row.AddThemeConstantOverride("separation", 5);

        var kLbl = new Label { Text = key + ":", MouseFilter = MouseFilterEnum.Ignore };
        TrainModeStyle.ApplyLabelStyle(kLbl, TrainModeStyle.SizeCaption, TrainModeStyle.MutedGray);
        row.AddChild(kLbl);

        var vLbl = new Label { Text = value, MouseFilter = MouseFilterEnum.Ignore };
        TrainModeStyle.ApplyLabelStyle(vLbl, TrainModeStyle.SizeCaption, valueColor, bold: true);
        row.AddChild(vLbl);
        return row;
    }

    private static string GetRoomTitle(AbstractRoom room) => room switch
    {
        CombatRoom cr => GuideResolver.SafeLocText(cr.Encounter.Title, cr.Encounter.Id.Entry),
        EventRoom er => GuideResolver.SafeLocText(er.CanonicalEvent.Title, er.CanonicalEvent.Id.Entry),
        _ => room.RoomType.ToString(),
    };
}

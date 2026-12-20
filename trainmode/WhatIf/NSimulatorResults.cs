using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.UI;

namespace TrainMode.WhatIf;

internal sealed partial class NSimulatorResults : PanelContainer
{
    private readonly RunState _runState;
    private readonly WhatIfDecisionSession _session;
    private readonly NWhatIfPanel _panel;
    private readonly Dictionary<string, (TrialSortColumn Col, bool Desc)> _perTargetSorts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedTargets = new(StringComparer.Ordinal);

    private NMatchScopeBar _scopeBar = null!;
    private Label _emptyHintLabel = null!;
    private ScrollContainer _targetSectionsScroll = null!;
    private VBoxContainer _targetSectionsBox = null!;

    internal NSimulatorResults(NWhatIfPanel panel, RunState runState, WhatIfDecisionSession session)
    {
        _panel = panel;
        _runState = runState;
        _session = session;
        SizeFlagsVertical = SizeFlags.ShrinkBegin;
        TrainModeStyle.StyleCardPanel(this, TrainModeStyle.CardBorder, radius: 8, padH: 16, padV: 12);
        var resultsVbox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        resultsVbox.AddThemeConstantOverride("separation", 10);
        AddChild(resultsVbox);

        var resultsHeader = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        resultsHeader.AddThemeConstantOverride("separation", 12);
        resultsVbox.AddChild(resultsHeader);

        var resultsTitle = new Label
        {
            Text = "Results by opponent",
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(resultsTitle, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Gold, bold: true, titleFont: true);
        resultsHeader.AddChild(resultsTitle);

        _scopeBar = new NMatchScopeBar(compact: true);
        _scopeBar.ScopeChanged += _ => _panel.RefreshScorecard();
        resultsHeader.AddChild(_scopeBar);

        _emptyHintLabel = new Label
        {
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
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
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

    internal void ShowLatest(SandboxRunSummary summary) =>
        _collapsedTargets.Remove(TrialTableLogic.GetTargetKey(summary));

    internal void Refresh(List<SandboxRunSummary> sessionHistory)
    {
        foreach (Node ch in _targetSectionsBox.GetChildren())
        {
            _targetSectionsBox.RemoveChild(ch);
            ch.QueueFree();
        }

        var matches = new List<SandboxRunSummary>();
        // Query the states the engine actually produced for each choice. Guessing
        // them from the original deck loses relic effects, healing and purchases.
        IEnumerable<ComparisonKey> keys = _session.Historical == null
            ? sessionHistory.Select(TrialComparison.Key).Distinct() : Array.Empty<ComparisonKey>();
        foreach (ComparisonKey key in keys)
        {
            if (!RunStateRecorder.Store.TryGetState(key.StateId, out StateSnapshot? state) || state == null)
                continue;
            foreach (MatchedTrial m in RunStateRecorder.Store.QueryMatchingTrials(
                         state with { Gold = key.Gold }, key.EncounterId, StateMatchScope.ExactState,
                         testPotionKey: key.TestPotionKey))
                matches.Add(StateTrialStore.ToSandboxRunSummary(m));
        }
        List<SandboxRunSummary> merged = TrialTableLogic.MergeWithMatches(sessionHistory, matches);
        _scopeBar.UpdateCounts(sessionHistory.Count, merged.Count);
        _scopeBar.Visible = _session.Historical == null && merged.Count > 0;
        IReadOnlyList<SandboxRunSummary> displayed =
            _scopeBar.ActiveScope == StateMatchScope.ExactState ? merged : sessionHistory;

        bool hasDisplayed = displayed.Count > 0;
        _emptyHintLabel.Text = _session.AltSeeds.History.Count == 0
            ? "Practice leaves the live run unchanged. Only completed fights on fresh seeds count toward averages."
            : "No attempts match this starting HP, deck and potion belt.";
        _emptyHintLabel.Visible = !hasDisplayed;
        _targetSectionsScroll.Visible = hasDisplayed;
        if (!hasDisplayed)
            return;

        bool showSourceCol = _scopeBar.ActiveScope != StateMatchScope.CurrentSession || displayed.Any(s => s.IsReplay);
        SandboxRunSummary? latestTrial = sessionHistory.LastOrDefault();
        List<(string TargetKey, string TargetName, List<SandboxRunSummary> Trials)> groups =
            TrialTableLogic.GroupByTarget(displayed);
        // Keep the latest opponent first, even if older history was appended.
        if (latestTrial != null)
            groups = groups.OrderByDescending(g => g.TargetKey == TrialTableLogic.GetTargetKey(latestTrial)).ToList();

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
                FocusMode = FocusModeEnum.All,
                CustomMinimumSize = new Vector2(32f, 32f),
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                TooltipText = isCollapsed ? $"Expand {targetName} results" : $"Collapse {targetName} results",
            };
            TrainModeStyle.StyleActionButton(toggleBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeTableCell, minHeight: 32f, radius: 5, padH: 4, padV: 2);
            headerRow.AddChild(toggleBtn);

            ParsedEncounterKey parsedKey = SpecialFightLogic.ParseEncounterKey(targetKey);
            var targetEncs = new List<EncounterModel>(parsedKey.EncounterIds.Count);
            foreach (string encId in parsedKey.EncounterIds)
            {
                EncounterModel? found = PublicPoolReader.FindEncounterById(_runState.Act, encId);
                if (found != null)
                    targetEncs.Add(found);
            }
            List<MonsterModel> miniMonsters = TargetCatalog.Representatives(targetEncs);
            if (miniMonsters.Count > 0 && targetEncs.Count == parsedKey.EncounterIds.Count)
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
                MonsterPortraitHelper.PopulateWhenInTree(
                    miniFrame, miniMonsters, miniW, miniH, maxShown: targetEncs.Count > 1 ? 3 : 2, pad: 2f, maxScale: 0.85f);
                List<EncounterModel> capturedEncs = targetEncs;
                decimal capturedMult = parsedKey.HpMultiplier;
                CombatMonsterHoverHost.AttachPortraitHover(
                    miniFrame,
                    () => GuideResolver.BuildMultiCombatGuide(capturedEncs, _runState, capturedMult).Monsters,
                    _panel,
                    _runState);
            }

            var titleLbl = new Label
            {
                Name = "TrainModeTargetSectionTitle",
                Text = targetName,
                TooltipText = targetName,
                ClipText = true,
                VerticalAlignment = VerticalAlignment.Center,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            };
            TrainModeStyle.ApplyLabelStyle(titleLbl, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Gold, bold: true, titleFont: true);
            headerRow.AddChild(titleLbl);

            int choices = groupTrials.Select(TrialComparison.Key).Distinct().Count();
            string collapsedBriefText = choices > 1 ? $"{choices} groups" :
                groupStats.Trials > 0 ? $"{groupStats.Wins}/{groupStats.Trials} wins" : "No completed trials";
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
                Text = $"{groupTrials.Count} logged",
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
        if (_session.Historical == null) RunStateRecorder.SetTrialCancelled(summary.TrialId, isCancelled);
        _panel.RefreshScorecard();
    }

}

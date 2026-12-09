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
/// any real-seed room/combat/event RNG executes. Features a large monster visual, wiki-style
/// action pattern breakdown, single-row two-button practice/real controls, miniature enemy
/// summary badge, and aligned trial history.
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
            Color = new Color(0.05f, 0.07f, 0.11f, 0.96f),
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
        outerMargin.AddThemeConstantOverride("margin_left", 36);
        outerMargin.AddThemeConstantOverride("margin_right", 36);
        outerMargin.AddThemeConstantOverride("margin_top", 80);
        outerMargin.AddThemeConstantOverride("margin_bottom", 18);
        AddChild(outerMargin);

        var rootVbox = new VBoxContainer();
        rootVbox.AddThemeConstantOverride("separation", 12);
        outerMargin.AddChild(rootVbox);

        // Clean single-line header: Floor badge + Enemy/Event title (shown ONCE) + pool/HP pills
        BuildHeaderRow(rootVbox);

        // Two-column body: Visual Enemy/Event Wiki Card | Action Row & Trial Results
        var hSplit = new HBoxContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        hSplit.AddThemeConstantOverride("separation", 20);
        rootVbox.AddChild(hSplit);

        // Left: Visual Enemy / Event Wiki Card
        var leftPanel = CreateCardPanel(0.49f);
        hSplit.AddChild(leftPanel);
        BuildLeftGuideColumn(leftPanel);

        // Right: 2-button action row + mini-portrait summary header + aligned trial history
        var rightPanel = CreateCardPanel(0.51f);
        hSplit.AddChild(rightPanel);
        BuildRightPracticeColumn(rightPanel);

        // Quiet single-line footer
        BuildFooterRow(rootVbox);
    }

    private void BuildHeaderRow(VBoxContainer rootVbox)
    {
        var headerRow = new HBoxContainer
        {
            Name = "TrainModeStagingHeader",
            MouseFilter = MouseFilterEnum.Ignore,
        };
        headerRow.AddThemeConstantOverride("separation", 10);
        rootVbox.AddChild(headerRow);

        headerRow.AddChild(MakeBadgePill(
            $"FLOOR {_runState.TotalFloor.ToString(CultureInfo.InvariantCulture)}",
            bg: new Color("1D2434"),
            border: new Color("4A5B7A"),
            fg: TrainModeStyle.Gold,
            fontSize: 13));

        var titleLbl = new Label
        {
            Text = GetRoomTitle(_room),
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(titleLbl, 24, TrainModeStyle.Cream);
        headerRow.AddChild(titleLbl);

        if (_combatGuide != null)
        {
            Color poolBorder = _room.RoomType switch
            {
                RoomType.Boss => TrainModeStyle.LossRed,
                RoomType.Elite => TrainModeStyle.WarnAmber,
                _ => new Color("4D6A8A"),
            };
            Color poolFg = _room.RoomType switch
            {
                RoomType.Boss => TrainModeStyle.LossCoral,
                RoomType.Elite => TrainModeStyle.WarnAmber,
                _ => new Color("9EC2E8"),
            };
            headerRow.AddChild(MakeBadgePill(
                _combatGuide.RoomTypeLabel,
                bg: new Color("111927"),
                border: poolBorder,
                fg: poolFg,
                fontSize: 12));

            if (_combatGuide.Monsters.Count == 1)
            {
                MonsterGuide solo = _combatGuide.Monsters[0];
                string hpText = solo.MinHp == solo.MaxHp
                    ? $"{solo.MinHp} HP"
                    : $"{solo.MinHp}–{solo.MaxHp} HP";
                headerRow.AddChild(MakeBadgePill(
                    hpText,
                    bg: new Color("25141A"),
                    border: new Color("8F3B49"),
                    fg: new Color("FF9AA8"),
                    fontSize: 12));
            }
        }
        else if (_eventGuide != null)
        {
            headerRow.AddChild(MakeBadgePill(
                "Event",
                bg: new Color("162235"),
                border: new Color("4E739E"),
                fg: new Color("9EC9F5"),
                fontSize: 12));
        }
    }

    private void BuildLeftGuideColumn(PanelContainer leftPanel)
    {
        var leftScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        leftPanel.AddChild(leftScroll);

        var content = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        content.AddThemeConstantOverride("separation", 12);
        leftScroll.AddChild(content);

        if (_combatGuide != null)
        {
            BuildCombatWikiContent(content, _combatGuide, includeTitleBanner: false);
        }
        else if (_eventGuide != null)
        {
            BuildEventContent(content, _eventGuide);
        }
    }

    private void BuildCombatWikiContent(VBoxContainer parent, CombatGuide guide, bool includeTitleBanner)
    {
        if (includeTitleBanner)
        {
            var banner = new Label { Text = $"{guide.EncounterTitle} ({guide.RoomTypeLabel})" };
            TrainModeStyle.ApplyLabelStyle(banner, 16, TrainModeStyle.Gold);
            parent.AddChild(banner);
        }

        // 1. Large hero visual stage showing the live Spine monster(s)
        List<MonsterModel> previewModels = guide.Monsters
            .Where(m => m.CanonicalMonster != null)
            .Select(m => m.CanonicalMonster!)
            .ToList();
        if (previewModels.Count > 0)
        {
            float heroHeight = previewModels.Count == 1 ? 225f : 185f;
            Panel heroFrame = MonsterPortraitHelper.CreatePortraitFrame(
                "TrainModeStagingHeroPortrait",
                width: 0f,
                height: heroHeight,
                bgColor: new Color(0.04f, 0.06f, 0.11f, 0.96f),
                borderColor: new Color(0.24f, 0.33f, 0.48f, 0.78f),
                radius: 8);
            heroFrame.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            parent.AddChild(heroFrame);
            MonsterPortraitHelper.PopulateWhenInTree(
                heroFrame,
                previewModels,
                frameW: 720f,
                frameH: heroHeight,
                dimmed: false,
                maxShown: 4,
                pad: 12f,
                maxScale: 1.55f);
        }

        if (guide.HasVariableComposition)
        {
            var varNote = new Label
            {
                Text = "Variable encounter — exact enemies roll on entry.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            TrainModeStyle.ApplyLabelStyle(varNote, 12, TrainModeStyle.WarnAmber);
            parent.AddChild(varNote);
        }

        // 2. Per-monster wiki-style action pattern & move table
        bool singleMonster = guide.Monsters.Count == 1;
        foreach (MonsterGuide mg in guide.Monsters)
        {
            BuildMonsterWikiSection(parent, mg, showMonsterHeader: !singleMonster || !string.Equals(mg.Name, guide.EncounterTitle, StringComparison.OrdinalIgnoreCase));
        }

        // 3. Compact aligned rewards & odds strip at bottom of left card
        BuildRewardsOddsStrip(parent, guide);
    }

    private static void BuildMonsterWikiSection(VBoxContainer parent, MonsterGuide mg, bool showMonsterHeader)
    {
        var section = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        section.AddThemeConstantOverride("separation", 7);
        parent.AddChild(section);

        // Monster header (only when multi-monster or name differs from encounter title)
        if (showMonsterHeader)
        {
            var hdr = new HBoxContainer();
            hdr.AddThemeConstantOverride("separation", 8);
            section.AddChild(hdr);

            var nameLbl = new Label { Text = mg.Name };
            TrainModeStyle.ApplyLabelStyle(nameLbl, 15, TrainModeStyle.Cream);
            hdr.AddChild(nameLbl);

            string hpText = mg.MinHp == mg.MaxHp ? $"{mg.MinHp} HP" : $"{mg.MinHp}–{mg.MaxHp} HP";
            hdr.AddChild(MakeBadgePill(hpText, new Color("25141A"), new Color("8F3B49"), new Color("FF9AA8"), 11));
        }

        // Starting powers strip (if any)
        if (mg.StartingPowers.Count > 0)
        {
            var powerWrap = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            powerWrap.AddThemeConstantOverride("h_separation", 6);
            powerWrap.AddThemeConstantOverride("v_separation", 4);
            section.AddChild(powerWrap);

            foreach (string rawPower in mg.StartingPowers)
            {
                string clean = MonsterPatternLogic.CleanEffectText(rawPower);
                powerWrap.AddChild(MakeBadgePill(
                    $"Passive: {clean}",
                    bg: new Color("15262E"),
                    border: new Color("3F7B8F"),
                    fg: new Color("9FE3F7"),
                    fontSize: 12));
            }
        }

        // Visual action pattern flow strip (Turn 1 -> Loop / Branches)
        BuildPatternFlowStrip(section, mg);

        // Wiki-style move table
        if (mg.Moves.Count > 0)
            BuildMoveTable(section, mg);

        // Random or conditional branch tables (decimal-aligned!)
        if (mg.StructuredBranches is { Count: > 0 })
            BuildBranchVisuals(section, mg.StructuredBranches);
    }

    private static void BuildPatternFlowStrip(VBoxContainer parent, MonsterGuide mg)
    {
        if (mg.Moves.Count == 0)
            return;

        var moveById = new Dictionary<string, MonsterMoveGuide>(StringComparer.Ordinal);
        foreach (MonsterMoveGuide mv in mg.Moves)
            moveById[mv.StateId] = mv;

        MonsterPatternChain chain = MonsterPatternLogic.AnalyzePatternChain(
            mg.InitialStateId,
            mg.Moves.Select(m => (m.StateId, m.NextStateId)).ToList());

        if (chain.PrefixStateIds.Count == 0 && chain.LoopStateIds.Count == 0 && string.IsNullOrEmpty(chain.TerminalBranchId))
            return;

        var stripPanel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        stripPanel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            new Color("0A101B"), new Color("24324A"), borderWidth: 1, radius: 6, padH: 10, padV: 7));
        parent.AddChild(stripPanel);

        var flow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        flow.AddThemeConstantOverride("h_separation", 6);
        flow.AddThemeConstantOverride("v_separation", 6);
        stripPanel.AddChild(flow);

        int turnNum = 1;
        bool addedAny = false;
        void AppendArrow()
        {
            if (!addedAny) return;
            var arr = new Label
            {
                Text = "→",
                VerticalAlignment = VerticalAlignment.Center,
            };
            TrainModeStyle.ApplyLabelStyle(arr, 13, TrainModeStyle.MutedGray);
            flow.AddChild(arr);
        }

        foreach (string sid in chain.PrefixStateIds)
        {
            AppendArrow();
            addedAny = true;
            if (moveById.TryGetValue(sid, out MonsterMoveGuide? mv))
            {
                string stepName = string.IsNullOrEmpty(mv.DisplayName) ? MonsterPatternLogic.HumanizeStateName(sid) : mv.DisplayName;
                string badge = FormatShortIntentTag(mv);
                flow.AddChild(MakeIntentStepPill($"T{turnNum}: {stepName}", badge, mv.PrimaryIntent));
            }
            else
            {
                flow.AddChild(MakeBadgePill($"T{turnNum}: {MonsterPatternLogic.HumanizeStateName(sid)}",
                    new Color("1B2232"), new Color("3D4D69"), TrainModeStyle.Cream, 12));
            }
            turnNum++;
        }

        if (chain.LoopStateIds.Count > 0)
        {
            AppendArrow();
            addedAny = true;

            var loopBox = new PanelContainer();
            loopBox.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
                new Color("111A2B"), new Color("3A5378"), borderWidth: 1, radius: 5, padH: 7, padV: 3));
            flow.AddChild(loopBox);

            var loopRow = new HBoxContainer();
            loopRow.AddThemeConstantOverride("separation", 5);
            loopBox.AddChild(loopRow);

            var loopLbl = new Label { Text = "↻ Loop:", VerticalAlignment = VerticalAlignment.Center };
            TrainModeStyle.ApplyLabelStyle(loopLbl, 12, TrainModeStyle.Gold);
            loopRow.AddChild(loopLbl);

            for (int i = 0; i < chain.LoopStateIds.Count; i++)
            {
                if (i > 0)
                {
                    var sep = new Label { Text = "→", VerticalAlignment = VerticalAlignment.Center };
                    TrainModeStyle.ApplyLabelStyle(sep, 12, TrainModeStyle.MutedGray);
                    loopRow.AddChild(sep);
                }
                string sid = chain.LoopStateIds[i];
                if (moveById.TryGetValue(sid, out MonsterMoveGuide? mv))
                {
                    string stepName = string.IsNullOrEmpty(mv.DisplayName) ? MonsterPatternLogic.HumanizeStateName(sid) : mv.DisplayName;
                    loopRow.AddChild(MakeIntentStepPill(stepName, FormatShortIntentTag(mv), mv.PrimaryIntent));
                }
                else
                {
                    loopRow.AddChild(MakeBadgePill(MonsterPatternLogic.HumanizeStateName(sid),
                        new Color("1B2232"), new Color("3D4D69"), TrainModeStyle.Cream, 12));
                }
            }
        }
        else if (!string.IsNullOrEmpty(chain.TerminalBranchId))
        {
            AppendArrow();
            addedAny = true;
            MonsterBranchGuide? branch = mg.StructuredBranches?.FirstOrDefault(b =>
                string.Equals(b.BranchId, chain.TerminalBranchId, StringComparison.Ordinal));
            string branchLabel = branch != null
                ? (branch.IsRandom ? "Random Pool (below)" : $"Branch: {MonsterPatternLogic.HumanizeStateName(branch.BranchId)}")
                : MonsterPatternLogic.HumanizeStateName(chain.TerminalBranchId);
            flow.AddChild(MakeBadgePill(branchLabel, new Color("221C32"), new Color("6F5BA8"), new Color("D4C2FF"), 12));
        }
    }

    private static void BuildMoveTable(VBoxContainer parent, MonsterGuide mg)
    {
        var tablePanel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        tablePanel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.CardBg, TrainModeStyle.CardBorder, borderWidth: 1, radius: 6, padH: 6, padV: 6));
        parent.AddChild(tablePanel);

        var vbox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        vbox.AddThemeConstantOverride("separation", 3);
        tablePanel.AddChild(vbox);

        // Header row
        var hdrPanel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        hdrPanel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.HeaderBg, TrainModeStyle.CardBorder, borderWidth: 0, radius: 3, padH: 6, padV: 3));
        vbox.AddChild(hdrPanel);

        var hdrRow = new HBoxContainer();
        hdrRow.AddThemeConstantOverride("separation", 8);
        hdrPanel.AddChild(hdrRow);
        hdrRow.AddChild(TrainModeStyle.MakeCellLabel("Move", 122f, false, HorizontalAlignment.Left, TrainModeStyle.MutedGray, 12));
        hdrRow.AddChild(TrainModeStyle.MakeCellLabel("Intent", 112f, false, HorizontalAlignment.Left, TrainModeStyle.MutedGray, 12));
        hdrRow.AddChild(TrainModeStyle.MakeCellLabel("Effect", 120f, true, HorizontalAlignment.Left, TrainModeStyle.MutedGray, 12));
        hdrRow.AddChild(TrainModeStyle.MakeCellLabel("Next", 92f, false, HorizontalAlignment.Left, TrainModeStyle.MutedGray, 12));

        // Put initial state first if present
        List<MonsterMoveGuide> ordered = mg.Moves
            .OrderByDescending(m => string.Equals(m.StateId, mg.InitialStateId, StringComparison.Ordinal))
            .ToList();

        for (int i = 0; i < ordered.Count; i++)
        {
            MonsterMoveGuide mv = ordered[i];
            bool isStart = string.Equals(mv.StateId, mg.InitialStateId, StringComparison.Ordinal);

            var rowPanel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            rowPanel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
                (i & 1) == 1 ? TrainModeStyle.RowOddBg : TrainModeStyle.RowEvenBg,
                Colors.Transparent, borderWidth: 0, radius: 3, padH: 6, padV: 3));
            vbox.AddChild(rowPanel);

            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);
            rowPanel.AddChild(row);

            string moveTitle = string.IsNullOrEmpty(mv.DisplayName)
                ? MonsterPatternLogic.HumanizeStateName(mv.StateId)
                : mv.DisplayName;
            if (isStart)
                moveTitle = "T1 · " + moveTitle;
            row.AddChild(TrainModeStyle.MakeCellLabel(
                moveTitle, 122f, false, HorizontalAlignment.Left,
                isStart ? TrainModeStyle.Gold : TrainModeStyle.Cream, 13));

            var intentSlot = new HBoxContainer
            {
                CustomMinimumSize = new Vector2(112f, 22f),
                SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            };
            intentSlot.AddChild(MakeIntentBadge(mv));
            row.AddChild(intentSlot);

            string effect = MonsterPatternLogic.CleanEffectText(mv.ExtractedDetails);
            row.AddChild(TrainModeStyle.MakeCellLabel(
                string.IsNullOrEmpty(effect) ? "—" : effect,
                120f, true, HorizontalAlignment.Left,
                string.IsNullOrEmpty(effect) ? TrainModeStyle.MutedGray : TrainModeStyle.LightSlate, 12));

            string nextDisplay = string.IsNullOrEmpty(mv.NextStateId)
                ? "—"
                : MonsterPatternLogic.HumanizeStateName(mv.NextStateId) + (mv.MustPerformOnce ? " (1×)" : "");
            row.AddChild(TrainModeStyle.MakeCellLabel(
                nextDisplay, 92f, false, HorizontalAlignment.Left, TrainModeStyle.MutedGray, 12));
        }
    }

    private static void BuildBranchVisuals(VBoxContainer parent, IReadOnlyList<MonsterBranchGuide> branches)
    {
        foreach (MonsterBranchGuide br in branches)
        {
            var box = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            box.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
                new Color("0D1320"), new Color("2B3A54"), borderWidth: 1, radius: 5, padH: 8, padV: 6));
            parent.AddChild(box);

            var vb = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            vb.AddThemeConstantOverride("separation", 3);
            box.AddChild(vb);

            if (br.IsRandom)
            {
                var hdr = new Label { Text = $"Random Move Odds ({MonsterPatternLogic.HumanizeStateName(br.BranchId)})" };
                TrainModeStyle.ApplyLabelStyle(hdr, 12, new Color("B6A4F7"));
                vb.AddChild(hdr);

                foreach (MonsterRandomOption opt in br.RandomOptions)
                {
                    var row = new HBoxContainer();
                    row.AddThemeConstantOverride("separation", 8);
                    vb.AddChild(row);

                    string pctText = PublicDistributionMath.FormatPercent(opt.Probability);
                    row.AddChild(TrainModeStyle.MakeDecimalAlignedCell(pctText, 28f, 24f, TrainModeStyle.Gold, 12, 20f));
                    row.AddChild(TrainModeStyle.MakeCellLabel(opt.DisplayName, 120f, true, HorizontalAlignment.Left, TrainModeStyle.Cream, 12));
                    row.AddChild(TrainModeStyle.MakeCellLabel(opt.RuleText, 100f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 11));
                }
            }
            else
            {
                string targets = string.Join(" / ", br.ConditionalTargets);
                string condText = string.IsNullOrEmpty(br.ConditionHint)
                    ? $"Condition ({MonsterPatternLogic.HumanizeStateName(br.BranchId)}) → {targets}"
                    : $"Condition: {br.ConditionHint}";
                var lbl = new Label
                {
                    Text = condText,
                    AutowrapMode = TextServer.AutowrapMode.WordSmart,
                };
                TrainModeStyle.ApplyLabelStyle(lbl, 12, new Color("A8C8F0"));
                vb.AddChild(lbl);
            }
        }
    }

    private static void BuildRewardsOddsStrip(VBoxContainer parent, CombatGuide guide)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            new Color("0A0F19"), new Color("233047"), borderWidth: 1, radius: 6, padH: 10, padV: 7));
        parent.AddChild(panel);

        var grid = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("separation", 16);
        panel.AddChild(grid);

        // Gold
        grid.AddChild(MakeOddsChip("Gold", guide.GoldRangeText, TrainModeStyle.Gold, tooltip: "Combat gold reward range."));

        // Potion
        string potVal = guide.PotionPercent.HasValue
            ? PublicDistributionMath.FormatPercent(guide.PotionPercent.Value)
            : "N/A";
        grid.AddChild(MakeOddsChip("Potion", potVal, TrainModeStyle.PotionBlue, tooltip: $"Potion drop chance: {guide.PotionChanceText}"));

        // Card Rarity
        if (guide.RarePercent.HasValue && guide.UncommonPercent.HasValue && guide.CommonPercent.HasValue)
        {
            string raritySummary =
                $"R {PublicDistributionMath.FormatPercent(guide.RarePercent.Value)} · " +
                $"U {PublicDistributionMath.FormatPercent(guide.UncommonPercent.Value)} · " +
                $"C {PublicDistributionMath.FormatPercent(guide.CommonPercent.Value)}";
            grid.AddChild(MakeOddsChip("Cards", raritySummary, TrainModeStyle.LightSlate, tooltip: guide.CardRarityOddsText, expand: true));
        }
        else
        {
            grid.AddChild(MakeOddsChip("Cards", guide.CardRarityOddsText, TrainModeStyle.MutedGray, expand: true));
        }
    }

    private void BuildEventContent(VBoxContainer parent, EventGuide ev)
    {
        if (!string.IsNullOrEmpty(ev.IsAllowedNote))
            parent.AddChild(MakeBadgePill($"Condition: {ev.IsAllowedNote}", new Color("1D2434"), new Color("4A5B7A"), TrainModeStyle.Gold, 12));

        if (!string.IsNullOrEmpty(ev.Description))
        {
            var desc = new Label
            {
                Text = ev.Description,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            TrainModeStyle.ApplyLabelStyle(desc, 14, TrainModeStyle.LightSlate);
            parent.AddChild(desc);
        }

        var optPanel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        optPanel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.CardBg, TrainModeStyle.CardBorder, borderWidth: 1, radius: 6, padH: 10, padV: 8));
        parent.AddChild(optPanel);

        var optBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        optBox.AddThemeConstantOverride("separation", 5);
        optPanel.AddChild(optBox);

        var optTitle = new Label { Text = "Options" };
        TrainModeStyle.ApplyLabelStyle(optTitle, 13, TrainModeStyle.Gold);
        optBox.AddChild(optTitle);

        if (ev.OptionSummaries.Count == 0)
        {
            var dyn = new Label
            {
                Text = "Procedural options — use Practice Event to preview on a random seed.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            TrainModeStyle.ApplyLabelStyle(dyn, 13, TrainModeStyle.MutedGray);
            optBox.AddChild(dyn);
        }
        else
        {
            foreach (string opt in ev.OptionSummaries)
            {
                var lbl = new Label
                {
                    Text = "• " + opt,
                    AutowrapMode = TextServer.AutowrapMode.WordSmart,
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                };
                TrainModeStyle.ApplyLabelStyle(lbl, 13, TrainModeStyle.Cream);
                optBox.AddChild(lbl);
            }
        }

        if (ev.LinkedCombatGuide != null)
            BuildCombatWikiContent(parent, ev.LinkedCombatGuide, includeTitleBanner: true);
    }

    private void BuildRightPracticeColumn(PanelContainer rightPanel)
    {
        var rightBox = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        rightBox.AddThemeConstantOverride("separation", 10);
        rightPanel.AddChild(rightBox);

        // 1. Single-row 2-button action bar: Practice (Random Seed) | Do the Real Fight
        var actionRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actionRow.AddThemeConstantOverride("separation", 10);
        rightBox.AddChild(actionRow);

        bool isCombat = _room is CombatRoom;
        _practiceBtn = new Button
        {
            Name = "TrainModeStagingPracticeBtn",
            Text = isCombat ? "Practice Fight (Random Seed)" : "Preview Event (Random Seed)",
            TooltipText = "Run an isolated practice attempt using a fresh randomized seed. Real run state stays untouched.",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 44f),
            FocusMode = FocusModeEnum.None,
        };
        StyleActionButton(_practiceBtn,
            normalBg: new Color("152840"),
            hoverBg: new Color("1D3758"),
            pressedBg: new Color("102033"),
            border: new Color("4D8AC9"),
            text: new Color("D7EBFF"));
        _practiceBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnPracticePressed));
        actionRow.AddChild(_practiceBtn);

        _enterRealBtn = new Button
        {
            Name = "TrainModeStagingEnterRealBtn",
            Text = isCombat ? "Do the Real Fight" : "Enter Real Event",
            TooltipText = "Commit and enter the real room once on your actual run seed.",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 44f),
            FocusMode = FocusModeEnum.None,
        };
        StyleActionButton(_enterRealBtn,
            normalBg: new Color("352911"),
            hoverBg: new Color("4A3917"),
            pressedBg: new Color("281F0C"),
            border: TrainModeStyle.Gold,
            text: new Color("FFE9A6"));
        _enterRealBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnEnterRealPressed));
        actionRow.AddChild(_enterRealBtn);

        // 2. Summary section header with miniature enemy portrait + compact Session/Exact scope toggle
        var summaryRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        summaryRow.AddThemeConstantOverride("separation", 8);
        rightBox.AddChild(summaryRow);

        CombatGuide? portraitGuide = _combatGuide ?? _eventGuide?.LinkedCombatGuide;
        List<MonsterModel> miniModels = portraitGuide?.Monsters
            .Where(m => m.CanonicalMonster != null)
            .Select(m => m.CanonicalMonster!)
            .ToList() ?? new List<MonsterModel>();
        if (miniModels.Count > 0)
        {
            const float miniW = 54f;
            const float miniH = 34f;
            Panel miniFrame = MonsterPortraitHelper.CreatePortraitFrame(
                "TrainModeStagingSummaryPortrait",
                width: miniW,
                height: miniH,
                radius: 5);
            summaryRow.AddChild(miniFrame);
            MonsterPortraitHelper.PopulateWhenInTree(
                miniFrame,
                miniModels,
                frameW: miniW,
                frameH: miniH,
                dimmed: false,
                maxShown: 2,
                pad: 2f,
                maxScale: 0.9f);
        }

        var summaryTitle = new Label
        {
            Text = isCombat ? "Practice Runs" : "Preview Runs",
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(summaryTitle, 15, TrainModeStyle.Cream);
        summaryRow.AddChild(summaryTitle);

        _scopeBar = new NMatchScopeBar(compact: true);
        _scopeBar.ScopeChanged += scope =>
        {
            _activeScope = scope;
            RefreshSummary();
        };
        summaryRow.AddChild(_scopeBar);

        _emptyHintLabel = new Label
        {
            Text = "No practice runs yet. Click Practice Fight (Random Seed) to try this encounter before committing.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(_emptyHintLabel, 13, TrainModeStyle.MutedGray);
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

    private void BuildFooterRow(VBoxContainer rootVbox)
    {
        var footer = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        footer.AddThemeConstantOverride("separation", 12);
        rootVbox.AddChild(footer);

        var noteLbl = new Label
        {
            Text = "Practice runs use fresh random seeds — no real fight RNG is revealed and your save stays untouched.",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(noteLbl, 12, TrainModeStyle.MutedGray);
        footer.AddChild(noteLbl);

        if (_lastCardChoice != null && _room is CombatRoom)
        {
            _lastChoiceBtn = new Button
            {
                Name = "TrainModeStagingLastChoiceBtn",
                Text = $"What If Last Card? (F{_lastCardChoice.Floor.ToString(CultureInfo.InvariantCulture)})",
                TooltipText = _lastCardChoice.SummaryTooltip,
                CustomMinimumSize = new Vector2(165f, 26f),
                FocusMode = FocusModeEnum.None,
            };
            StyleActionButton(_lastChoiceBtn,
                normalBg: new Color("131B2A"),
                hoverBg: new Color("1C2940"),
                pressedBg: new Color("0F1522"),
                border: new Color("3D5478"),
                text: new Color("9EC9F5"),
                fontSize: 12);
            _lastChoiceBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnLastCardChoicePressed));
            footer.AddChild(_lastChoiceBtn);
        }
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

    private static (Color Bg, Color Border, Color Fg, string Icon) GetIntentStyle(MoveIntentKind kind) => kind switch
    {
        MoveIntentKind.Attack or MoveIntentKind.MultiAttack => (new Color("33151B"), new Color("C95462"), new Color("FF9AA5"), "⚔"),
        MoveIntentKind.Debuff => (new Color("261838"), new Color("936BD6"), new Color("D7BEFF"), "✦"),
        MoveIntentKind.Block => (new Color("13263D"), new Color("4B88C9"), new Color("9AD0FF"), "🛡"),
        MoveIntentKind.Buff => (new Color("132D22"), new Color("49A878"), new Color("92F0BC"), "▲"),
        MoveIntentKind.Status => (new Color("322411"), new Color("C78D3B"), new Color("FFD18A"), "☣"),
        MoveIntentKind.Summon => (new Color("142C30"), new Color("4DA6B5"), new Color("9AEBF7"), "+"),
        MoveIntentKind.Escape => (new Color("2E2314"), new Color("B58643"), new Color("F2CE8B"), "»"),
        MoveIntentKind.Sleep => (new Color("1D2230"), new Color("556480"), new Color("AEBBD1"), "z"),
        _ => (new Color("1B2232"), new Color("425270"), TrainModeStyle.LightSlate, "•"),
    };

    private static string FormatShortIntentTag(MonsterMoveGuide mv)
    {
        if (mv.IntentsSummary.StartsWith("Attack ", StringComparison.OrdinalIgnoreCase))
            return "⚔ " + mv.IntentsSummary["Attack ".Length..];
        return mv.PrimaryIntent switch
        {
            MoveIntentKind.Debuff => "✦ Debuff",
            MoveIntentKind.Block => "🛡 Block",
            MoveIntentKind.Buff => "▲ Buff",
            MoveIntentKind.Status => "☣ " + mv.IntentsSummary,
            MoveIntentKind.Summon => "+ Summon",
            MoveIntentKind.Escape => "» Flee",
            MoveIntentKind.Sleep => "z Sleep",
            _ => mv.IntentsSummary,
        };
    }

    private static Control MakeIntentBadge(MonsterMoveGuide mv)
    {
        (Color bg, Color border, Color fg, string icon) = GetIntentStyle(mv.PrimaryIntent);
        string text = mv.IntentsSummary.StartsWith("Attack ", StringComparison.OrdinalIgnoreCase)
            ? $"{icon} {mv.IntentsSummary["Attack ".Length..]}"
            : $"{icon} {mv.IntentsSummary}";
        return MakeBadgePill(text, bg, border, fg, fontSize: 11);
    }

    private static Control MakeIntentStepPill(string moveName, string shortTag, MoveIntentKind kind)
    {
        (Color bg, Color border, Color fg, _) = GetIntentStyle(kind);
        string text = string.IsNullOrEmpty(shortTag) ? moveName : $"{moveName} ({shortTag})";
        return MakeBadgePill(text, bg, border, fg, fontSize: 12);
    }

    private static PanelContainer MakeBadgePill(string text, Color bg, Color border, Color fg, int fontSize)
    {
        var pill = new PanelContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        pill.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(bg, border, borderWidth: 1, radius: 4, padH: 7, padV: 2));
        var lbl = new Label
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(lbl, fontSize, fg);
        pill.AddChild(lbl);
        return pill;
    }

    private static Control MakeOddsChip(string key, string value, Color valueColor, string? tooltip = null, bool expand = false)
    {
        var row = new HBoxContainer
        {
            MouseFilter = tooltip != null ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = expand ? SizeFlags.ExpandFill : SizeFlags.ShrinkBegin,
            TooltipText = tooltip ?? "",
        };
        row.AddThemeConstantOverride("separation", 5);

        var kLbl = new Label { Text = key + ":", MouseFilter = MouseFilterEnum.Ignore };
        TrainModeStyle.ApplyLabelStyle(kLbl, 12, TrainModeStyle.MutedGray);
        row.AddChild(kLbl);

        var vLbl = new Label
        {
            Text = value,
            MouseFilter = MouseFilterEnum.Ignore,
            ClipText = expand,
            TextOverrunBehavior = expand ? TextServer.OverrunBehavior.TrimEllipsis : TextServer.OverrunBehavior.NoTrimming,
            SizeFlagsHorizontal = expand ? SizeFlags.ExpandFill : SizeFlags.ShrinkBegin,
        };
        TrainModeStyle.ApplyLabelStyle(vLbl, 12, valueColor);
        row.AddChild(vLbl);
        return row;
    }

    private static void StyleActionButton(Button btn, Color normalBg, Color hoverBg, Color pressedBg, Color border, Color text, int fontSize = 14)
    {
        btn.AddThemeStyleboxOverride("normal", TrainModeStyle.MakeFlatBox(normalBg, border, borderWidth: 1, radius: 6, padH: 12, padV: 6));
        btn.AddThemeStyleboxOverride("hover", TrainModeStyle.MakeFlatBox(hoverBg, border, borderWidth: 1, radius: 6, padH: 12, padV: 6));
        btn.AddThemeStyleboxOverride("pressed", TrainModeStyle.MakeFlatBox(pressedBg, border, borderWidth: 1, radius: 6, padH: 12, padV: 6));
        btn.AddThemeStyleboxOverride("focus", TrainModeStyle.MakeFlatBox(hoverBg, border, borderWidth: 1, radius: 6, padH: 12, padV: 6));
        btn.AddThemeStyleboxOverride("disabled", TrainModeStyle.MakeFlatBox(new Color("141820"), new Color("2B3240"), borderWidth: 1, radius: 6, padH: 12, padV: 6));
        TrainModeStyle.ApplyButtonTextStyle(btn, fontSize, text, TrainModeStyle.Cream);
    }

    private static PanelContainer CreateCardPanel(float stretchRatio)
    {
        var panel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = stretchRatio,
        };
        panel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            new Color(0.085f, 0.11f, 0.165f, 0.96f),
            new Color(0.24f, 0.31f, 0.44f, 0.85f),
            borderWidth: 1,
            radius: 8,
            padH: 14,
            padV: 12));
        return panel;
    }

    private static string GetRoomTitle(AbstractRoom room) => room switch
    {
        CombatRoom cr => GuideResolver.SafeLocText(cr.Encounter.Title, cr.Encounter.Id.Entry),
        EventRoom er => GuideResolver.SafeLocText(er.CanonicalEvent.Title, er.CanonicalEvent.Id.Entry),
        _ => room.RoomType.ToString(),
    };
}

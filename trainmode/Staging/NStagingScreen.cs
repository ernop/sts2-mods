using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;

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

    private RichTextLabel _guideLabel = null!;
    private RichTextLabel _summaryLabel = null!;
    private Button _practiceBtn = null!;
    private Button _replayBtn = null!;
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

        Name = "TrainModeStagingScreen";
        AnchorLeft = 0f;
        AnchorTop = 0f;
        AnchorRight = 1f;
        AnchorBottom = 1f;
        OffsetTop = 88f; // Leave TopBar interactive (Deck, Map, Settings, Potions, Relics).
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
        outerMargin.AddThemeConstantOverride("margin_top", 22);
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
        var leftPanel = CreateCardPanel(0.58f);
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

        // Right: Actions + Last Run Summary & History
        var rightPanel = CreateCardPanel(0.42f);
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

        _enterRealBtn = new Button
        {
            Name = "TrainModeStagingEnterRealBtn",
            Text = $"Enter Real {roomBadge} (One-Time, Real Seed)",
            CustomMinimumSize = new Vector2(0f, 48f),
        };
        _enterRealBtn.AddThemeColorOverride("font_color", new Color(1.0f, 0.90f, 0.60f));
        _enterRealBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OnEnterRealPressed));
        rightBox.AddChild(_enterRealBtn);

        var summaryHeader = new Label { Text = "Last Test Summary & Session History" };
        summaryHeader.AddThemeFontSizeOverride("font_size", 16);
        summaryHeader.AddThemeColorOverride("font_color", new Color(0.80f, 0.86f, 0.94f));
        rightBox.AddChild(summaryHeader);

        var summaryScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        rightBox.AddChild(summaryScroll);

        _summaryLabel = new RichTextLabel
        {
            BbcodeEnabled = false,
            FitContent = true,
            ScrollActive = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _summaryLabel.AddThemeFontSizeOverride("normal_font_size", 14);
        _summaryLabel.AddThemeColorOverride("default_color", new Color(0.86f, 0.89f, 0.94f));
        summaryScroll.AddChild(_summaryLabel);
    }

    internal void RefreshSummary()
    {
        _replayBtn.Visible = !string.IsNullOrEmpty(_altSeeds.LastAltSeed);
        if (_altSeeds.LastAltSeed != null)
            _replayBtn.Text = $"Replay Alt Seed ({_altSeeds.LastAltSeed})";

        SandboxRunSummary? last = _altSeeds.LastSummary;
        if (last == null)
        {
            _summaryLabel.Text = "No test runs yet on this floor.\n\n" +
                                 "Practice fights use a completely fresh randomized seed (draw order, " +
                                 "rescuffles, enemy AI, enemy HPs, variable compositions, combat card/potion " +
                                 "rolls) and leave your real HP, potions, relics, deck, and save untouched.";
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"LAST RUN — {last.Outcome}  (Seed: {last.AltSeed})");
        sb.AppendLine($"  Turns: {last.TurnsTaken} | HP: {last.StartHp} -> {last.EndHpFinal}/{last.EndMaxHp} (net {last.NetHpDelta:+0;-0;0}, pre-heal {last.CombatOnlyHpDelta:+0;-0;0})");
        if (last.GoldDelta != 0)
            sb.AppendLine($"  Gold: {last.GoldDelta:+0;-0;0}g");
        if (last.PotionsUsed.Count > 0)
            sb.AppendLine($"  Potions Used: {string.Join(", ", last.PotionsUsed)}");
        if (last.PotionsGained.Count > 0)
            sb.AppendLine($"  Potions Gained: {string.Join(", ", last.PotionsGained)}");
        if (last.DeckChanges.Count > 0)
            sb.AppendLine($"  Deck Changes: {string.Join(", ", last.DeckChanges)}");
        if (last.RelicCounterChanges.Count > 0)
            sb.AppendLine($"  Relic Deltas: {string.Join(", ", last.RelicCounterChanges)}");
        if (!string.IsNullOrEmpty(last.RemainingEnemiesSummary))
            sb.AppendLine($"  Alive Enemies: {last.RemainingEnemiesSummary}");

        AggregateStats stats = _altSeeds.GetAggregateStats();
        sb.AppendLine();
        sb.AppendLine($"SESSION STATS ({stats.Trials} trial(s)): {stats.Wins}W / {stats.Defeats}L / {stats.EndedEarly} Ended");
        sb.AppendLine($"  Avg Net HP: {stats.AvgNetHpDelta:+0.0;-0.0;0.0} | Avg Turns: {stats.AvgTurns:0.0}");

        if (_altSeeds.History.Count > 1)
        {
            sb.AppendLine();
            sb.AppendLine("Recent Trials:");
            for (int i = _altSeeds.History.Count - 1; i >= Math.Max(0, _altSeeds.History.Count - 8); i--)
            {
                SandboxRunSummary s = _altSeeds.History[i];
                sb.AppendLine($"  #{i + 1} [{s.AltSeed}] {s.Outcome} | HP {s.NetHpDelta:+0;-0;0} | {s.TurnsTaken}t | Pot -{s.PotionsUsed.Count}");
            }
        }

        _summaryLabel.Text = sb.ToString().TrimEnd();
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
        MerchantRoom => "Merchant Shop",
        TreasureRoom => "Treasure Room",
        RestSiteRoom => "Rest Site",
        _ => room.RoomType.ToString(),
    };

    private static string GetRoomTitle(AbstractRoom room) => room switch
    {
        CombatRoom cr => GuideResolver.SafeLocText(cr.Encounter.Title, cr.Encounter.Id.Entry),
        EventRoom er => GuideResolver.SafeLocText(er.CanonicalEvent.Title, er.CanonicalEvent.Id.Entry),
        MerchantRoom => "Merchant",
        TreasureRoom => "Treasure Chest",
        RestSiteRoom => "Campfire",
        _ => room.RoomType.ToString(),
    };

    private static string GetPracticeButtonText(AbstractRoom room) => room switch
    {
        CombatRoom => "Practice Fight with Alternative Seed",
        EventRoom => "Preview Event with Alternative Seed",
        MerchantRoom => "Preview Shop with Alternative Seed",
        TreasureRoom => "Preview Chest with Alternative Seed",
        RestSiteRoom => "Simulate vs Boss/Elite from Campfire",
        _ => "Test with Alternative Seed",
    };
}

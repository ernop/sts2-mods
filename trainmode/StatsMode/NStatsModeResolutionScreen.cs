using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using TrainMode.Core;
using TrainMode.UI;

namespace TrainMode.StatsMode;

/// <summary>
/// Displays Stats Mode paired-fight transitions with explicit confirmation results:
///   1. Between Fight 1 and Fight 2 (shows Fight 1 result and restored Fight 2 starting state).
///   2. Final resolution (HP-first comparison of Fight 1 vs Fight 2, persistent resource diffs,
///      and destination-aware footer label).
/// </summary>
internal sealed partial class NStatsModeResolutionScreen : Control, IOverlayScreen
{
    public NetScreenType ScreenType => NetScreenType.None;
    public bool UseSharedBackstop => true;
    public Control? DefaultFocusedControl => _continueBtn;

    internal static NStatsModeResolutionScreen? ActiveScreen { get; private set; }

    private readonly TaskCompletionSource<bool> _doneTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Button _continueBtn = null!;
    private bool _completed;

    internal static Task<bool> ShowBetweenFightsAsync(
        StatsModeRunConfig config,
        string encounterName,
        StatsAttemptOutcome attempt1)
    {
        NOverlayStack? stack = NOverlayStack.Instance;
        if (stack == null)
            return Task.FromResult(false);

        var screen = new NStatsModeResolutionScreen();
        screen.BuildBetweenFightsLayout(config, encounterName, attempt1);
        ActiveScreen = screen;
        stack.Push(screen);
        return screen._doneTcs.Task;
    }

    internal static Task<bool> ShowResolutionAsync(
        StatsModeRunConfig config,
        string encounterName,
        StatsFightResolution resolution,
        string destinationLabel)
    {
        NOverlayStack? stack = NOverlayStack.Instance;
        if (stack == null)
            return Task.FromResult(false);

        var screen = new NStatsModeResolutionScreen();
        screen.BuildResolutionLayout(config, encounterName, resolution, destinationLabel);
        ActiveScreen = screen;
        stack.Push(screen);
        return screen._doneTcs.Task;
    }

    private NStatsModeResolutionScreen()
    {
        Name = "TrainModeStatsModeResolutionScreen";
        AnchorLeft = 0f;
        AnchorTop = 0f;
        AnchorRight = 1f;
        AnchorBottom = 1f;
        MouseFilter = MouseFilterEnum.Stop;
    }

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
        if (ActiveScreen == this)
            ActiveScreen = null;
        if (!_completed)
        {
            _completed = true;
            _doneTcs.TrySetResult(false);
        }
        this.QueueFreeSafely();
    }

    private VBoxContainer CreateCardShell(string titleText, string subtitleText)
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

        var center = new CenterContainer
        {
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
        };
        AddChild(center);

        var card = new PanelContainer { CustomMinimumSize = new Vector2(720f, 0f) };
        TrainModeStyle.StyleFramePanel(card, TrainModeStyle.Gold, radius: 12, padH: 26, padV: 22);
        center.AddChild(card);

        var root = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        root.AddThemeConstantOverride("separation", 14);
        card.AddChild(root);

        var title = new Label { Text = titleText };
        TrainModeStyle.ApplyLabelStyle(title, TrainModeStyle.SizePageTitle, TrainModeStyle.Gold, bold: true);
        root.AddChild(title);

        var subtitle = new Label
        {
            Text = subtitleText,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        TrainModeStyle.ApplyLabelStyle(subtitle, TrainModeStyle.SizeCaption, TrainModeStyle.LightSlate);
        root.AddChild(subtitle);

        return root;
    }

    private void BuildBetweenFightsLayout(
        StatsModeRunConfig config,
        string encounterName,
        StatsAttemptOutcome attempt1)
    {
        string note;
        if (config.FightRule == StatsFightRule.WorstOf2 && !attempt1.IsVictory)
        {
            note = $"{encounterName} · Defeat recorded. The run outcome is settled; Fight 2 provides an independent fresh-seed result.";
        }
        else
        {
            string ruleNote = config.FightRule == StatsFightRule.BestOf2
                ? "Higher ending HP kept; ties keep Fight 1."
                : "Both victories required; lower ending HP kept; ties keep Fight 1.";
            note = $"{encounterName} · Fight 2 starts at {attempt1.StartHp}/{attempt1.EndMaxHp} HP with original resources restored on a fresh seed. {ruleNote}";
        }

        VBoxContainer root = CreateCardShell("Fight 1 Complete", note);
        root.AddChild(BuildAttemptCard("Fight 1 · Fresh seed A", attempt1, isChosen: false, showKeptBadge: false));
        AddFooterButton(root, "TrainModeStatsStartFight2Button", "Fight 2 · Fresh seed B", ActionButtonRole.SafeTest);
    }

    private void BuildResolutionLayout(
        StatsModeRunConfig config,
        string encounterName,
        StatsFightResolution resolution,
        string destinationLabel)
    {
        string heading = resolution.ShouldEndRunInDefeat
            ? "Stats Mode — Defeat"
            : "Stats Mode — Fight Resolved";
        string deltaTag = resolution.IsDoubleVictory && resolution.HpDifferenceFromAttempt1 != 0
            ? $" · {StatsModeLogic.FormatSignedHp(resolution.HpDifferenceFromAttempt1)} HP vs Fight 1"
            : "";
        string subtitle = $"{encounterName} · {StatsModeLogic.FormatRuleName(config.FightRule)}{deltaTag} · {resolution.ReasonSummary}";
        VBoxContainer root = CreateCardShell(heading, subtitle);

        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 12);
        root.AddChild(row);

        bool kept1 = ReferenceEquals(resolution.Chosen, resolution.Attempt1);
        Control card1 = BuildAttemptCard("Fight 1 · Fresh seed A", resolution.Attempt1, isChosen: kept1, showKeptBadge: true);
        card1.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(card1);

        Control card2 = BuildAttemptCard("Fight 2 · Fresh seed B", resolution.Attempt2, isChosen: !kept1, showKeptBadge: true);
        card2.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(card2);

        var carryNote = new Label
        {
            Text = resolution.ShouldEndRunInDefeat
                ? "The kept defeat ends the run."
                : "Remaining potions, gold, deck changes, and relic counters carry over from the kept fight.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        TrainModeStyle.ApplyLabelStyle(carryNote, TrainModeStyle.SizeMicro, TrainModeStyle.MutedGray);
        root.AddChild(carryNote);

        ActionButtonRole role = resolution.ShouldEndRunInDefeat ? ActionButtonRole.Neutral : ActionButtonRole.RealCommit;
        AddFooterButton(root, "TrainModeStatsContinueButton", destinationLabel, role);
    }

    private static PanelContainer BuildAttemptCard(
        string heading,
        StatsAttemptOutcome attempt,
        bool isChosen,
        bool showKeptBadge)
    {
        var panel = new PanelContainer();
        Color border = isChosen ? TrainModeStyle.Gold : TrainModeStyle.CardBorder;
        Color bg = isChosen ? TrainModeStyle.LatestRowBg : TrainModeStyle.CardBg;
        panel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(bg, border, borderWidth: isChosen ? 2 : 1, radius: 8, padH: 14, padV: 12));

        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", 6);
        panel.AddChild(col);

        var top = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        top.AddThemeConstantOverride("separation", 8);
        col.AddChild(top);

        var hLabel = new Label
        {
            Text = heading,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(hLabel, TrainModeStyle.SizeCaption, TrainModeStyle.MutedGray, bold: true);
        top.AddChild(hLabel);

        if (showKeptBadge && isChosen)
        {
            var badge = new Label { Text = "KEPT" };
            TrainModeStyle.ApplyLabelStyle(badge, TrainModeStyle.SizeCaption, TrainModeStyle.Gold, bold: true);
            top.AddChild(badge);
        }

        // Ending HP is the primary visual focal point on each card.
        string heroText = attempt.IsVictory
            ? $"{attempt.EndHpFinal}/{attempt.EndMaxHp} HP"
            : "Defeat (0 HP)";
        Color heroColor = attempt.IsVictory ? TrainModeStyle.WinGreen : TrainModeStyle.LossCoral;
        var heroLabel = new Label { Text = heroText };
        TrainModeStyle.ApplyLabelStyle(heroLabel, TrainModeStyle.SizePageTitle, heroColor, bold: true);
        col.AddChild(heroLabel);

        int delta = attempt.EndHpFinal - attempt.StartHp;
        string subLine = attempt.IsVictory
            ? $"{StatsModeLogic.FormatSignedHp(delta)} HP · {attempt.TurnsTaken} turns · {attempt.PotionsUsedCount} potions used"
            : $"Started at {attempt.StartHp}/{attempt.EndMaxHp} HP · {attempt.TurnsTaken} turns · {attempt.PotionsUsedCount} potions used";
        var subLabel = new Label
        {
            Text = subLine,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        TrainModeStyle.ApplyLabelStyle(subLabel, TrainModeStyle.SizeCaption, TrainModeStyle.Cream);
        col.AddChild(subLabel);

        if (attempt.Summary != null)
        {
            string changes = TrialTableLogic.FormatAllChanges(attempt.Summary);
            if (changes != "—")
            {
                var diffLabel = new Label
                {
                    Text = $"Resources: {changes}",
                    AutowrapMode = TextServer.AutowrapMode.WordSmart,
                };
                TrainModeStyle.ApplyLabelStyle(diffLabel, TrainModeStyle.SizeMicro, TrainModeStyle.LightSlate);
                col.AddChild(diffLabel);
            }
        }

        return panel;
    }

    private void AddFooterButton(VBoxContainer root, string name, string text, ActionButtonRole role)
    {
        var footer = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.End,
        };
        root.AddChild(footer);

        _continueBtn = new Button
        {
            Name = name,
            Text = text,
            FocusMode = FocusModeEnum.All,
        };
        TrainModeStyle.StyleActionButton(_continueBtn, role, TrainModeStyle.SizeActionButton, minHeight: 44f, radius: 8, padH: 22, padV: 8);
        _continueBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            if (_completed) return;
            _completed = true;
            NOverlayStack.Instance?.Remove(this);
            _doneTcs.TrySetResult(true);
        }));
        footer.AddChild(_continueBtn);
    }
}

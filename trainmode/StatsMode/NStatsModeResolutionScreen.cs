using System;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using TrainMode.Core;
using TrainMode.UI;

namespace TrainMode.StatsMode;

/// <summary>
/// Displays Stats Mode paired-fight transitions:
///   1. Between Fight 1 and Fight 2 (shows Fight 1 outcome before starting Fight 2 on a fresh seed).
///   2. After resolution (compares Fight 1 vs Fight 2 and highlights the kept outcome).
/// </summary>
internal sealed partial class NStatsModeResolutionScreen : Control, IOverlayScreen
{
    public NetScreenType ScreenType => NetScreenType.None;
    public bool UseSharedBackstop => true;
    public Control? DefaultFocusedControl => _continueBtn;

    internal static NStatsModeResolutionScreen? ActiveScreen { get; private set; }

    private readonly TaskCompletionSource _doneTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Button _continueBtn = null!;
    private bool _completed;

    internal static Task ShowBetweenFightsAsync(
        StatsModeRunConfig config,
        string encounterName,
        StatsAttemptOutcome attempt1)
    {
        NOverlayStack? stack = NOverlayStack.Instance;
        if (stack == null)
            return Task.CompletedTask;

        var screen = new NStatsModeResolutionScreen();
        screen.BuildBetweenFightsLayout(config, encounterName, attempt1);
        ActiveScreen = screen;
        stack.Push(screen);
        return screen._doneTcs.Task;
    }

    internal static Task ShowResolutionAsync(
        StatsModeRunConfig config,
        string encounterName,
        StatsFightResolution resolution)
    {
        NOverlayStack? stack = NOverlayStack.Instance;
        if (stack == null)
            return Task.CompletedTask;

        var screen = new NStatsModeResolutionScreen();
        screen.BuildResolutionLayout(config, encounterName, resolution);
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
            _doneTcs.TrySetResult();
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
        string ruleName = StatsModeLogic.FormatRuleName(config.FightRule);
        string subtitle = config.FightRule == StatsFightRule.BestOf2
            ? $"{encounterName} · {ruleName}. Fight 2 starts from identical HP, deck, relics, and potions on a fresh random seed. The higher ending HP is kept."
            : $"{encounterName} · {ruleName}. Fight 2 starts from identical HP, deck, relics, and potions on a fresh random seed. Both fights must be won; the lower ending HP is kept.";
        VBoxContainer root = CreateCardShell("Fight 1 Complete", subtitle);

        root.AddChild(BuildAttemptCard("Fight 1 · Original seed", attempt1, isChosen: false, showKeptBadge: false));

        AddFooterButton(root, "TrainModeStatsStartFight2Button", "Start Fight 2 (Fresh seed)", ActionButtonRole.SafeTest);
    }

    private void BuildResolutionLayout(
        StatsModeRunConfig config,
        string encounterName,
        StatsFightResolution resolution)
    {
        string heading = resolution.ShouldEndRunInDefeat
            ? "Stats Mode — Defeat"
            : "Stats Mode — Fight Resolved";
        string subtitle = $"{encounterName} · {config.FormatBadgeText()} · {resolution.ReasonSummary}";
        VBoxContainer root = CreateCardShell(heading, subtitle);

        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 12);
        root.AddChild(row);

        bool kept1 = ReferenceEquals(resolution.Chosen, resolution.Attempt1);
        Control card1 = BuildAttemptCard("Fight 1 · Original seed", resolution.Attempt1, isChosen: kept1, showKeptBadge: true);
        card1.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(card1);

        if (resolution.Attempt2 != null)
        {
            Control card2 = BuildAttemptCard("Fight 2 · Fresh seed", resolution.Attempt2, isChosen: !kept1, showKeptBadge: true);
            card2.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(card2);
        }

        string buttonText = resolution.ShouldEndRunInDefeat ? "Continue to Game Over" : "Continue to Rewards";
        ActionButtonRole role = resolution.ShouldEndRunInDefeat ? ActionButtonRole.Neutral : ActionButtonRole.RealCommit;
        AddFooterButton(root, "TrainModeStatsContinueButton", buttonText, role);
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
        TrainModeStyle.ApplyLabelStyle(hLabel, TrainModeStyle.SizeBody, TrainModeStyle.Cream, bold: true);
        top.AddChild(hLabel);

        if (showKeptBadge && isChosen)
        {
            var badge = new Label { Text = "KEPT" };
            TrainModeStyle.ApplyLabelStyle(badge, TrainModeStyle.SizeCaption, TrainModeStyle.Gold, bold: true);
            top.AddChild(badge);
        }

        string outcomeText = attempt.IsVictory ? "Victory" : "Defeat";
        Color outcomeColor = attempt.IsVictory ? TrainModeStyle.WinGreen : TrainModeStyle.LossCoral;
        var outcomeLabel = new Label { Text = outcomeText };
        TrainModeStyle.ApplyLabelStyle(outcomeLabel, TrainModeStyle.SizeSectionHeader, outcomeColor, bold: true);
        col.AddChild(outcomeLabel);

        int delta = attempt.EndHpFinal - attempt.StartHp;
        string hpLine = attempt.IsVictory
            ? $"HP: {attempt.EndHpFinal}/{attempt.EndMaxHp} ({StatsModeLogic.FormatSignedHp(delta)} from {attempt.StartHp})"
            : $"HP: 0/{attempt.EndMaxHp} (started at {attempt.StartHp})";
        var hpLabel = new Label { Text = hpLine };
        TrainModeStyle.ApplyLabelStyle(hpLabel, TrainModeStyle.SizeCaption, TrainModeStyle.Cream);
        col.AddChild(hpLabel);

        string detailLine = $"Turns: {attempt.TurnsTaken} · Potions used: {attempt.PotionsUsedCount} (ignored for rule)";
        var detailLabel = new Label
        {
            Text = detailLine,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        TrainModeStyle.ApplyLabelStyle(detailLabel, TrainModeStyle.SizeMicro, TrainModeStyle.MutedGray);
        col.AddChild(detailLabel);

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
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.StyleActionButton(_continueBtn, role, TrainModeStyle.SizeActionButton, minHeight: 44f, radius: 8, padH: 22, padV: 8);
        _continueBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            if (_completed) return;
            _completed = true;
            NOverlayStack.Instance?.Remove(this);
            _doneTcs.TrySetResult();
        }));
        footer.AddChild(_continueBtn);
    }
}

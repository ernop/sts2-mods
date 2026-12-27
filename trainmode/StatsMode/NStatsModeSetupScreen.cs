using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using TrainMode.Core;
using TrainMode.UI;

namespace TrainMode.StatsMode;

/// <summary>
/// Start-of-run Stats Mode configuration overlay. Lets the player choose a run-wide
/// statistical fight rule (Standard, Best of 2, or Worst of 2 / Double or Nothing)
/// and optional always-on enemy HP weight (1x to 5x) before play begins.
/// </summary>
internal sealed partial class NStatsModeSetupScreen : Control, IOverlayScreen
{
    public NetScreenType ScreenType => NetScreenType.None;
    public bool UseSharedBackstop => true;
    public Control? DefaultFocusedControl => _confirmBtn;

    internal static NStatsModeSetupScreen? ActiveScreen { get; private set; }

    private readonly Action<StatsModeRunConfig> _onConfirm;
    private readonly Dictionary<StatsFightRule, Button> _ruleButtons = new();
    private readonly Dictionary<decimal, Button> _weightButtons = new();

    private StatsFightRule _selectedRule = StatsFightRule.BestOf2;
    private decimal _selectedMultiplier = 1m;
    private Label _ruleDescLabel = null!;
    private Label _summaryLabel = null!;
    private Button _confirmBtn = null!;
    private bool _confirmed;

    internal static void Open(StatsModeRunConfig initial, Action<StatsModeRunConfig> onConfirm)
    {
        if (ActiveScreen != null && GodotObject.IsInstanceValid(ActiveScreen))
            return;
        NOverlayStack? stack = NOverlayStack.Instance;
        if (stack == null)
            return;

        var screen = new NStatsModeSetupScreen(initial, onConfirm);
        ActiveScreen = screen;
        stack.Push(screen);
    }

    private NStatsModeSetupScreen(StatsModeRunConfig initial, Action<StatsModeRunConfig> onConfirm)
    {
        _onConfirm = onConfirm;
        _selectedRule = initial.FightRule;
        _selectedMultiplier = initial.EnemyHpMultiplier;

        Name = "TrainModeStatsModeSetupScreen";
        AnchorLeft = 0f;
        AnchorTop = 0f;
        AnchorRight = 1f;
        AnchorBottom = 1f;
        MouseFilter = MouseFilterEnum.Stop;

        BuildLayout();
        RefreshSelectionVisuals();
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
        if (!_confirmed)
            _onConfirm(StatsModeRunConfig.Default);
        this.QueueFreeSafely();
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

        var center = new CenterContainer
        {
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
        };
        AddChild(center);

        var card = new PanelContainer
        {
            CustomMinimumSize = new Vector2(760f, 0f),
        };
        TrainModeStyle.StyleFramePanel(card, TrainModeStyle.Gold, radius: 12, padH: 28, padV: 24);
        center.AddChild(card);

        var root = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        root.AddThemeConstantOverride("separation", 16);
        card.AddChild(root);

        var title = new Label { Text = "Stats Mode — Run Options" };
        TrainModeStyle.ApplyLabelStyle(title, TrainModeStyle.SizePageTitle, TrainModeStyle.Gold, bold: true);
        root.AddChild(title);

        var intro = new Label
        {
            Text = "Applies to every combat in this run. Paired fights start from identical HP, deck, relics, and potions, using a fresh random seed for Fight 2. Outcomes are judged by ending HP, ignoring potions.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        TrainModeStyle.ApplyLabelStyle(intro, TrainModeStyle.SizeCaption, TrainModeStyle.LightSlate);
        root.AddChild(intro);

        // Section 1: Fight Rule
        var ruleHeader = new Label { Text = "Fight rule" };
        TrainModeStyle.ApplyLabelStyle(ruleHeader, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Cream, bold: true);
        root.AddChild(ruleHeader);

        var ruleRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        ruleRow.AddThemeConstantOverride("separation", 10);
        root.AddChild(ruleRow);

        AddRuleButton(ruleRow, StatsFightRule.Standard, "Standard (1 fight)");
        AddRuleButton(ruleRow, StatsFightRule.BestOf2, "Best of 2");
        AddRuleButton(ruleRow, StatsFightRule.WorstOf2, "Worst of 2 (Double or Nothing)");

        var descBox = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        descBox.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.CardBg, TrainModeStyle.CardBorder, borderWidth: 1, radius: 8, padH: 14, padV: 10));
        root.AddChild(descBox);

        _ruleDescLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        TrainModeStyle.ApplyLabelStyle(_ruleDescLabel, TrainModeStyle.SizeCaption, TrainModeStyle.Cream);
        descBox.AddChild(_ruleDescLabel);

        // Section 2: Always-on Enemy HP Weight
        var weightHeader = new Label { Text = "Always-on enemy HP weight" };
        TrainModeStyle.ApplyLabelStyle(weightHeader, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Cream, bold: true);
        root.AddChild(weightHeader);

        var weightRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        weightRow.AddThemeConstantOverride("separation", 10);
        root.AddChild(weightRow);

        foreach (decimal mult in SpecialFightLogic.HpMultipliers)
            AddWeightButton(weightRow, mult);

        // Footer summary + action buttons
        _summaryLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        TrainModeStyle.ApplyLabelStyle(_summaryLabel, TrainModeStyle.SizeCaption, TrainModeStyle.MutedGray);
        root.AddChild(_summaryLabel);

        var footer = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.End,
        };
        footer.AddThemeConstantOverride("separation", 12);
        root.AddChild(footer);

        var standardBtn = new Button
        {
            Name = "TrainModeStatsStandardButton",
            Text = "Standard Run",
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.StyleActionButton(standardBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeActionButton, minHeight: 44f, radius: 8, padH: 18, padV: 8);
        standardBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => Commit(StatsModeRunConfig.Default)));
        footer.AddChild(standardBtn);

        _confirmBtn = new Button
        {
            Name = "TrainModeStatsConfirmButton",
            Text = "Start Run",
            FocusMode = FocusModeEnum.None,
        };
        TrainModeStyle.StyleActionButton(_confirmBtn, ActionButtonRole.RealCommit, TrainModeStyle.SizeActionButton, minHeight: 44f, radius: 8, padH: 22, padV: 8);
        _confirmBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
            Commit(new StatsModeRunConfig(_selectedRule, _selectedMultiplier))));
        footer.AddChild(_confirmBtn);
    }

    private void AddRuleButton(HBoxContainer parent, StatsFightRule rule, string label)
    {
        var btn = new Button
        {
            Name = $"TrainModeStatsRule_{rule}",
            Text = label,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            FocusMode = FocusModeEnum.None,
        };
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            _selectedRule = rule;
            RefreshSelectionVisuals();
        }));
        parent.AddChild(btn);
        _ruleButtons[rule] = btn;
    }

    private void AddWeightButton(HBoxContainer parent, decimal multiplier)
    {
        var btn = new Button
        {
            Name = $"TrainModeStatsWeight_{multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture).Replace('.', '_')}",
            Text = SpecialFightLogic.FormatMultiplierOptionLabel(multiplier),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            FocusMode = FocusModeEnum.None,
        };
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            _selectedMultiplier = multiplier;
            RefreshSelectionVisuals();
        }));
        parent.AddChild(btn);
        _weightButtons[multiplier] = btn;
    }

    private void RefreshSelectionVisuals()
    {
        foreach (var (rule, btn) in _ruleButtons)
        {
            bool selected = rule == _selectedRule;
            TrainModeStyle.StyleActionButton(
                btn,
                selected ? ActionButtonRole.SafeTest : ActionButtonRole.Neutral,
                TrainModeStyle.SizeBody,
                minHeight: 42f,
                radius: 7,
                padH: 12,
                padV: 6);
        }

        foreach (var (mult, btn) in _weightButtons)
        {
            bool selected = mult == _selectedMultiplier;
            TrainModeStyle.StyleActionButton(
                btn,
                selected ? ActionButtonRole.SafeTest : ActionButtonRole.Neutral,
                TrainModeStyle.SizeBody,
                minHeight: 38f,
                radius: 7,
                padH: 10,
                padV: 5);
        }

        _ruleDescLabel.Text = StatsModeLogic.FormatRuleDescription(_selectedRule);
        var cfg = new StatsModeRunConfig(_selectedRule, _selectedMultiplier);
        _summaryLabel.Text = cfg.IsModified
            ? $"Active: {cfg.FormatBadgeText()} · Achievements and vanilla run progress are paused for this run."
            : "Active: Standard run · Normal single-seed combat and vanilla progression.";
    }

    private void Commit(StatsModeRunConfig config)
    {
        if (_confirmed)
            return;
        _confirmed = true;
        _onConfirm(config);
        NOverlayStack.Instance?.Remove(this);
    }
}

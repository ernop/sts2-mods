using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using TrainMode.Core;
using TrainMode.UI;

namespace TrainMode.StatsMode;

/// <summary>
/// Stats Mode configuration overlay (opened from Character Select or at run start).
/// Lets the player configure fight rule (Standard, Easy Best of 2, Hard Worst of 2),
/// independent encounter scopes, and always-on enemy HP weight with full keyboard/controller focus.
/// </summary>
internal sealed partial class NStatsModeSetupScreen : Control, IOverlayScreen
{
    public NetScreenType ScreenType => NetScreenType.None;
    public bool UseSharedBackstop => true;
    public Control? DefaultFocusedControl => _confirmBtn;

    internal static NStatsModeSetupScreen? ActiveScreen { get; private set; }

    private readonly Action<bool, StatsModeRunConfig> _onDone;
    private readonly Dictionary<StatsFightRule, Button> _ruleButtons = new();
    private readonly Dictionary<StatsEncounterScope, Button> _pairScopeButtons = new();
    private readonly Dictionary<decimal, Button> _weightButtons = new();
    private readonly Dictionary<StatsEncounterScope, Button> _weightScopeButtons = new();

    private StatsFightRule _selectedRule;
    private StatsEncounterScope _selectedPairScope;
    private decimal _selectedMultiplier;
    private StatsEncounterScope _selectedWeightScope;

    private Control _pairScopeSection = null!;
    private Control _weightScopeSection = null!;
    private Label _ruleDescLabel = null!;
    private Label _summaryLabel = null!;
    private Button _confirmBtn = null!;
    private bool _finished;

    internal static void Open(StatsModeRunConfig initial, Action<bool, StatsModeRunConfig> onDone)
    {
        if (ActiveScreen != null && GodotObject.IsInstanceValid(ActiveScreen))
            return;
        // The run overlay stack does not exist on Character Select.
        var modal = NModalContainer.Instance ?? throw new InvalidOperationException("Missing Stats Mode modal host.");
        if (modal.OpenModal != null)
            throw new InvalidOperationException("Another modal is already open.");

        var screen = new NStatsModeSetupScreen(initial, onDone);
        ActiveScreen = screen;
        modal.Add(screen);
    }

    private NStatsModeSetupScreen(StatsModeRunConfig initial, Action<bool, StatsModeRunConfig> onDone)
    {
        _onDone = onDone;
        TreeExiting += () =>
        {
            if (ActiveScreen == this) AfterOverlayClosed();
        };
        _selectedRule = initial.FightRule;
        _selectedPairScope = initial.PairScope;
        _selectedMultiplier = initial.EnemyHpMultiplier;
        _selectedWeightScope = initial.WeightScope;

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
        if (!_finished)
        {
            _finished = true;
            _onDone(false, StatsModeRunConfig.Default);
        }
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
        TrainModeStyle.StyleFramePanel(card, TrainModeStyle.Gold, radius: 12, padH: 26, padV: 22);
        center.AddChild(card);

        var root = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        root.AddThemeConstantOverride("separation", 12);
        card.AddChild(root);

        var title = new Label { Text = "Stats Mode" };
        TrainModeStyle.ApplyLabelStyle(title, TrainModeStyle.SizePageTitle, TrainModeStyle.Gold, bold: true);
        root.AddChild(title);

        // 1. Fight Rule
        var ruleHeader = new Label { Text = "Fight rule" };
        TrainModeStyle.ApplyLabelStyle(ruleHeader, TrainModeStyle.SizeBody, TrainModeStyle.Cream, bold: true);
        root.AddChild(ruleHeader);

        var ruleRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        ruleRow.AddThemeConstantOverride("separation", 10);
        root.AddChild(ruleRow);

        AddRuleButton(ruleRow, StatsFightRule.Standard, "Standard (1 fight)");
        AddRuleButton(ruleRow, StatsFightRule.BestOf2, "Easy · Best of 2");
        AddRuleButton(ruleRow, StatsFightRule.WorstOf2, "Hard · Worst of 2");

        // 2. Paired fights scope (shown only when BestOf2 or WorstOf2)
        var pairScopeBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        pairScopeBox.AddThemeConstantOverride("separation", 6);
        root.AddChild(pairScopeBox);
        _pairScopeSection = pairScopeBox;

        var pairScopeHeader = new Label { Text = "Paired fights scope" };
        TrainModeStyle.ApplyLabelStyle(pairScopeHeader, TrainModeStyle.SizeCaption, TrainModeStyle.MutedGray, bold: true);
        pairScopeBox.AddChild(pairScopeHeader);

        var pairScopeRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        pairScopeRow.AddThemeConstantOverride("separation", 8);
        pairScopeBox.AddChild(pairScopeRow);

        AddScopeButton(pairScopeRow, _pairScopeButtons, StatsEncounterScope.AllFights, "PairScope", s => _selectedPairScope = s);
        AddScopeButton(pairScopeRow, _pairScopeButtons, StatsEncounterScope.ElitesAndBosses, "PairScope", s => _selectedPairScope = s);
        AddScopeButton(pairScopeRow, _pairScopeButtons, StatsEncounterScope.BossesOnly, "PairScope", s => _selectedPairScope = s);

        // 3. Enemy HP Weight
        var weightHeader = new Label { Text = "Enemy HP weight" };
        TrainModeStyle.ApplyLabelStyle(weightHeader, TrainModeStyle.SizeBody, TrainModeStyle.Cream, bold: true);
        root.AddChild(weightHeader);

        var weightRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        weightRow.AddThemeConstantOverride("separation", 8);
        root.AddChild(weightRow);

        foreach (decimal mult in SpecialFightLogic.HpMultipliers)
            AddWeightButton(weightRow, mult);

        // 4. HP Weight scope (shown only when EnemyHpMultiplier > 1m)
        var weightScopeBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        weightScopeBox.AddThemeConstantOverride("separation", 6);
        root.AddChild(weightScopeBox);
        _weightScopeSection = weightScopeBox;

        var weightScopeHeader = new Label { Text = "HP weight scope" };
        TrainModeStyle.ApplyLabelStyle(weightScopeHeader, TrainModeStyle.SizeCaption, TrainModeStyle.MutedGray, bold: true);
        weightScopeBox.AddChild(weightScopeHeader);

        var weightScopeRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        weightScopeRow.AddThemeConstantOverride("separation", 8);
        weightScopeBox.AddChild(weightScopeRow);

        AddScopeButton(weightScopeRow, _weightScopeButtons, StatsEncounterScope.AllFights, "WeightScope", s => _selectedWeightScope = s);
        AddScopeButton(weightScopeRow, _weightScopeButtons, StatsEncounterScope.ElitesAndBosses, "WeightScope", s => _selectedWeightScope = s);
        AddScopeButton(weightScopeRow, _weightScopeButtons, StatsEncounterScope.BossesOnly, "WeightScope", s => _selectedWeightScope = s);

        // Concise dynamic summary card
        var descBox = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        descBox.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.CardBg, TrainModeStyle.CardBorder, borderWidth: 1, radius: 8, padH: 14, padV: 10));
        root.AddChild(descBox);

        var descCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        descCol.AddThemeConstantOverride("separation", 4);
        descBox.AddChild(descCol);

        _ruleDescLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        TrainModeStyle.ApplyLabelStyle(_ruleDescLabel, TrainModeStyle.SizeCaption, TrainModeStyle.Cream);
        descCol.AddChild(_ruleDescLabel);

        _summaryLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        TrainModeStyle.ApplyLabelStyle(_summaryLabel, TrainModeStyle.SizeMicro, TrainModeStyle.MutedGray);
        descCol.AddChild(_summaryLabel);

        var footer = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.End,
        };
        footer.AddThemeConstantOverride("separation", 12);
        root.AddChild(footer);

        var vanillaBtn = new Button
        {
            Name = "TrainModeStatsVanillaButton",
            Text = "Vanilla Run",
            FocusMode = FocusModeEnum.All,
        };
        TrainModeStyle.StyleActionButton(vanillaBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeActionButton, minHeight: 42f, radius: 8, padH: 18, padV: 7);
        vanillaBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => Commit(StatsModeRunConfig.Default)));
        footer.AddChild(vanillaBtn);

        _confirmBtn = new Button
        {
            Name = "TrainModeStatsConfirmButton",
            Text = "Selected Run Options",
            FocusMode = FocusModeEnum.All,
        };
        TrainModeStyle.StyleActionButton(_confirmBtn, ActionButtonRole.RealCommit, TrainModeStyle.SizeActionButton, minHeight: 42f, radius: 8, padH: 22, padV: 7);
        _confirmBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
            Commit(new StatsModeRunConfig(_selectedRule, _selectedMultiplier, _selectedPairScope, _selectedWeightScope))));
        footer.AddChild(_confirmBtn);
    }

    private void AddRuleButton(HBoxContainer parent, StatsFightRule rule, string label)
    {
        var btn = new Button
        {
            Name = $"TrainModeStatsRule_{rule}",
            Text = label,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            FocusMode = FocusModeEnum.All,
        };
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            _selectedRule = rule;
            RefreshSelectionVisuals();
        }));
        parent.AddChild(btn);
        _ruleButtons[rule] = btn;
    }

    private void AddScopeButton(
        HBoxContainer parent,
        Dictionary<StatsEncounterScope, Button> target,
        StatsEncounterScope scope,
        string prefix,
        Action<StatsEncounterScope> onSelect)
    {
        var btn = new Button
        {
            Name = $"TrainModeStats{prefix}_{scope}",
            Text = StatsModeLogic.FormatScopeName(scope),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            FocusMode = FocusModeEnum.All,
        };
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            onSelect(scope);
            RefreshSelectionVisuals();
        }));
        parent.AddChild(btn);
        target[scope] = btn;
    }

    private void AddWeightButton(HBoxContainer parent, decimal multiplier)
    {
        var btn = new Button
        {
            Name = $"TrainModeStatsWeight_{multiplier.ToString(CultureInfo.InvariantCulture).Replace('.', '_')}",
            Text = SpecialFightLogic.FormatMultiplierOptionLabel(multiplier),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            FocusMode = FocusModeEnum.All,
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
            StyleToggle(btn, rule == _selectedRule, TrainModeStyle.SizeBody, 40f);
        foreach (var (scope, btn) in _pairScopeButtons)
            StyleToggle(btn, scope == _selectedPairScope, TrainModeStyle.SizeCaption, 34f);
        foreach (var (mult, btn) in _weightButtons)
            StyleToggle(btn, mult == _selectedMultiplier, TrainModeStyle.SizeBody, 38f);
        foreach (var (scope, btn) in _weightScopeButtons)
            StyleToggle(btn, scope == _selectedWeightScope, TrainModeStyle.SizeCaption, 34f);

        _pairScopeSection.Visible = _selectedRule != StatsFightRule.Standard;
        _weightScopeSection.Visible = _selectedMultiplier > 1m;

        var cfg = new StatsModeRunConfig(_selectedRule, _selectedMultiplier, _selectedPairScope, _selectedWeightScope);
        _ruleDescLabel.Text = StatsModeLogic.FormatRuleDescription(_selectedRule);
        _summaryLabel.Text = cfg.IsModified
            ? $"{cfg.FormatBadgeText()} · Ending HP determines the kept fight; potions, cards, gold, and other changes carry over from the kept fight. Vanilla progression is paused."
            : "Vanilla run · Standard single-seed combat and normal progression.";
    }

    private static void StyleToggle(Button btn, bool selected, int fontSize, float minHeight) =>
        TrainModeStyle.StyleActionButton(
            btn,
            selected ? ActionButtonRole.SafeTest : ActionButtonRole.Neutral,
            fontSize,
            minHeight: minHeight,
            radius: 7,
            padH: 10,
            padV: 5);

    private void Commit(StatsModeRunConfig config)
    {
        if (_finished)
            return;
        _finished = true;
        _onDone(true, config);
        CloseSetup();
    }

    internal void CloseSetup()
    {
        AfterOverlayClosed();
        NModalContainer.Instance!.ClearIfOpen(this);
    }
}

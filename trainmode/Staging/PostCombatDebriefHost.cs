using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using TrainMode.Core;
using TrainMode.Sandbox;
using TrainMode.UI;

namespace TrainMode.Staging;

/// <summary>
/// Compares the outcome of a real combat against alternative-seed simulations run during
/// that floor's staging screen, displaying a dockable comparison card on the rewards/game-over
/// screen plus an expandable full datatable overlay.
/// </summary>
internal static class PostCombatDebriefHost
{
    private sealed record ArmedContext(
        int Floor,
        string EncounterId,
        string EncounterName,
        IReadOnlyList<SandboxRunSummary> StagedSims);

    private sealed record ActiveDebrief(
        int Floor,
        string EncounterId,
        string EncounterName,
        SandboxRunSummary RealSummary,
        DebriefMetrics Metrics);

    private static bool _initialized;
    private static ArmedContext? _armed;
    private static ActiveDebrief? _active;
    private static Control? _card;

    internal static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        ActiveScreenContext.Instance.Updated += RefreshVisibility;
        TrainModeConfig.Changed += RefreshVisibility;
        ModRuntime.Disabled += Cleanup;
    }

    internal static void Cleanup()
    {
        _armed = null;
        _active = null;
        FreeCard();
        if (NPostCombatDebriefOverlay.ActiveOverlay != null &&
            GodotObject.IsInstanceValid(NPostCombatDebriefOverlay.ActiveOverlay))
        {
            NOverlayStack.Instance?.Remove(NPostCombatDebriefOverlay.ActiveOverlay);
        }
    }

    internal static void ArmForRealCombat(
        int floor,
        string encounterId,
        string encounterName,
        IReadOnlyList<SandboxRunSummary> stagedSims)
    {
        _active = null;
        FreeCard();
        if (stagedSims.Count == 0 || string.IsNullOrEmpty(encounterId))
        {
            _armed = null;
            return;
        }
        _armed = new ArmedContext(floor, encounterId, encounterName, stagedSims.ToList());
    }

    internal static void ClearActive()
    {
        _active = null;
        FreeCard();
    }

    internal static void OnRealRoomStarting()
    {
        _armed = null;
        _active = null;
        FreeCard();
    }

    internal static void OnRealCombatStarting()
    {
        _active = null;
        FreeCard();
    }

    internal static void OnRealCombatFinished(string encounterId, SandboxRunSummary realSummary)
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox)
            return;

        ArmedContext? armed = _armed;
        _armed = null;
        if (armed == null || !string.Equals(armed.EncounterId, encounterId, StringComparison.Ordinal))
            return;

        DebriefMetrics metrics = PostCombatDebriefLogic.Build(
            realSummary,
            armed.StagedSims,
            armed.EncounterId,
            armed.EncounterName);
        if (metrics.MatchingSims.Count == 0)
            return;

        SandboxRunSummary realTagged = metrics.AllWithReal[0];
        _active = new ActiveDebrief(armed.Floor, armed.EncounterId, armed.EncounterName, realTagged, metrics);
        RebuildCard();
        RefreshVisibility();
    }

    internal static void RefreshVisibility()
    {
        if (!ModRuntime.Enabled || SandboxSession.IsInSandbox || _active == null)
        {
            if (_card != null && GodotObject.IsInstanceValid(_card))
                _card.Visible = false;
            return;
        }

        NGlobalUi? globalUi = NRun.Instance?.GlobalUi;
        if (globalUi == null || !GodotObject.IsInstanceValid(globalUi))
        {
            if (_card != null && GodotObject.IsInstanceValid(_card))
                _card.Visible = false;
            return;
        }

        IScreenContext? current = ActiveScreenContext.Instance.GetCurrentScreen();
        bool shouldShow = current is NRewardsScreen or NGameOverScreen ||
                          (current is NCombatRoom && !CombatManager.Instance.IsInProgress);

        if (!shouldShow)
        {
            if (_card != null && GodotObject.IsInstanceValid(_card))
                _card.Visible = false;
            return;
        }

        if (_card == null || !GodotObject.IsInstanceValid(_card) || _card.GetParent() != globalUi)
            RebuildCard();

        if (_card != null && GodotObject.IsInstanceValid(_card))
        {
            _card.Visible = true;
            _card.MoveToFront();
        }
    }

    private static void RebuildCard()
    {
        FreeCard();
        if (_active == null)
            return;
        NGlobalUi? globalUi = NRun.Instance?.GlobalUi;
        if (globalUi == null || !GodotObject.IsInstanceValid(globalUi))
            return;

        ActiveDebrief data = _active;
        Vector2 vp = globalUi.GetViewportRect().Size;
        float cardWidth = vp.X > 0f ? Math.Clamp(vp.X * 0.27f, 400f, 490f) : 470f;

        var panel = new PanelContainer
        {
            Name = "TrainModePostCombatDebriefCard",
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 0f,
            AnchorBottom = 0f,
            OffsetLeft = 20f,
            OffsetTop = 152f,
            CustomMinimumSize = new Vector2(cardWidth, 0f),
            ZIndex = 45,
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = false,
        };
        panel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            new Color(0.06f, 0.09f, 0.14f, 0.96f),
            TrainModeStyle.HealAqua,
            borderWidth: 2,
            radius: 8,
            padH: 10,
            padV: 8));

        var vbox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 6);
        panel.AddChild(vbox);

        // Header
        var hdr = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        hdr.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(hdr);

        var title = new Label
        {
            Text = $"Real Fight Debrief — {data.EncounterName}",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            ClipText = true,
        };
        TrainModeStyle.ApplyLabelStyle(title, 14, TrainModeStyle.HealAqua);
        hdr.AddChild(title);

        var expandBtn = new Button
        {
            Name = "TrainModeDebriefExpandBtn",
            Text = "Full Table",
            CustomMinimumSize = new Vector2(84f, 24f),
            FocusMode = Control.FocusModeEnum.None,
        };
        TrainModeStyle.ApplyButtonTextStyle(expandBtn, 12, TrainModeStyle.Gold, TrainModeStyle.Cream);
        expandBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OpenFullOverlay));
        hdr.AddChild(expandBtn);

        var closeBtn = new Button
        {
            Name = "TrainModeDebriefCloseBtn",
            Text = "×",
            CustomMinimumSize = new Vector2(26f, 24f),
            FocusMode = Control.FocusModeEnum.None,
            TooltipText = "Dismiss debrief",
        };
        TrainModeStyle.ApplyButtonTextStyle(closeBtn, 13, TrainModeStyle.LightSlate, TrainModeStyle.Cream);
        closeBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(ClearActive));
        hdr.AddChild(closeBtn);

        // Highlighted real vs sims box
        var summaryBox = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        summaryBox.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            new Color("0E202B"), TrainModeStyle.HealAqua, borderWidth: 1, radius: 5, padH: 8, padV: 6));
        vbox.AddChild(summaryBox);

        var sumVbox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        sumVbox.AddThemeConstantOverride("separation", 2);
        summaryBox.AddChild(sumVbox);

        var realLbl = new Label
        {
            Name = "TrainModeDebriefRealHeadline",
            Text = data.Metrics.RealHeadline,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(realLbl, 13, TrainModeStyle.Cream);
        sumVbox.AddChild(realLbl);

        var cmpLbl = new Label
        {
            Name = "TrainModeDebriefCompareHeadline",
            Text = data.Metrics.ComparisonHeadline,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(cmpLbl, 12, TrainModeStyle.Gold);
        sumVbox.AddChild(cmpLbl);

        // Spread plot with cyan REAL diamond
        var strip = new NOutcomeRangeStrip();
        strip.UpdateHistory(
            data.Metrics.MatchingSims,
            AltSeedSession.ComputeOutcomeRangeStats(data.Metrics.MatchingSims),
            realOverlay: data.RealSummary);
        vbox.AddChild(strip);

        // Compact grouped comparison table (REAL + Baseline + Counterfactual choices)
        var compTable = new NComparisonSummaryTable();
        compTable.UpdateGroups(data.Metrics.AllWithReal);
        vbox.AddChild(compTable);

        globalUi.AddChild(panel);
        _card = panel;
    }

    private static void OpenFullOverlay()
    {
        if (_active == null)
            return;
        NPostCombatDebriefOverlay.Open(_active.Floor, _active.EncounterName, _active.RealSummary, _active.Metrics);
    }

    private static void FreeCard()
    {
        if (_card != null && GodotObject.IsInstanceValid(_card))
        {
            _card.GetParent()?.RemoveChild(_card);
            _card.QueueFree();
        }
        _card = null;
    }

    private sealed partial class NPostCombatDebriefOverlay : Control, IOverlayScreen
    {
        internal static NPostCombatDebriefOverlay? ActiveOverlay { get; private set; }

        private Button _closeBtn = null!;
        private bool _closed;

        public NetScreenType ScreenType => NetScreenType.None;
        public bool UseSharedBackstop => true;
        public Control? DefaultFocusedControl => _closeBtn;

        public void AfterOverlayOpened() { }
        public void AfterOverlayShown()
        {
            Visible = true;
            ProcessMode = ProcessModeEnum.Inherit;
        }
        public void AfterOverlayHidden() => Visible = false;
        public void AfterOverlayClosed()
        {
            _closed = true;
            if (ActiveOverlay == this)
                ActiveOverlay = null;
            if (GodotObject.IsInstanceValid(this))
                QueueFree();
            RefreshVisibility();
        }

        internal static void Open(
            int floor,
            string encounterName,
            SandboxRunSummary realSummary,
            DebriefMetrics metrics)
        {
            if (ActiveOverlay != null && GodotObject.IsInstanceValid(ActiveOverlay))
                return;
            var overlay = new NPostCombatDebriefOverlay(floor, encounterName, realSummary, metrics);
            ActiveOverlay = overlay;
            NOverlayStack.Instance?.Push(overlay);
        }

        private NPostCombatDebriefOverlay(
            int floor,
            string encounterName,
            SandboxRunSummary realSummary,
            DebriefMetrics metrics)
        {
            Name = "TrainModePostCombatDebriefOverlay";
            AnchorLeft = 0f;
            AnchorTop = 0f;
            AnchorRight = 1f;
            AnchorBottom = 1f;
            OffsetTop = 80f;
            MouseFilter = MouseFilterEnum.Stop;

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

            var margin = new MarginContainer
            {
                AnchorLeft = 0.08f,
                AnchorTop = 0.085f,
                AnchorRight = 0.92f,
                AnchorBottom = 0.94f,
            };
            AddChild(margin);

            var frame = new PanelContainer();
            frame.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
                new Color(0.08f, 0.11f, 0.16f, 0.98f),
                TrainModeStyle.HealAqua,
                borderWidth: 2,
                radius: 10,
                padH: 18,
                padV: 14));
            margin.AddChild(frame);

            var root = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
            root.AddThemeConstantOverride("separation", 10);
            frame.AddChild(root);

            var top = new HBoxContainer();
            root.AddChild(top);

            var title = new Label
            {
                Text = $"Post-Combat Debrief — Floor {floor}: {encounterName}",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            TrainModeStyle.ApplyLabelStyle(title, 20, TrainModeStyle.HealAqua);
            top.AddChild(title);

            _closeBtn = new Button
            {
                Name = "TrainModeDebriefOverlayCloseBtn",
                Text = "Close & Return",
                CustomMinimumSize = new Vector2(150f, 34f),
            };
            _closeBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(CloseSelf));
            top.AddChild(_closeBtn);

            var realLbl = new Label { Text = metrics.RealHeadline };
            TrainModeStyle.ApplyLabelStyle(realLbl, 15, TrainModeStyle.Cream);
            root.AddChild(realLbl);

            var cmpLbl = new Label { Text = metrics.ComparisonHeadline };
            TrainModeStyle.ApplyLabelStyle(cmpLbl, 14, TrainModeStyle.Gold);
            root.AddChild(cmpLbl);

            var strip = new NOutcomeRangeStrip();
            strip.UpdateHistory(
                metrics.MatchingSims,
                AltSeedSession.ComputeOutcomeRangeStats(metrics.MatchingSims),
                realOverlay: realSummary);
            root.AddChild(strip);

            var compTable = new NComparisonSummaryTable();
            compTable.UpdateGroups(metrics.AllWithReal);
            root.AddChild(compTable);

            var table = new NTrialHistoryTable(showCandidateColumn: true, showSourceColumn: true);
            table.SetHistory(metrics.AllWithReal);
            root.AddChild(table);
        }

        private void CloseSelf()
        {
            if (_closed) return;
            _closed = true;
            if (ActiveOverlay == this)
                ActiveOverlay = null;
            NOverlayStack.Instance?.Remove(this);
        }
    }
}

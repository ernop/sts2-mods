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
        if (string.IsNullOrEmpty(encounterId) ||
            !stagedSims.Any(s => string.Equals(s.EncounterId, encounterId, StringComparison.Ordinal)))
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

    internal static void OnRunExiting()
    {
        // The tree is already releasing its children. Removing siblings here is unsafe.
        _armed = null;
        _active = null;
        _card = null;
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
            armed.EncounterId);
        if (metrics.MatchingSims.Count == 0)
            return;

        SandboxRunSummary realTagged = metrics.AllWithReal.First(s => s.IsReal);
        _active = new ActiveDebrief(armed.Floor, armed.EncounterId, armed.EncounterName, realTagged, metrics);
        RebuildCard();
        RefreshVisibility();
    }

    internal static void RefreshAfterPracticeMutation(string encounterId, IReadOnlyList<SandboxRunSummary> practiceHistory)
    {
        if (_active == null || !string.Equals(_active.EncounterId, encounterId, StringComparison.Ordinal))
            return;

        DebriefMetrics metrics = PostCombatDebriefLogic.Build(_active.RealSummary, practiceHistory, _active.EncounterId);
        if (metrics.MatchingSims.Count == 0)
        {
            ClearActive();
            return;
        }

        SandboxRunSummary realTagged = metrics.AllWithReal.First(s => s.IsReal);
        _active = _active with { RealSummary = realTagged, Metrics = metrics };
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
        float cardWidth = vp.X > 0f ? Math.Clamp(vp.X * 0.29f, 500f, 560f) : 520f;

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
        TrainModeStyle.StyleFramePanel(panel, TrainModeStyle.HealAqua, radius: 10, padH: 14, padV: 12);

        var vbox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 8);
        panel.AddChild(vbox);

        // Header
        var hdr = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        hdr.AddThemeConstantOverride("separation", 8);
        vbox.AddChild(hdr);

        var title = new Label
        {
            Text = $"Review · {data.EncounterName}",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            ClipText = true,
        };
        TrainModeStyle.ApplyLabelStyle(title, TrainModeStyle.SizeTableHeader, TrainModeStyle.HealAqua, bold: true, titleFont: true);
        hdr.AddChild(title);

        if (TrainModeConfig.PostFightRefightEnabled && Refight.RefightController.HasActiveSnapshot)
        {
            var refightBtn = new Button
            {
                Name = "TrainModeDebriefRefightBtn",
                Text = "Refight...",
                CustomMinimumSize = new Vector2(96f, 32f),
                FocusMode = Control.FocusModeEnum.All,
            };
            TrainModeStyle.StyleActionButton(refightBtn, ActionButtonRole.SafeTest, TrainModeStyle.SizeMicro, minHeight: 32f, radius: 5, padH: 10, padV: 2);
            refightBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => Refight.RefightController.OpenOverlay()));
            hdr.AddChild(refightBtn);
        }

        var expandBtn = new Button
        {
            Name = "TrainModeDebriefExpandBtn",
            Text = "Details",
            CustomMinimumSize = new Vector2(96f, 32f),
            FocusMode = Control.FocusModeEnum.All,
        };
        TrainModeStyle.StyleActionButton(expandBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeMicro, minHeight: 32f, radius: 5, padH: 10, padV: 2);
        expandBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(OpenFullOverlay));
        hdr.AddChild(expandBtn);

        var closeBtn = new Button
        {
            Name = "TrainModeDebriefCloseBtn",
            Text = "×",
            CustomMinimumSize = new Vector2(32f, 32f),
            FocusMode = Control.FocusModeEnum.All,
            TooltipText = "Dismiss debrief",
        };
        TrainModeStyle.StyleActionButton(closeBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 32f, radius: 5, padH: 6, padV: 2);
        closeBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(ClearActive));
        hdr.AddChild(closeBtn);

        // Highlighted real vs sims box
        var summaryBox = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        TrainModeStyle.StyleCardPanel(summaryBox, TrainModeStyle.HealAqua, radius: 6, padH: 10, padV: 8);
        vbox.AddChild(summaryBox);

        var sumVbox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        sumVbox.AddThemeConstantOverride("separation", 4);
        summaryBox.AddChild(sumVbox);

        var realLbl = new Label
        {
            Name = "TrainModeDebriefRealHeadline",
            Text = data.Metrics.RealHeadline,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(realLbl, TrainModeStyle.SizeCaption, TrainModeStyle.Cream, bold: true);
        sumVbox.AddChild(realLbl);

        var cmpLbl = new Label
        {
            Name = "TrainModeDebriefCompareHeadline",
            Text = data.Metrics.ComparisonHeadline,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(cmpLbl, TrainModeStyle.SizeMicro, TrainModeStyle.Gold);
        sumVbox.AddChild(cmpLbl);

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
                Color = TrainModeStyle.BackdropColor,
                MouseFilter = MouseFilterEnum.Stop,
            };
            AddChild(dim);

            var margin = new MarginContainer
            {
                AnchorLeft = 0.04f,
                AnchorTop = 0.06f,
                AnchorRight = 0.96f,
                AnchorBottom = 0.96f,
            };
            AddChild(margin);

            var frame = new PanelContainer();
            TrainModeStyle.StyleFramePanel(frame, TrainModeStyle.HealAqua, radius: 10, padH: 20, padV: 16);
            margin.AddChild(frame);

            var root = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
            root.AddThemeConstantOverride("separation", 10);
            frame.AddChild(root);

            var top = new HBoxContainer();
            top.AddThemeConstantOverride("separation", 10);
            root.AddChild(top);

            var title = new Label
            {
                Text = $"Review · {encounterName}",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                VerticalAlignment = VerticalAlignment.Center,
            };
            TrainModeStyle.ApplyLabelStyle(title, TrainModeStyle.SizePageTitle, TrainModeStyle.HealAqua, bold: true, titleFont: true);
            top.AddChild(title);

            if (TrainModeConfig.PostFightRefightEnabled && Refight.RefightController.HasActiveSnapshot)
            {
                var refightBtn = new Button
                {
                    Name = "TrainModeDebriefOverlayRefightBtn",
                    Text = "Refight...",
                    CustomMinimumSize = new Vector2(142f, 42f),
                    FocusMode = FocusModeEnum.All,
                };
                TrainModeStyle.StyleActionButton(refightBtn, ActionButtonRole.SafeTest, TrainModeStyle.SizeCaption, minHeight: 42f, radius: 6, padH: 14, padV: 4);
                refightBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
                {
                    CloseSelf();
                    Refight.RefightController.OpenOverlay();
                }));
                top.AddChild(refightBtn);
            }

            _closeBtn = new Button
            {
                Name = "TrainModeDebriefOverlayCloseBtn",
                Text = "Close & Return",
                CustomMinimumSize = new Vector2(168f, 42f),
                FocusMode = FocusModeEnum.All,
            };
            TrainModeStyle.StyleActionButton(_closeBtn, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, minHeight: 42f, radius: 6, padH: 14, padV: 4);
            _closeBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(CloseSelf));
            top.AddChild(_closeBtn);

            var realLbl = new Label { Text = metrics.RealHeadline, AutowrapMode = TextServer.AutowrapMode.WordSmart };
            TrainModeStyle.ApplyLabelStyle(realLbl, TrainModeStyle.SizeBody, TrainModeStyle.Cream, bold: true);
            root.AddChild(realLbl);

            var cmpLbl = new Label { Text = metrics.ComparisonHeadline, AutowrapMode = TextServer.AutowrapMode.WordSmart };
            TrainModeStyle.ApplyLabelStyle(cmpLbl, TrainModeStyle.SizeCaption, TrainModeStyle.Gold);
            root.AddChild(cmpLbl);

            var strip = new NOutcomeRangeStrip(context: TablePresentationContext.Refight);
            strip.UpdateHistory(
                metrics.MatchingSims,
                AltSeedSession.ComputeOutcomeRangeStats(metrics.MatchingSims),
                realOverlay: realSummary);
            var results = TrainModeStyle.AddResultsScroll(root);
            results.AddChild(strip);

            var compTable = new NComparisonSummaryTable(TablePresentationContext.Refight);
            compTable.UpdateGroups(metrics.AllWithReal);
            results.AddChild(compTable);

            var table = new NTrialHistoryTable(showCandidateColumn: false, showSourceColumn: true);
            table.SetHistory(metrics.AllWithReal);
            results.AddChild(table);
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

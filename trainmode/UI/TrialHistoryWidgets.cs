using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using TrainMode.Core;

namespace TrainMode.UI;

internal static class TrainModeStyle
{
    internal static readonly Color Cream = StsColors.cream;
    internal static readonly Color Gold = StsColors.gold;
    internal static readonly Color WinGreen = new("72E09B");
    internal static readonly Color HealAqua = StsColors.aqua;
    internal static readonly Color WarnAmber = StsColors.orange;
    internal static readonly Color LossCoral = new("FF8A65");
    internal static readonly Color LossRed = StsColors.red;
    internal static readonly Color PotionBlue = StsColors.blue;
    internal static readonly Color MutedGray = new("8C96A8");
    internal static readonly Color LightSlate = new("D6DCE8");

    internal static readonly Color RowEvenBg = new("0E131D");
    internal static readonly Color RowOddBg = new("131A27");
    internal static readonly Color RowHoverBg = new("1D283B");
    internal static readonly Color HeaderBg = new("0B0F18");
    internal static readonly Color CardBg = new("0C1019");
    internal static readonly Color CardBorder = new("2B374D");
    internal static readonly Color BarTrackBg = StsColors.hpBarBackground;
    internal static readonly Color LatestRowBg = new("241F10");
    internal static readonly Color LatestRowHoverBg = new("302A16");

    private static readonly Color[] CandidatePalette =
    {
        new("63D2FF"), // Sky Cyan
        new("7CE8A8"), // Mint
        new("C3A6FF"), // Lavender
        new("FFB86C"), // Warm Peach
        new("F49AC1"), // Rose Pink
        new("D2EE7E"), // Lime
        new("7AB3FF"), // Periwinkle
        new("F6D365"), // Soft Gold
    };

    internal static Color GetCandidateAccentColor(CandidateDisplayInfo info)
    {
        if (info.IsReal)
            return HealAqua;
        if (info.IsBaseline || info.PaletteIndex < 0)
            return MutedGray;
        return CandidatePalette[info.PaletteIndex % CandidatePalette.Length];
    }

    internal static Control MakeCandidateCell(
        CandidateDisplayInfo info,
        float width,
        bool expand,
        bool dimmed,
        bool showColorMarker,
        int fontSize = 12)
    {
        Color accent = dimmed ? MutedGray : GetCandidateAccentColor(info);
        Color textColor = dimmed
            ? MutedGray
            : (info.IsReal ? HealAqua : (info.IsBaseline ? LightSlate : Cream));

        if (!showColorMarker && string.IsNullOrEmpty(info.BadgeTag))
            return MakeCellLabel(info.ShortLabel, width, expand, HorizontalAlignment.Left, textColor, fontSize);

        var row = new HBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = expand ? Control.SizeFlags.ExpandFill : Control.SizeFlags.ShrinkBegin,
            CustomMinimumSize = new Vector2(width, 22f),
        };
        row.AddThemeConstantOverride("separation", 5);

        if (!string.IsNullOrEmpty(info.BadgeTag))
        {
            var pill = new PanelContainer
            {
                MouseFilter = Control.MouseFilterEnum.Ignore,
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            };
            Color pillBg = new(accent.R, accent.G, accent.B, dimmed ? 0.10f : 0.20f);
            Color pillBorder = new(accent.R, accent.G, accent.B, dimmed ? 0.35f : 0.85f);
            pill.AddThemeStyleboxOverride("panel", MakeFlatBox(pillBg, pillBorder, borderWidth: 1, radius: 4, padH: 5, padV: 0));

            var badgeLbl = new Label
            {
                Text = info.BadgeTag,
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            ApplyLabelStyle(badgeLbl, Math.Max(10, fontSize - 1), accent);
            pill.AddChild(badgeLbl);
            row.AddChild(pill);
        }
        else if (showColorMarker)
        {
            var dot = new Label
            {
                Text = "●",
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                CustomMinimumSize = new Vector2(10f, 22f),
            };
            ApplyLabelStyle(dot, 10, accent);
            row.AddChild(dot);
        }

        var nameLbl = new Label
        {
            Text = info.ShortLabel,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            ClipText = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(40f, 22f),
        };
        ApplyLabelStyle(nameLbl, fontSize, textColor);
        row.AddChild(nameLbl);
        return row;
    }

    private static bool _fontMissing;
    private static Font? _kreonFont;

    internal static Font? Font
    {
        get
        {
            if (_kreonFont != null && GodotObject.IsInstanceValid(_kreonFont))
                return _kreonFont;
            _kreonFont = null;
            if (_fontMissing)
                return null;
            try
            {
                if (ResourceLoader.Exists("res://themes/kreon_regular_shared.tres"))
                    _kreonFont = GD.Load<Font>("res://themes/kreon_regular_shared.tres");
                else
                    _fontMissing = true;
            }
            catch
            {
                _kreonFont = null;
            }
            return _kreonFont != null && GodotObject.IsInstanceValid(_kreonFont) ? _kreonFont : null;
        }
    }

    internal static void ApplyLabelStyle(Label label, int fontSize, Color color)
    {
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        if (Font != null)
            label.AddThemeFontOverride("font", Font);
    }

    internal static void ApplyButtonTextStyle(Button button, int fontSize, Color normalColor, Color hoverColor)
    {
        button.AddThemeFontSizeOverride("font_size", fontSize);
        button.AddThemeColorOverride("font_color", normalColor);
        button.AddThemeColorOverride("font_hover_color", hoverColor);
        button.AddThemeColorOverride("font_pressed_color", hoverColor);
        button.AddThemeColorOverride("font_focus_color", hoverColor);
        if (Font != null)
            button.AddThemeFontOverride("font", Font);
    }

    internal static StyleBoxFlat MakeFlatBox(
        Color bg,
        Color border,
        int borderWidth = 1,
        int radius = 4,
        int padH = 8,
        int padV = 4) => new()
    {
        BgColor = bg,
        BorderColor = border,
        BorderWidthBottom = borderWidth,
        BorderWidthLeft = borderWidth,
        BorderWidthRight = borderWidth,
        BorderWidthTop = borderWidth,
        CornerRadiusBottomLeft = radius,
        CornerRadiusBottomRight = radius,
        CornerRadiusTopLeft = radius,
        CornerRadiusTopRight = radius,
        ContentMarginLeft = padH,
        ContentMarginRight = padH,
        ContentMarginTop = padV,
        ContentMarginBottom = padV,
    };

    internal static Color OutcomeColor(SandboxOutcome outcome) => outcome switch
    {
        SandboxOutcome.Victory or SandboxOutcome.Completed => WinGreen,
        SandboxOutcome.Defeat => LossRed,
        SandboxOutcome.EndedEarly => WarnAmber,
        SandboxOutcome.Cancelled => MutedGray,
        _ => LightSlate,
    };

    internal static Color OutcomeColor(SandboxRunSummary s)
    {
        if (s.IsCancelledEffective)
            return MutedGray;
        if (s.HasStolenCards && (s.Outcome == SandboxOutcome.Victory || s.Outcome == SandboxOutcome.Completed))
            return LossCoral;
        return OutcomeColor(s.Outcome);
    }

    internal static Color SeverityColorForSummary(SandboxRunSummary s)
    {
        if (s.IsCancelledEffective)
            return MutedGray;
        if (s.Outcome == SandboxOutcome.Defeat)
            return LossRed;
        if (s.HasStolenCards)
            return LossCoral;
        if (s.NetHpDelta > 0)
            return HealAqua;
        if (s.NetHpDelta == 0)
            return WinGreen;

        int lost = -s.NetHpDelta;
        double fracLost = s.StartHp > 0 ? lost / (double)s.StartHp : 1.0;
        if (fracLost <= 0.15 && lost <= 8)
            return WarnAmber;
        if (fracLost <= 0.35 && lost <= 22)
            return LossCoral;
        return LossRed;
    }

    internal static Color SeverityColorForDamageValue(double hpLost)
    {
        if (hpLost <= 0.01)
            return WinGreen;
        if (hpLost <= 8.0)
            return WarnAmber;
        if (hpLost <= 22.0)
            return LossCoral;
        return LossRed;
    }

    internal static string FormatSignedInt(int value) => value == 0
        ? "0"
        : (value > 0 ? "+" + value.ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture));

    internal static string FormatCompactNumber(double value)
    {
        double rounded = Math.Round(value, 1, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded - Math.Round(rounded)) < 0.05)
            return Math.Round(rounded).ToString("0", CultureInfo.InvariantCulture);
        return rounded.ToString("0.0", CultureInfo.InvariantCulture);
    }

    internal static Label MakeCellLabel(
        string text,
        float width,
        bool expand,
        HorizontalAlignment align,
        Color color,
        int fontSize = 13)
    {
        var lbl = new Label
        {
            Text = text,
            HorizontalAlignment = align,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            ClipText = true,
            SizeFlagsHorizontal = expand ? Control.SizeFlags.ExpandFill : Control.SizeFlags.ShrinkBegin,
            CustomMinimumSize = new Vector2(width, 22f),
        };
        ApplyLabelStyle(lbl, fontSize, color);
        return lbl;
    }

    internal static Control MakeDecimalAlignedCell(
        string text,
        float intWidth,
        float tailWidth,
        Color color,
        int fontSize = 13,
        float height = 22f)
    {
        (string intPart, string tailPart) = TrialTableLogic.SplitDecimalParts(text);
        var box = new HBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
            CustomMinimumSize = new Vector2(intWidth + tailWidth, height),
        };
        box.AddThemeConstantOverride("separation", 0);

        var left = new Label
        {
            Text = intPart,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ClipText = true,
            CustomMinimumSize = new Vector2(intWidth, height),
        };
        ApplyLabelStyle(left, fontSize, color);
        box.AddChild(left);

        var right = new Label
        {
            Text = tailPart,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ClipText = true,
            CustomMinimumSize = new Vector2(tailWidth, height),
        };
        ApplyLabelStyle(right, fontSize, color);
        box.AddChild(right);
        return box;
    }

    internal static void ComputeUpperRightDockBounds(NGlobalUi globalUi, out float topY, out float rightEdge, out Vector2 vp)
    {
        vp = globalUi.GetViewportRect().Size;
        if (vp.X <= 0f || vp.Y <= 0f)
            vp = new Vector2(1920f, 1080f);

        topY = 82f;
        if (globalUi.TopBar != null && GodotObject.IsInstanceValid(globalUi.TopBar))
        {
            float stripBottom = 0f;
            foreach (Control? part in new Control?[] { globalUi.TopBar.LeftContainer, globalUi.TopBar.RightContainer })
            {
                if (part == null || !GodotObject.IsInstanceValid(part))
                    continue;
                Rect2 pr = part.GetGlobalRect();
                if (pr.Size.Y > 4f && pr.End.Y < vp.Y * 0.4f)
                    stripBottom = Math.Max(stripBottom, pr.End.Y);
            }
            if (stripBottom > 10f)
                topY = Math.Max(82f, stripBottom + 6f);
        }

        (bool found, float leftmostX) = globalUi.DebugInfo != null && GodotObject.IsInstanceValid(globalUi.DebugInfo)
            ? FindLeftmostDebugTextX(globalUi.DebugInfo, vp.X, topY)
            : (false, vp.X - 220f);

        rightEdge = found
            ? Math.Clamp(leftmostX - 14f, Math.Min(vp.X - 16f, 440f), vp.X - 185f)
            : Math.Clamp(vp.X - 235f, Math.Min(vp.X - 16f, 440f), vp.X - 16f);
    }

    private static (bool found, float leftmostX) FindLeftmostDebugTextX(Node root, float vpX, float topY)
    {
        bool found = false;
        float minX = vpX - 185f;
        void Walk(Node node)
        {
            if (!GodotObject.IsInstanceValid(node))
                return;
            if (node is Control ctrl)
            {
                if (!ctrl.IsVisibleInTree())
                    return;

                Rect2 cr = ctrl.GetGlobalRect();
                if (cr.Size.X > 1f && cr.Size.Y > 1f && cr.End.X > vpX * 0.55f && cr.Position.Y < topY + 180f)
                {
                    if (ctrl is Label lbl && !string.IsNullOrWhiteSpace(lbl.Text))
                    {
                        float candidateX = cr.Position.X;
                        if (lbl.HorizontalAlignment == HorizontalAlignment.Right)
                        {
                            Font? f = lbl.GetThemeFont("font");
                            int fsz = lbl.GetThemeFontSize("font_size");
                            float maxLineW = 0f;
                            if (f != null && fsz > 0)
                            {
                                foreach (string line in lbl.Text.Split('\n'))
                                    maxLineW = Math.Max(maxLineW, f.GetStringSize(line, HorizontalAlignment.Left, -1, fsz).X);
                            }
                            if (maxLineW > 1f)
                                candidateX = Math.Max(cr.Position.X, cr.End.X - maxLineW - 8f);
                        }
                        if (candidateX > vpX * 0.55f)
                        {
                            found = true;
                            minX = Math.Min(minX, candidateX);
                        }
                    }
                    else if (ctrl is RichTextLabel rtl && !string.IsNullOrWhiteSpace(rtl.Text))
                    {
                        float contentW = rtl.GetContentWidth();
                        float candidateX = contentW > 1f ? Math.Max(cr.Position.X, cr.End.X - contentW - 8f) : cr.Position.X;
                        if (candidateX > vpX * 0.55f)
                        {
                            found = true;
                            minX = Math.Min(minX, candidateX);
                        }
                    }
                }
            }
            foreach (Node ch in node.GetChildren())
                Walk(ch);
        }
        Walk(root);
        return (found, minX);
    }
}

/// <summary>
/// Compact KPI strip + horizontal outcome dot-plot showing trial record, HP loss min/median/max
/// spread, turn range, and potion consumption at a glance.
/// </summary>
internal sealed partial class NOutcomeRangeStrip : PanelContainer
{
    private readonly Label _recordLabel;
    private readonly Label _hpRangeLabel;
    private readonly Label _turnsLabel;
    private readonly Label _potionsLabel;
    private readonly Label _stolenLabel;
    private readonly OutcomeDotPlot _dotPlot;

    internal NOutcomeRangeStrip()
    {
        Name = "TrainModeOutcomeRangeStrip";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Visible = false;
        AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.CardBg, TrainModeStyle.CardBorder, borderWidth: 1, radius: 6, padH: 10, padV: 7));

        var vbox = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 5);
        AddChild(vbox);

        var kpiRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        kpiRow.AddThemeConstantOverride("separation", 12);
        vbox.AddChild(kpiRow);

        _recordLabel = CreateKpiLabel(expand: false);
        _hpRangeLabel = CreateKpiLabel(expand: true);
        _turnsLabel = CreateKpiLabel(expand: false);
        _potionsLabel = CreateKpiLabel(expand: false);
        _stolenLabel = CreateKpiLabel(expand: false);
        _stolenLabel.Visible = false;

        kpiRow.AddChild(_recordLabel);
        kpiRow.AddChild(_hpRangeLabel);
        kpiRow.AddChild(_turnsLabel);
        kpiRow.AddChild(_potionsLabel);
        kpiRow.AddChild(_stolenLabel);

        _dotPlot = new OutcomeDotPlot
        {
            CustomMinimumSize = new Vector2(0f, 38f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        vbox.AddChild(_dotPlot);
    }

    internal void UpdateHistory(
        IReadOnlyList<SandboxRunSummary> history,
        OutcomeRangeStats stats,
        SandboxRunSummary? realOverlay = null,
        SandboxRunSummary? highlightedTrial = null)
    {
        if (history.Count == 0 && realOverlay == null)
        {
            Visible = false;
            return;
        }
        OutcomeRangeStats effectiveStats = stats.Trials > 0 || realOverlay == null
            ? stats
            : AltSeedSession.ComputeOutcomeRangeStats(new[] { realOverlay });

        Visible = true;
        if (effectiveStats.Trials == 0)
        {
            _recordLabel.Text = $"0x · {effectiveStats.Cancelled} cancelled";
            _recordLabel.AddThemeColorOverride("font_color", TrainModeStyle.MutedGray);
            _hpRangeLabel.Text = "No active trials (all cancelled)";
            _hpRangeLabel.AddThemeColorOverride("font_color", TrainModeStyle.MutedGray);
            _turnsLabel.Text = "";
            _potionsLabel.Text = "";
            _stolenLabel.Visible = false;
            _dotPlot.Visible = false;
            return;
        }

        string rec = effectiveStats.EndedEarly > 0
            ? $"{effectiveStats.Trials}x · {effectiveStats.Wins}W/{effectiveStats.Defeats}L/{effectiveStats.EndedEarly}E"
            : $"{effectiveStats.Trials}x · {effectiveStats.Wins}W/{effectiveStats.Defeats}L";
        if (effectiveStats.Cancelled > 0)
            rec += $" ({effectiveStats.Cancelled}c)";
        _recordLabel.Text = rec;
        _recordLabel.AddThemeColorOverride("font_color",
            effectiveStats.Defeats > 0 || effectiveStats.TrialsWithStolenCards > 0
                ? TrainModeStyle.WarnAmber
                : TrainModeStyle.WinGreen);

        if (effectiveStats.BestNetHpDelta > 0)
        {
            string medTxt = TrainModeStyle.FormatCompactNumber(effectiveStats.MedianNetHpDelta);
            if (effectiveStats.MedianNetHpDelta > 0) medTxt = "+" + medTxt;
            _hpRangeLabel.Text = $"Net HP: {TrainModeStyle.FormatSignedInt(effectiveStats.WorstNetHpDelta)}..{TrainModeStyle.FormatSignedInt(effectiveStats.BestNetHpDelta)} (med {medTxt})";
            _hpRangeLabel.AddThemeColorOverride("font_color", TrainModeStyle.HealAqua);
        }
        else
        {
            _hpRangeLabel.Text = effectiveStats.MinHpLost == effectiveStats.MaxHpLost
                ? $"HP Lost: {effectiveStats.MinHpLost} (avg {effectiveStats.AvgHpLost.ToString("0.0", CultureInfo.InvariantCulture)})"
                : $"HP Lost: {effectiveStats.MinHpLost}–{effectiveStats.MaxHpLost} (med {TrainModeStyle.FormatCompactNumber(effectiveStats.MedianHpLost)}, avg {effectiveStats.AvgHpLost.ToString("0.0", CultureInfo.InvariantCulture)})";
            _hpRangeLabel.AddThemeColorOverride("font_color", TrainModeStyle.SeverityColorForDamageValue(effectiveStats.MedianHpLost));
        }

        _turnsLabel.Text = effectiveStats.MinTurns == effectiveStats.MaxTurns
            ? $"Turns: {effectiveStats.MinTurns}"
            : $"Turns: {effectiveStats.MinTurns}–{effectiveStats.MaxTurns} (avg {effectiveStats.AvgTurns.ToString("0.0", CultureInfo.InvariantCulture)})";
        _turnsLabel.AddThemeColorOverride("font_color", TrainModeStyle.LightSlate);

        _potionsLabel.Text = effectiveStats.TotalPotionsUsed == 0
            ? "Pot: 0"
            : $"Pot: {effectiveStats.TotalPotionsUsed} ({effectiveStats.TrialsUsingPotions}t)";
        _potionsLabel.AddThemeColorOverride("font_color", effectiveStats.TotalPotionsUsed > 0 ? TrainModeStyle.PotionBlue : TrainModeStyle.MutedGray);

        _stolenLabel.Visible = effectiveStats.TrialsWithStolenCards > 0;
        if (effectiveStats.TrialsWithStolenCards > 0)
        {
            _stolenLabel.Text = effectiveStats.TotalCardsStolen == 1 && effectiveStats.TrialsWithStolenCards == 1
                ? "Stolen: 1"
                : $"Stolen: {effectiveStats.TotalCardsStolen} ({effectiveStats.TrialsWithStolenCards}t)";
            _stolenLabel.AddThemeColorOverride("font_color", TrainModeStyle.LossCoral);
        }

        _dotPlot.Visible = true;
        _dotPlot.SetData(history, effectiveStats, realOverlay, highlightedTrial);
    }

    private static Label CreateKpiLabel(bool expand)
    {
        var lbl = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            TextOverrunBehavior = expand ? TextServer.OverrunBehavior.TrimEllipsis : TextServer.OverrunBehavior.NoTrimming,
            ClipText = expand,
            SizeFlagsHorizontal = expand ? SizeFlags.ExpandFill : SizeFlags.ShrinkBegin,
        };
        TrainModeStyle.ApplyLabelStyle(lbl, 13, TrainModeStyle.Cream);
        return lbl;
    }

    private sealed partial class OutcomeDotPlot : Control
    {
        private readonly List<SandboxRunSummary> _items = new();
        private OutcomeRangeStats? _stats;
        private SandboxRunSummary? _realOverlay;
        private SandboxRunSummary? _highlightedTrial;

        internal OutcomeDotPlot()
        {
            Connect(CanvasItem.SignalName.Draw, Callable.From(DrawPlot));
        }

        internal void SetData(
            IReadOnlyList<SandboxRunSummary> history,
            OutcomeRangeStats stats,
            SandboxRunSummary? realOverlay = null,
            SandboxRunSummary? highlightedTrial = null)
        {
            _items.Clear();
            foreach (SandboxRunSummary s in history)
            {
                if (!s.IsCancelledEffective)
                    _items.Add(s);
            }
            _stats = stats;
            _realOverlay = realOverlay;
            _highlightedTrial = highlightedTrial;

            int maxScale = ComputeScaleMax(_items, realOverlay);
            bool hasLatest = highlightedTrial != null && _items.Any(x => TrialTableLogic.IsSameTrial(x, highlightedTrial));
            string latestTip = hasLatest ? " | Gold ring = latest run" : "";
            string stolenTip = _items.Any(x => x.HasStolenCards)
                ? " | Amber ring = card stolen"
                : "";
            string realTip = realOverlay != null
                ? $" | Cyan diamond = REAL ({TrialTableLogic.FormatOutcome(realOverlay)}, {TrialTableLogic.FormatHpDelta(realOverlay)} HP, {realOverlay.TurnsTaken}t)"
                : "";
            TooltipText = $"Outcome spread (left = 0 HP lost, right = {maxScale} HP lost{(_items.Any(x => x.Outcome == SandboxOutcome.Defeat) ? " / Death" : "")}; gold line = median {TrainModeStyle.FormatCompactNumber(stats.MedianHpLost)}){latestTip}{stolenTip}{realTip}.";
            CustomMinimumSize = new Vector2(0f, realOverlay != null ? 50f : 38f);
            QueueRedraw();
        }

        private void DrawPlot()
        {
            float w = Size.X;
            float h = Size.Y;
            if (w <= 20f || h <= 10f || (_items.Count == 0 && _realOverlay == null) || _stats == null)
                return;

            const float leftPad = 8f;
            const float rightPad = 14f;
            float usableW = Math.Max(12f, w - leftPad - rightPad);
            float trackY = _realOverlay != null ? 24f : 13f;

            int scaleMax = ComputeScaleMax(_items, _realOverlay);
            bool anyDefeats = _items.Any(s => s.Outcome == SandboxOutcome.Defeat) || _realOverlay?.Outcome == SandboxOutcome.Defeat;

            // Base track
            DrawRect(new Rect2(leftPad, trackY - 2f, usableW, 4f), TrainModeStyle.BarTrackBg);
            DrawLine(new Vector2(leftPad, trackY - 4f), new Vector2(leftPad, trackY + 4f), TrainModeStyle.MutedGray, 1f);
            DrawLine(new Vector2(leftPad + usableW, trackY - 4f), new Vector2(leftPad + usableW, trackY + 4f), TrainModeStyle.MutedGray, 1f);

            float MapX(double hpLost)
            {
                double t = Math.Clamp(hpLost / scaleMax, 0.0, 1.0);
                return leftPad + (float)(t * usableW);
            }

            // Min-to-max spread bar
            float minX = MapX(_stats.MinHpLost);
            float maxX = MapX(_stats.MaxHpLost);
            if (maxX > minX + 1f)
            {
                Color spanColor = new(TrainModeStyle.Gold.R, TrainModeStyle.Gold.G, TrainModeStyle.Gold.B, 0.28f);
                DrawRect(new Rect2(minX, trackY - 3f, maxX - minX, 6f), spanColor);
            }

            // Median tick in STS2 gold
            float medX = MapX(_stats.MedianHpLost);
            DrawLine(new Vector2(medX, trackY - 7f), new Vector2(medX, trackY + 7f), TrainModeStyle.Gold, 2f);

            // Per-trial markers (subtle deterministic Y stagger when X values cluster)
            var bucketCounts = new Dictionary<int, int>();
            Vector2? latestPos = null;
            for (int i = 0; i < _items.Count; i++)
            {
                SandboxRunSummary s = _items[i];
                bool defeat = s.Outcome == SandboxOutcome.Defeat;
                int hpLost = defeat ? scaleMax : Math.Max(0, -s.NetHpDelta);
                float cx = defeat ? leftPad + usableW : MapX(hpLost);
                int bucket = (int)MathF.Round(cx / 6f);
                int stack = bucketCounts.GetValueOrDefault(bucket);
                bucketCounts[bucket] = stack + 1;

                float dy = stack == 0 ? 0f : (((stack & 1) == 1 ? -1f : 1f) * Math.Min(4.5f, ((stack + 1) / 2) * 2.5f));
                float cy = trackY + dy;

                if (TrialTableLogic.IsSameTrial(s, _highlightedTrial))
                    latestPos = new Vector2(cx, cy);

                if (defeat)
                {
                    DrawLine(new Vector2(cx - 3.5f, cy - 3.5f), new Vector2(cx + 3.5f, cy + 3.5f), TrainModeStyle.LossRed, 2f);
                    DrawLine(new Vector2(cx - 3.5f, cy + 3.5f), new Vector2(cx + 3.5f, cy - 3.5f), TrainModeStyle.LossRed, 2f);
                }
                else if (s.Outcome == SandboxOutcome.EndedEarly)
                {
                    DrawCircle(new Vector2(cx, cy), 4f, TrainModeStyle.CardBg);
                    DrawArc(new Vector2(cx, cy), 4f, 0f, Mathf.Tau, 16, TrainModeStyle.WarnAmber, 1.6f, antialiased: true);
                }
                else
                {
                    Color dotColor = TrainModeStyle.SeverityColorForSummary(s);
                    DrawCircle(new Vector2(cx, cy), 4.2f, dotColor);
                    DrawArc(new Vector2(cx, cy), 4.2f, 0f, Mathf.Tau, 16, TrainModeStyle.CardBg, 1f, antialiased: true);
                    if (s.HasStolenCards)
                        DrawArc(new Vector2(cx, cy), 5.8f, 0f, Mathf.Tau, 16, TrainModeStyle.WarnAmber, 1.4f, antialiased: true);
                }
            }

            if (latestPos.HasValue)
            {
                DrawArc(latestPos.Value, 7.2f, 0f, Mathf.Tau, 24, TrainModeStyle.Gold, 1.9f, antialiased: true);
                DrawArc(latestPos.Value, 5.2f, 0f, Mathf.Tau, 20, new Color(1f, 0.98f, 0.85f, 0.85f), 1f, antialiased: true);
            }

            Font? font = TrainModeStyle.Font ?? GetThemeDefaultFont();
            if (_realOverlay != null)
            {
                bool rDefeat = _realOverlay.Outcome == SandboxOutcome.Defeat;
                int rHpLost = rDefeat ? scaleMax : Math.Max(0, -_realOverlay.NetHpDelta);
                float rx = rDefeat ? leftPad + usableW : MapX(rHpLost);
                float ry = trackY;
                var diamond = new Vector2[]
                {
                    new(rx, ry - 6f),
                    new(rx + 6f, ry),
                    new(rx, ry + 6f),
                    new(rx - 6f, ry),
                };
                DrawColoredPolygon(diamond, TrainModeStyle.HealAqua);
                DrawPolyline(new[] { diamond[0], diamond[1], diamond[2], diamond[3], diamond[0] },
                    new Color(0.03f, 0.08f, 0.14f), 1.6f, antialiased: true);
                if (font != null)
                {
                    float realW = font.GetStringSize("REAL", HorizontalAlignment.Left, -1, 10).X;
                    float tagX = Math.Clamp(rx - realW * 0.5f, leftPad, Math.Max(leftPad, leftPad + usableW - realW));
                    DrawString(font, new Vector2(tagX, 10f), "REAL", HorizontalAlignment.Left, -1, 10, TrainModeStyle.HealAqua);
                }
            }

            // Axis micro-labels below track
            if (font != null && w > 180f)
            {
                float textY = h - 2f;
                DrawString(font, new Vector2(leftPad, textY), "0 dmg", HorizontalAlignment.Left, -1, 10, TrainModeStyle.MutedGray);
                string rightLbl = anyDefeats ? $"Death ({scaleMax})" : $"-{scaleMax}";
                float rw = font.GetStringSize(rightLbl, HorizontalAlignment.Left, -1, 10).X;
                DrawString(font, new Vector2(Math.Max(leftPad + 50f, leftPad + usableW - rw), textY), rightLbl, HorizontalAlignment.Left, -1, 10, TrainModeStyle.MutedGray);
            }
        }

        private static int ComputeScaleMax(IReadOnlyList<SandboxRunSummary> history, SandboxRunSummary? realOverlay)
        {
            int maxLost = 10;
            foreach (SandboxRunSummary s in history)
            {
                maxLost = Math.Max(maxLost, Math.Max(0, -s.NetHpDelta));
                if (s.Outcome == SandboxOutcome.Defeat)
                    maxLost = Math.Max(maxLost, s.StartHp);
            }
            if (realOverlay != null)
            {
                maxLost = Math.Max(maxLost, Math.Max(0, -realOverlay.NetHpDelta));
                if (realOverlay.Outcome == SandboxOutcome.Defeat)
                    maxLost = Math.Max(maxLost, realOverlay.StartHp);
            }
            return maxLost;
        }
    }
}

/// <summary>
/// Combined horizontal HP bar showing remaining HP fill plus a vivid overlay of HP lost
/// (or aqua heal segment), with aligned End HP and delta numbers overlaid cleanly inside.
/// </summary>
internal sealed partial class HpOutcomeBarCell : Control
{
    private readonly SandboxRunSummary _summary;
    private readonly Color _deltaColor;

    internal HpOutcomeBarCell(SandboxRunSummary summary, float width, float height = 22f)
    {
        _summary = summary;
        _deltaColor = TrainModeStyle.SeverityColorForSummary(summary);

        MouseFilter = MouseFilterEnum.Ignore;
        SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        CustomMinimumSize = new Vector2(width, height);
        Size = CustomMinimumSize;

        var row = new HBoxContainer
        {
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
            OffsetLeft = 6f,
            OffsetRight = -6f,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        row.AddThemeConstantOverride("separation", 4);
        AddChild(row);

        bool cancelled = summary.IsCancelledEffective;
        Color endColor = cancelled
            ? TrainModeStyle.MutedGray
            : (summary.Outcome == SandboxOutcome.Defeat ? TrainModeStyle.LossRed : TrainModeStyle.Cream);
        var endLbl = new Label
        {
            Text = TrialTableLogic.FormatEndHp(summary),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipText = true,
        };
        TrainModeStyle.ApplyLabelStyle(endLbl, 12, endColor);
        row.AddChild(endLbl);

        string deltaStr = summary.NetHpDelta == 0 ? "0" : TrialTableLogic.FormatHpDelta(summary);
        var deltaLbl = new Label
        {
            Text = deltaStr,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            CustomMinimumSize = new Vector2(36f, height),
            ClipText = true,
        };
        TrainModeStyle.ApplyLabelStyle(deltaLbl, 12, cancelled ? TrainModeStyle.MutedGray : _deltaColor);
        row.AddChild(deltaLbl);

        Connect(CanvasItem.SignalName.Draw, Callable.From(DrawBar));
    }

    private void DrawBar()
    {
        float w = Size.X;
        float h = Size.Y;
        if (w <= 6f || h <= 4f)
            return;

        float barX = 1f;
        float barY = 2f;
        float barW = Math.Max(4f, w - 2f);
        float barH = Math.Max(4f, h - 4f);

        // Full Max-HP track
        DrawRect(new Rect2(barX, barY, barW, barH), new Color(0.08f, 0.10f, 0.16f, 0.95f));

        int maxHp = Math.Max(1, Math.Max(_summary.EndMaxHp, _summary.StartMaxHp));
        float startFrac = Math.Clamp(_summary.StartHp / (float)maxHp, 0f, 1f);
        float endFrac = Math.Clamp(_summary.EndHpFinal / (float)maxHp, 0f, 1f);

        if (_summary.IsCancelledEffective)
        {
            if (endFrac > 0f)
                DrawRect(new Rect2(barX, barY, barW * endFrac, barH), new Color(0.32f, 0.36f, 0.44f, 0.25f));
            DrawRect(new Rect2(barX, barY, barW, barH), new Color(0.24f, 0.28f, 0.36f, 0.6f), filled: false, width: 1f);
            return;
        }

        if (_summary.NetHpDelta > 0)
        {
            // Base HP before combat + aqua healed overlay
            if (startFrac > 0f)
                DrawRect(new Rect2(barX, barY, barW * startFrac, barH), new Color(0.22f, 0.56f, 0.38f, 0.48f));
            float healW = Math.Max(2f, barW * (endFrac - startFrac));
            DrawRect(new Rect2(barX + barW * startFrac, barY, healW, barH),
                new Color(TrainModeStyle.HealAqua.R, TrainModeStyle.HealAqua.G, TrainModeStyle.HealAqua.B, 0.46f));
        }
        else
        {
            // Remaining HP fill
            if (endFrac > 0f)
            {
                Color hpFill = _summary.HasStolenCards
                    ? new Color(0.60f, 0.38f, 0.22f, 0.46f)
                    : new Color(0.20f, 0.54f, 0.36f, 0.48f);
                DrawRect(new Rect2(barX, barY, barW * endFrac, barH), hpFill);
            }

            // Lost HP overlay segment (from EndHp to StartHp)
            if (startFrac > endFrac)
            {
                float lossX = barX + barW * endFrac;
                float lossW = Math.Max(2f, barW * (startFrac - endFrac));
                Color lossColor = _summary.Outcome == SandboxOutcome.Defeat
                    ? new Color(TrainModeStyle.LossRed.R, TrainModeStyle.LossRed.G, TrainModeStyle.LossRed.B, 0.52f)
                    : new Color(TrainModeStyle.LossCoral.R, TrainModeStyle.LossCoral.G, TrainModeStyle.LossCoral.B, 0.62f);
                DrawRect(new Rect2(lossX, barY, lossW, barH), lossColor);
                // Crisp marker at EndHp boundary
                if (endFrac > 0f)
                    DrawLine(new Vector2(lossX, barY), new Vector2(lossX, barY + barH),
                        new Color(TrainModeStyle.LossRed.R, TrainModeStyle.LossRed.G, TrainModeStyle.LossRed.B, 0.9f), 1.5f);
            }
            else if (_summary.NetHpDelta == 0 && endFrac > 0f)
            {
                // Clean 0-damage clear tick at current HP edge
                float edgeX = barX + barW * endFrac;
                DrawLine(new Vector2(edgeX, barY + 1f), new Vector2(edgeX, barY + barH - 1f),
                    new Color(TrainModeStyle.WinGreen.R, TrainModeStyle.WinGreen.G, TrainModeStyle.WinGreen.B, 0.85f), 2f);
            }
        }

        // Subtle border around HP track
        Color border = _summary.Outcome == SandboxOutcome.Defeat
            ? new Color(TrainModeStyle.LossRed.R, TrainModeStyle.LossRed.G, TrainModeStyle.LossRed.B, 0.55f)
            : new Color(0.24f, 0.32f, 0.44f, 0.7f);
        DrawRect(new Rect2(barX, barY, barW, barH), border, filled: false, width: 1f);
    }
}

/// <summary>
/// Compact cross-run match scope toggle strip: Session (current overlay) vs Exact State.
/// </summary>
internal sealed partial class NMatchScopeBar : HBoxContainer
{
    private readonly Button _sessionBtn;
    private readonly Button _exactBtn;

    internal StateMatchScope ActiveScope { get; private set; } = StateMatchScope.CurrentSession;
    internal event Action<StateMatchScope>? ScopeChanged;

    internal NMatchScopeBar(bool compact = false)
    {
        Name = "TrainModeMatchScopeBar";
        SizeFlagsHorizontal = compact ? SizeFlags.ShrinkEnd : SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 6);

        _sessionBtn = BuildScopeButton("TrainModeScopeSession", "Session (0)", StateMatchScope.CurrentSession,
            "Show only trials run in this current window.", compact);
        _exactBtn = BuildScopeButton("TrainModeScopeExact", "Exact (0)", StateMatchScope.ExactState,
            "Include real and simulated trials from prior runs matching this exact combat state (version, character, asc, HP/MaxHP, deck, relics, potions).", compact);

        AddChild(_sessionBtn);
        AddChild(_exactBtn);
        RefreshStyles();
    }

    internal void SetActiveScope(StateMatchScope scope, bool emitEvent = false)
    {
        if (scope == StateMatchScope.SameLoadoutWithinHp)
            scope = StateMatchScope.ExactState;
        if (ActiveScope == scope)
        {
            RefreshStyles();
            return;
        }
        ActiveScope = scope;
        RefreshStyles();
        if (emitEvent)
            ScopeChanged?.Invoke(scope);
    }

    internal void UpdateCounts(int sessionCount, int exactCount, int _ = 0)
    {
        _sessionBtn.Text = $"Session ({sessionCount.ToString(CultureInfo.InvariantCulture)})";
        _exactBtn.Text = $"Exact ({exactCount.ToString(CultureInfo.InvariantCulture)})";
    }

    private Button BuildScopeButton(string name, string label, StateMatchScope scope, string tip, bool compact)
    {
        var btn = new Button
        {
            Name = name,
            Text = label,
            ToggleMode = true,
            FocusMode = FocusModeEnum.None,
            SizeFlagsHorizontal = compact ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(compact ? 86f : 0f, 24f),
            TooltipText = tip,
        };
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            if (ActiveScope != scope)
            {
                ActiveScope = scope;
                RefreshStyles();
                ScopeChanged?.Invoke(scope);
            }
            else
            {
                btn.ButtonPressed = true;
            }
        }));
        return btn;
    }

    private void RefreshStyles()
    {
        ApplyButtonVisual(_sessionBtn, ActiveScope == StateMatchScope.CurrentSession);
        ApplyButtonVisual(_exactBtn, ActiveScope == StateMatchScope.ExactState);
    }

    private static void ApplyButtonVisual(Button btn, bool active)
    {
        btn.ButtonPressed = active;
        Color bg = active ? new Color("262112") : TrainModeStyle.RowEvenBg;
        Color hoverBg = active ? new Color("312B18") : TrainModeStyle.RowHoverBg;
        Color border = active ? TrainModeStyle.Gold : TrainModeStyle.CardBorder;
        Color text = active ? TrainModeStyle.Gold : TrainModeStyle.LightSlate;

        btn.AddThemeStyleboxOverride("normal", TrainModeStyle.MakeFlatBox(bg, border, 1, 4, 8, 2));
        btn.AddThemeStyleboxOverride("hover", TrainModeStyle.MakeFlatBox(hoverBg, border, 1, 4, 8, 2));
        btn.AddThemeStyleboxOverride("pressed", TrainModeStyle.MakeFlatBox(bg, border, 1, 4, 8, 2));
        btn.AddThemeStyleboxOverride("focus", TrainModeStyle.MakeFlatBox(bg, border, 1, 4, 8, 2));
        TrainModeStyle.ApplyButtonTextStyle(btn, 12, text, TrainModeStyle.Cream);
    }
}

/// <summary>
/// Compact per-target summary table comparing candidate choices side-by-side (`1x`, `W/L`, Avg, Range, Turns).
/// </summary>
internal sealed partial class NComparisonSummaryTable : PanelContainer
{
    private readonly VBoxContainer _rowsBox;

    internal NComparisonSummaryTable()
    {
        Name = "TrainModeWhatIfComparisonTable";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Visible = false;
        AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.CardBg, TrainModeStyle.CardBorder, borderWidth: 1, radius: 6, padH: 6, padV: 5));

        var vbox = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 3);
        AddChild(vbox);

        var headerPad = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        headerPad.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.HeaderBg, TrainModeStyle.CardBorder, borderWidth: 0, radius: 3, padH: 4, padV: 2));
        vbox.AddChild(headerPad);

        var header = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        header.AddThemeConstantOverride("separation", 6);
        header.AddChild(TrainModeStyle.MakeCellLabel("Choice", 110f, true, HorizontalAlignment.Left, TrainModeStyle.MutedGray, 12));
        header.AddChild(TrainModeStyle.MakeCellLabel("N", 30f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
        header.AddChild(TrainModeStyle.MakeCellLabel("W/L", 44f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
        header.AddChild(TrainModeStyle.MakeCellLabel("Avg", 48f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
        header.AddChild(TrainModeStyle.MakeCellLabel("Range", 72f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
        header.AddChild(TrainModeStyle.MakeCellLabel("Turns", 42f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
        headerPad.AddChild(header);

        _rowsBox = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _rowsBox.AddThemeConstantOverride("separation", 2);
        vbox.AddChild(_rowsBox);
    }

    internal void UpdateGroups(IReadOnlyList<SandboxRunSummary> trials, SandboxRunSummary? highlightedTrial = null)
    {
        foreach (Node ch in _rowsBox.GetChildren())
        {
            _rowsBox.RemoveChild(ch);
            ch.QueueFree();
        }

        if (trials.Count == 0)
        {
            Visible = false;
            return;
        }

        Visible = true;
        Dictionary<string, CandidateDisplayInfo> displayMap = TrialTableLogic.BuildCandidateDisplayMap(trials);
        var groups = trials.GroupBy(h => h.CandidateLabel, StringComparer.Ordinal).ToList();
        bool showColorMarkers = groups.Count > 1;
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            List<SandboxRunSummary> items = g.ToList();
            OutcomeRangeStats st = AltSeedSession.ComputeOutcomeRangeStats(items);
            CandidateDisplayInfo info = displayMap.TryGetValue(g.Key, out CandidateDisplayInfo? found)
                ? found
                : new CandidateDisplayInfo(g.Key, g.Key, null, -1, false, g.Key.StartsWith("REAL", StringComparison.Ordinal));

            bool isRealRow = info.IsReal;
            bool isLatestGroup = highlightedTrial != null && items.Any(x => TrialTableLogic.IsSameTrial(x, highlightedTrial));
            string badgePrefix = !string.IsNullOrEmpty(info.BadgeTag) ? $"[{info.BadgeTag}] " : "";
            string latestNote = isLatestGroup ? " (includes latest run)" : "";
            string stolenTipPart = st.TrialsWithStolenCards > 0 ? $", {st.TrialsWithStolenCards} with stolen card(s)" : "";
            string cancTipPart = st.Cancelled > 0 ? $", {st.Cancelled} cancelled" : "";
            string rowTip = st.Trials > 0
                ? $"{badgePrefix}{g.Key}{latestNote}\n{st.Trials} trial(s), HP lost {st.MinHpLost}–{st.MaxHpLost} (med {TrainModeStyle.FormatCompactNumber(st.MedianHpLost)}, avg {st.AvgHpLost.ToString("0.0", CultureInfo.InvariantCulture)}){stolenTipPart}{cancTipPart}"
                : $"{badgePrefix}{g.Key}{latestNote}\n0 active trial(s){cancTipPart}";
            var rowPanel = new PanelContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0f, 24f),
                MouseFilter = MouseFilterEnum.Stop,
                TooltipText = rowTip,
            };

            Color bg = isRealRow
                ? new Color("102630")
                : (isLatestGroup ? TrainModeStyle.LatestRowBg : ((i & 1) == 1 ? TrainModeStyle.RowOddBg : TrainModeStyle.RowEvenBg));
            StyleBoxFlat panelBox = TrainModeStyle.MakeFlatBox(
                bg,
                isRealRow ? TrainModeStyle.HealAqua : (isLatestGroup ? TrainModeStyle.Gold : Colors.Transparent),
                borderWidth: (isRealRow || isLatestGroup) ? 1 : 0,
                radius: 3,
                padH: 4,
                padV: 2);
            if (isLatestGroup && !isRealRow)
                panelBox.BorderWidthLeft = 3;
            rowPanel.AddThemeStyleboxOverride("panel", panelBox);

            var hbox = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            hbox.AddThemeConstantOverride("separation", 6);
            rowPanel.AddChild(hbox);

            if (st.Trials == 0)
            {
                hbox.AddChild(TrainModeStyle.MakeCandidateCell(info, 110f, true, dimmed: true, showColorMarker: showColorMarkers, fontSize: 12));
                hbox.AddChild(TrainModeStyle.MakeCellLabel($"0x", 30f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
                hbox.AddChild(TrainModeStyle.MakeCellLabel("—", 44f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
                hbox.AddChild(TrainModeStyle.MakeCellLabel("—", 48f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
                hbox.AddChild(TrainModeStyle.MakeCellLabel("—", 72f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
                hbox.AddChild(TrainModeStyle.MakeCellLabel("—", 42f, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, 12));
                _rowsBox.AddChild(rowPanel);
                continue;
            }

            string avgStr = TrainModeStyle.FormatCompactNumber(st.AvgNetHpDelta);
            if (st.AvgNetHpDelta > 0.05) avgStr = "+" + avgStr;
            string rangeStr = st.BestNetHpDelta == st.WorstNetHpDelta
                ? TrainModeStyle.FormatSignedInt(st.BestNetHpDelta)
                : $"{TrainModeStyle.FormatSignedInt(st.BestNetHpDelta)}..{TrainModeStyle.FormatSignedInt(st.WorstNetHpDelta)}";
            string wlText = st.TrialsWithStolenCards > 0
                ? $"{st.Wins}/{st.Defeats} ({st.TrialsWithStolenCards}s)"
                : $"{st.Wins}/{st.Defeats}";
            Color wlColor = st.Defeats > 0 || st.TrialsWithStolenCards > 0
                ? TrainModeStyle.WarnAmber
                : TrainModeStyle.WinGreen;

            hbox.AddChild(TrainModeStyle.MakeCandidateCell(info, 110f, true, dimmed: false, showColorMarker: showColorMarkers, fontSize: 12));
            hbox.AddChild(TrainModeStyle.MakeCellLabel($"{st.Trials}x", 30f, false, HorizontalAlignment.Right, TrainModeStyle.Gold, 12));
            hbox.AddChild(TrainModeStyle.MakeCellLabel(wlText, 44f, false, HorizontalAlignment.Right, wlColor, 12));
            hbox.AddChild(TrainModeStyle.MakeDecimalAlignedCell(avgStr, 30f, 18f, TrainModeStyle.SeverityColorForDamageValue(st.AvgHpLost), 12, 22f));
            hbox.AddChild(TrainModeStyle.MakeCellLabel(rangeStr, 72f, false, HorizontalAlignment.Right, TrainModeStyle.LightSlate, 12));
            hbox.AddChild(TrainModeStyle.MakeDecimalAlignedCell(st.AvgTurns.ToString("0.0", CultureInfo.InvariantCulture), 24f, 18f, TrainModeStyle.LightSlate, 12, 22f));
            _rowsBox.AddChild(rowPanel);
        }
    }
}

/// <summary>
/// Sortable, vertically aligned datatable for reviewing past practice and What-If test fights.
/// </summary>
internal sealed partial class NTrialHistoryTable : VBoxContainer
{
    private readonly record struct ColumnSpec(
        TrialSortColumn? SortCol,
        string Title,
        float Width,
        bool Expand,
        HorizontalAlignment Align,
        bool IsActionColumn = false);

    private bool _showCandidateColumn;
    private readonly Dictionary<TrialSortColumn, Button> _headerButtons = new();
    private readonly HBoxContainer _headerRow;
    private readonly VBoxContainer _rowsBox;
    private readonly Action<SandboxRunSummary, bool>? _onToggleCancelled;

    private bool _showSourceColumn;
    private bool _showChangesColumn;
    private ColumnSpec[] _columns = Array.Empty<ColumnSpec>();
    private IReadOnlyList<SandboxRunSummary> _history = Array.Empty<SandboxRunSummary>();
    private SandboxRunSummary? _highlightedTrial;
    private Dictionary<string, CandidateDisplayInfo> _candidateDisplay = new(StringComparer.Ordinal);
    private TrialSortColumn _sortColumn = TrialSortColumn.TrialNumber;
    private bool _sortDescending = true;

    internal event Action<TrialSortColumn, bool>? SortChanged;
    internal (TrialSortColumn Col, bool Desc) SortState => (_sortColumn, _sortDescending);

    internal NTrialHistoryTable(
        bool showCandidateColumn,
        bool showSourceColumn = false,
        bool embedWithoutInnerScroll = false,
        string name = "TrainModeTrialHistoryTable",
        Action<SandboxRunSummary, bool>? onToggleCancelled = null)
    {
        _showCandidateColumn = showCandidateColumn;
        _showSourceColumn = showSourceColumn;
        _showChangesColumn = !showCandidateColumn;
        _onToggleCancelled = onToggleCancelled;
        Name = name;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = embedWithoutInnerScroll ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill;
        Visible = false;
        AddThemeConstantOverride("separation", 4);

        var headerPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        headerPanel.AddThemeStyleboxOverride("panel", MakeHeaderStyle());
        AddChild(headerPanel);

        _headerRow = new HBoxContainer();
        _headerRow.AddThemeConstantOverride("separation", 6);
        headerPanel.AddChild(_headerRow);

        _rowsBox = new VBoxContainer
        {
            Name = "TrialRows",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _rowsBox.AddThemeConstantOverride("separation", 2);

        if (embedWithoutInnerScroll)
        {
            AddChild(_rowsBox);
        }
        else
        {
            var scroll = new ScrollContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            };
            AddChild(scroll);
            scroll.AddChild(_rowsBox);
        }

        RebuildHeaders();
    }

    internal void SetShowSourceColumn(bool showSourceColumn)
    {
        if (_showSourceColumn == showSourceColumn)
            return;
        _showSourceColumn = showSourceColumn;
        if (!_showSourceColumn && _sortColumn == TrialSortColumn.Source)
        {
            _sortColumn = TrialSortColumn.TrialNumber;
            _sortDescending = true;
        }
        RebuildHeaders();
        RenderRows();
    }

    internal void SetShowCandidateColumn(bool showCandidateColumn)
    {
        if (_showCandidateColumn == showCandidateColumn)
            return;
        _showCandidateColumn = showCandidateColumn;
        _showChangesColumn = !_showCandidateColumn || _history.Any(s => TrialTableLogic.FormatOtherChanges(s) != "—");
        if (!_showCandidateColumn && _sortColumn == TrialSortColumn.Candidate)
        {
            _sortColumn = TrialSortColumn.TrialNumber;
            _sortDescending = true;
        }
        RebuildHeaders();
        RenderRows();
    }

    internal void SetSort(TrialSortColumn col, bool descending)
    {
        _sortColumn = col;
        _sortDescending = descending;
        RefreshHeaderVisuals();
        RenderRows();
    }

    internal void SetHistory(IReadOnlyList<SandboxRunSummary> history, SandboxRunSummary? highlightedTrial = null)
    {
        _history = history;
        _highlightedTrial = highlightedTrial;
        _candidateDisplay = TrialTableLogic.BuildCandidateDisplayMap(history);
        Visible = history.Count > 0;
        bool wantChanges = !_showCandidateColumn || history.Any(s => TrialTableLogic.FormatOtherChanges(s) != "—");
        if (wantChanges != _showChangesColumn)
        {
            _showChangesColumn = wantChanges;
            RebuildHeaders();
        }
        RenderRows();
    }

    private void RebuildHeaders()
    {
        foreach (Node ch in _headerRow.GetChildren())
        {
            _headerRow.RemoveChild(ch);
            ch.QueueFree();
        }
        _headerButtons.Clear();

        _columns = BuildColumnSpecs(_showCandidateColumn, _showSourceColumn, _showChangesColumn, _onToggleCancelled != null);
        foreach (ColumnSpec col in _columns)
        {
            if (col.SortCol is { } sortCol)
            {
                var btn = new Button
                {
                    Text = col.Title,
                    Alignment = col.Align,
                    FocusMode = FocusModeEnum.None,
                    ClipText = true,
                    SizeFlagsHorizontal = col.Expand ? SizeFlags.ExpandFill : SizeFlags.ShrinkBegin,
                    CustomMinimumSize = new Vector2(col.Width, 24f),
                    TooltipText = $"Sort by {col.Title}",
                };
                StyleHeaderButton(btn);
                btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => OnHeaderClicked(sortCol)));
                _headerRow.AddChild(btn);
                _headerButtons[sortCol] = btn;
            }
            else
            {
                Label staticHdr = TrainModeStyle.MakeCellLabel(col.Title, col.Width, col.Expand, col.Align, TrainModeStyle.MutedGray, fontSize: 12);
                _headerRow.AddChild(staticHdr);
            }
        }
        RefreshHeaderVisuals();
    }

    private static ColumnSpec[] BuildColumnSpecs(
        bool showCandidateColumn,
        bool showSourceColumn,
        bool showChangesColumn,
        bool showCancelAction)
    {
        var list = new List<ColumnSpec>(10)
        {
            new(TrialSortColumn.TrialNumber, "#", showCandidateColumn ? 30f : 34f, false, HorizontalAlignment.Right),
        };
        if (showSourceColumn)
            list.Add(new(TrialSortColumn.Source, "Src", 38f, false, HorizontalAlignment.Left));

        if (showCandidateColumn)
        {
            list.Add(new(TrialSortColumn.Candidate, "Choice", 84f, true, HorizontalAlignment.Left));
            list.Add(new(TrialSortColumn.Result, "Result", 74f, false, HorizontalAlignment.Left));
            list.Add(new(TrialSortColumn.HpLost, "HP", 132f, false, HorizontalAlignment.Left));
            list.Add(new(TrialSortColumn.EnemyHp, "Enemy HP", 62f, false, HorizontalAlignment.Right));
            list.Add(new(TrialSortColumn.Turns, "Turns", 42f, false, HorizontalAlignment.Right));
            list.Add(new(TrialSortColumn.Potions, "Potions", 64f, false, HorizontalAlignment.Left));
            if (showChangesColumn)
                list.Add(new(null, "Changes", 78f, true, HorizontalAlignment.Left));
        }
        else
        {
            list.Add(new(TrialSortColumn.Result, "Result", 82f, false, HorizontalAlignment.Left));
            list.Add(new(TrialSortColumn.HpLost, "HP", 148f, false, HorizontalAlignment.Left));
            list.Add(new(TrialSortColumn.EnemyHp, "Enemy HP", 68f, false, HorizontalAlignment.Right));
            list.Add(new(TrialSortColumn.Turns, "Turns", 46f, false, HorizontalAlignment.Right));
            list.Add(new(TrialSortColumn.Potions, "Potions", 74f, false, HorizontalAlignment.Left));
            list.Add(new(null, "Changes", 80f, true, HorizontalAlignment.Left));
        }

        if (showCancelAction)
            list.Add(new(null, "", 24f, false, HorizontalAlignment.Center, IsActionColumn: true));
        return list.ToArray();
    }

    private void OnHeaderClicked(TrialSortColumn clicked)
    {
        if (_sortColumn == clicked)
        {
            bool defaultDir = TrialTableLogic.DefaultDescending(clicked);
            if (_sortDescending == defaultDir)
            {
                _sortDescending = !defaultDir;
            }
            else
            {
                _sortColumn = TrialSortColumn.TrialNumber;
                _sortDescending = true;
            }
        }
        else
        {
            _sortColumn = clicked;
            _sortDescending = TrialTableLogic.DefaultDescending(clicked);
        }

        RefreshHeaderVisuals();
        RenderRows();
        SortChanged?.Invoke(_sortColumn, _sortDescending);
    }

    private void RefreshHeaderVisuals()
    {
        foreach (ColumnSpec col in _columns)
        {
            if (col.SortCol is not { } sortCol || !_headerButtons.TryGetValue(sortCol, out Button? btn))
                continue;
            bool active = _sortColumn == sortCol;
            string arrow = active ? (_sortDescending ? " ▼" : " ▲") : "";
            btn.Text = col.Title + arrow;
            Color fg = active ? TrainModeStyle.Gold : TrainModeStyle.MutedGray;
            TrainModeStyle.ApplyButtonTextStyle(btn, 12, fg, TrainModeStyle.Cream);
        }
    }

    private void RenderRows()
    {
        foreach (Node ch in _rowsBox.GetChildren())
        {
            _rowsBox.RemoveChild(ch);
            ch.QueueFree();
        }

        if (_history.Count == 0)
            return;

        List<IndexedTrial> sorted = TrialTableLogic.Sort(_history, _sortColumn, _sortDescending);
        for (int i = 0; i < sorted.Count; i++)
        {
            IndexedTrial row = sorted[i];
            _rowsBox.AddChild(BuildRowControl(row.TrialNumber, row.Summary, isOddRow: (i & 1) == 1));
        }
    }

    private PanelContainer BuildRowControl(int trialNum, SandboxRunSummary s, bool isOddRow)
    {
        bool isLatest = TrialTableLogic.IsSameTrial(s, _highlightedTrial);
        StyleBoxFlat normalStyle = isLatest
            ? MakeLatestRowStyle(TrainModeStyle.LatestRowBg)
            : MakeRowStyle(isOddRow ? TrainModeStyle.RowOddBg : TrainModeStyle.RowEvenBg);
        StyleBoxFlat hoverStyle = isLatest
            ? MakeLatestRowStyle(TrainModeStyle.LatestRowHoverBg)
            : MakeRowStyle(TrainModeStyle.RowHoverBg);

        var rowPanel = new PanelContainer
        {
            Name = isLatest ? "TrainModeLatestTrialRow" : $"TrainModeTrialRow_{trialNum}",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 28f),
            MouseFilter = MouseFilterEnum.Stop,
            TooltipText = TrialTableLogic.BuildRowTooltip(trialNum, s, isLatest),
        };
        rowPanel.AddThemeStyleboxOverride("panel", normalStyle);
        rowPanel.Connect(Control.SignalName.MouseEntered, Callable.From(() => rowPanel.AddThemeStyleboxOverride("panel", hoverStyle)));
        rowPanel.Connect(Control.SignalName.MouseExited, Callable.From(() => rowPanel.AddThemeStyleboxOverride("panel", normalStyle)));

        var hbox = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        hbox.AddThemeConstantOverride("separation", 6);
        rowPanel.AddChild(hbox);

        bool cancelled = s.IsCancelledEffective;
        bool showColorMarkers = _candidateDisplay.Count > 1;
        string potText = TrialTableLogic.FormatPotionDelta(s);
        Color potColor = cancelled || potText == "—"
            ? TrainModeStyle.MutedGray
            : (s.PotionsUsed.Count > 0 ? TrainModeStyle.PotionBlue : TrainModeStyle.WinGreen);

        foreach (ColumnSpec col in _columns)
        {
            if (col.IsActionColumn)
            {
                if (!s.IsReal && _onToggleCancelled != null)
                {
                    SandboxRunSummary captured = s;
                    bool nextCancelled = !cancelled;
                    var actBtn = new Button
                    {
                        Name = "TrainModeToggleCancelTrialBtn",
                        Text = cancelled ? "↺" : "×",
                        FocusMode = FocusModeEnum.None,
                        CustomMinimumSize = new Vector2(col.Width, 22f),
                        TooltipText = cancelled
                            ? "Restore cancelled trial to summary stats"
                            : "Mark trial Cancelled (exclude from summary stats)",
                    };
                    StyleHeaderButton(actBtn);
                    TrainModeStyle.ApplyButtonTextStyle(actBtn, 12,
                        cancelled ? TrainModeStyle.Gold : TrainModeStyle.MutedGray,
                        cancelled ? TrainModeStyle.Cream : TrainModeStyle.LossCoral);
                    actBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => _onToggleCancelled(captured, nextCancelled)));
                    hbox.AddChild(actBtn);
                }
                else
                {
                    hbox.AddChild(new Control
                    {
                        CustomMinimumSize = new Vector2(col.Width, 22f),
                        MouseFilter = MouseFilterEnum.Ignore,
                    });
                }
                continue;
            }

            switch (col.SortCol)
            {
                case TrialSortColumn.TrialNumber:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        $"#{trialNum.ToString(CultureInfo.InvariantCulture)}",
                        col.Width, col.Expand, col.Align,
                        isLatest ? TrainModeStyle.Gold : TrainModeStyle.MutedGray));
                    break;
                case TrialSortColumn.Source:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        TrialTableLogic.FormatSourceBadge(s),
                        col.Width, col.Expand, col.Align,
                        cancelled ? TrainModeStyle.MutedGray : (s.IsReal ? TrainModeStyle.Gold : TrainModeStyle.PotionBlue)));
                    break;
                case TrialSortColumn.Candidate:
                    CandidateDisplayInfo info = _candidateDisplay.TryGetValue(s.CandidateLabel, out CandidateDisplayInfo? found)
                        ? found
                        : new CandidateDisplayInfo(s.CandidateLabel, s.CandidateLabel, null, -1, false, s.IsReal);
                    hbox.AddChild(TrainModeStyle.MakeCandidateCell(
                        info, col.Width, col.Expand, cancelled, showColorMarker: showColorMarkers, fontSize: 13));
                    break;
                case TrialSortColumn.Result:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        TrialTableLogic.FormatOutcome(s),
                        col.Width, col.Expand, col.Align, TrainModeStyle.OutcomeColor(s)));
                    break;
                case TrialSortColumn.HpLost:
                    hbox.AddChild(new HpOutcomeBarCell(s, col.Width, height: 22f));
                    break;
                case TrialSortColumn.EndHp:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        TrialTableLogic.FormatEndHp(s),
                        col.Width, col.Expand, col.Align,
                        cancelled ? TrainModeStyle.MutedGray : (s.Outcome == SandboxOutcome.Defeat ? TrainModeStyle.LossRed : TrainModeStyle.LightSlate)));
                    break;
                case TrialSortColumn.EnemyHp:
                    string enemyHpText = TrialTableLogic.FormatEnemyHpLeft(s);
                    Color enemyHpColor = cancelled || enemyHpText == "—"
                        ? TrainModeStyle.MutedGray
                        : (s.Outcome == SandboxOutcome.Defeat ? TrainModeStyle.LossRed : TrainModeStyle.WarnAmber);
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        enemyHpText,
                        col.Width, col.Expand, col.Align, enemyHpColor));
                    break;
                case TrialSortColumn.Turns:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        s.TurnsTaken.ToString(CultureInfo.InvariantCulture),
                        col.Width, col.Expand, col.Align,
                        cancelled ? TrainModeStyle.MutedGray : TrainModeStyle.LightSlate));
                    break;
                case TrialSortColumn.Potions:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        potText,
                        col.Width, col.Expand, col.Align, potColor));
                    break;
                default:
                    string other = TrialTableLogic.FormatOtherChanges(s);
                    Color otherColor = cancelled || other == "—"
                        ? TrainModeStyle.MutedGray
                        : (s.HasStolenCards ? TrainModeStyle.LossCoral : TrainModeStyle.LightSlate);
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        other,
                        col.Width, col.Expand, col.Align, otherColor));
                    break;
            }
        }

        return rowPanel;
    }

    private static StyleBoxFlat MakeHeaderStyle() => new()
    {
        BgColor = TrainModeStyle.HeaderBg,
        BorderColor = TrainModeStyle.CardBorder,
        BorderWidthBottom = 1,
        ContentMarginLeft = 6,
        ContentMarginRight = 6,
        ContentMarginTop = 3,
        ContentMarginBottom = 3,
    };

    private static StyleBoxFlat MakeRowStyle(Color bg) => new()
    {
        BgColor = bg,
        CornerRadiusBottomLeft = 3,
        CornerRadiusBottomRight = 3,
        CornerRadiusTopLeft = 3,
        CornerRadiusTopRight = 3,
        ContentMarginLeft = 6,
        ContentMarginRight = 6,
        ContentMarginTop = 2,
        ContentMarginBottom = 2,
    };

    private static StyleBoxFlat MakeLatestRowStyle(Color bg) => new()
    {
        BgColor = bg,
        BorderColor = TrainModeStyle.Gold,
        BorderWidthLeft = 3,
        BorderWidthTop = 1,
        BorderWidthRight = 1,
        BorderWidthBottom = 1,
        CornerRadiusBottomLeft = 3,
        CornerRadiusBottomRight = 3,
        CornerRadiusTopLeft = 3,
        CornerRadiusTopRight = 3,
        ContentMarginLeft = 6,
        ContentMarginRight = 6,
        ContentMarginTop = 2,
        ContentMarginBottom = 2,
    };

    private static void StyleHeaderButton(Button btn)
    {
        static StyleBoxFlat MakeBtnBox(Color bg) => new()
        {
            BgColor = bg,
            CornerRadiusBottomLeft = 3,
            CornerRadiusBottomRight = 3,
            CornerRadiusTopLeft = 3,
            CornerRadiusTopRight = 3,
            ContentMarginLeft = 0,
            ContentMarginRight = 0,
            ContentMarginTop = 1,
            ContentMarginBottom = 1,
        };
        btn.AddThemeStyleboxOverride("normal", MakeBtnBox(Colors.Transparent));
        btn.AddThemeStyleboxOverride("hover", MakeBtnBox(TrainModeStyle.RowHoverBg));
        btn.AddThemeStyleboxOverride("pressed", MakeBtnBox(TrainModeStyle.RowOddBg));
        btn.AddThemeStyleboxOverride("focus", MakeBtnBox(Colors.Transparent));
        TrainModeStyle.ApplyButtonTextStyle(btn, 12, TrainModeStyle.MutedGray, TrainModeStyle.Cream);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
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

    private static bool _fontChecked;
    private static Font? _kreonFont;

    internal static Font? Font
    {
        get
        {
            if (!_fontChecked)
            {
                _fontChecked = true;
                try
                {
                    if (ResourceLoader.Exists("res://themes/kreon_regular_shared.tres"))
                        _kreonFont = GD.Load<Font>("res://themes/kreon_regular_shared.tres");
                }
                catch
                {
                    _kreonFont = null;
                }
            }
            return _kreonFont;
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
        _ => LightSlate,
    };

    internal static Color SeverityColorForSummary(SandboxRunSummary s)
    {
        if (s.Outcome == SandboxOutcome.Defeat)
            return LossRed;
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

        kpiRow.AddChild(_recordLabel);
        kpiRow.AddChild(_hpRangeLabel);
        kpiRow.AddChild(_turnsLabel);
        kpiRow.AddChild(_potionsLabel);

        _dotPlot = new OutcomeDotPlot
        {
            CustomMinimumSize = new Vector2(0f, 28f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        vbox.AddChild(_dotPlot);
    }

    internal void UpdateHistory(IReadOnlyList<SandboxRunSummary> history, OutcomeRangeStats stats)
    {
        if (history.Count == 0 || stats.Trials == 0)
        {
            Visible = false;
            return;
        }

        Visible = true;
        string rec = stats.EndedEarly > 0
            ? $"{stats.Trials}x · {stats.Wins}W/{stats.Defeats}L/{stats.EndedEarly}E"
            : $"{stats.Trials}x · {stats.Wins}W/{stats.Defeats}L";
        _recordLabel.Text = rec;
        _recordLabel.AddThemeColorOverride("font_color", stats.Defeats > 0 ? TrainModeStyle.WarnAmber : TrainModeStyle.WinGreen);

        if (stats.BestNetHpDelta > 0)
        {
            string medTxt = TrainModeStyle.FormatCompactNumber(stats.MedianNetHpDelta);
            if (stats.MedianNetHpDelta > 0) medTxt = "+" + medTxt;
            _hpRangeLabel.Text = $"Net HP: {TrainModeStyle.FormatSignedInt(stats.WorstNetHpDelta)}..{TrainModeStyle.FormatSignedInt(stats.BestNetHpDelta)} (med {medTxt})";
            _hpRangeLabel.AddThemeColorOverride("font_color", TrainModeStyle.HealAqua);
        }
        else
        {
            _hpRangeLabel.Text = stats.MinHpLost == stats.MaxHpLost
                ? $"HP Lost: {stats.MinHpLost} (avg {stats.AvgHpLost.ToString("0.0", CultureInfo.InvariantCulture)})"
                : $"HP Lost: {stats.MinHpLost}–{stats.MaxHpLost} (med {TrainModeStyle.FormatCompactNumber(stats.MedianHpLost)}, avg {stats.AvgHpLost.ToString("0.0", CultureInfo.InvariantCulture)})";
            _hpRangeLabel.AddThemeColorOverride("font_color", TrainModeStyle.SeverityColorForDamageValue(stats.MedianHpLost));
        }

        _turnsLabel.Text = stats.MinTurns == stats.MaxTurns
            ? $"Turns: {stats.MinTurns}"
            : $"Turns: {stats.MinTurns}–{stats.MaxTurns} (avg {stats.AvgTurns.ToString("0.0", CultureInfo.InvariantCulture)})";
        _turnsLabel.AddThemeColorOverride("font_color", TrainModeStyle.LightSlate);

        _potionsLabel.Text = stats.TotalPotionsUsed == 0
            ? "Pot: 0"
            : $"Pot: {stats.TotalPotionsUsed} ({stats.TrialsUsingPotions}t)";
        _potionsLabel.AddThemeColorOverride("font_color", stats.TotalPotionsUsed > 0 ? TrainModeStyle.PotionBlue : TrainModeStyle.MutedGray);

        _dotPlot.SetData(history, stats);
    }

    private static Label CreateKpiLabel(bool expand)
    {
        var lbl = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            ClipText = true,
            SizeFlagsHorizontal = expand ? SizeFlags.ExpandFill : SizeFlags.ShrinkBegin,
        };
        TrainModeStyle.ApplyLabelStyle(lbl, 13, TrainModeStyle.Cream);
        return lbl;
    }

    private sealed partial class OutcomeDotPlot : Control
    {
        private readonly List<SandboxRunSummary> _items = new();
        private OutcomeRangeStats? _stats;

        internal void SetData(IReadOnlyList<SandboxRunSummary> history, OutcomeRangeStats stats)
        {
            _items.Clear();
            _items.AddRange(history);
            _stats = stats;

            int maxScale = ComputeScaleMax(history);
            TooltipText = $"Outcome spread (left = 0 HP lost, right = {maxScale} HP lost{(history.Any(x => x.Outcome == SandboxOutcome.Defeat) ? " / Death" : "")}; gold line = median {TrainModeStyle.FormatCompactNumber(stats.MedianHpLost)}).";
            QueueRedraw();
        }

        public override void _Draw()
        {
            float w = Size.X;
            float h = Size.Y;
            if (w <= 20f || h <= 10f || _items.Count == 0 || _stats == null)
                return;

            const float leftPad = 8f;
            const float rightPad = 14f;
            float usableW = Math.Max(12f, w - leftPad - rightPad);
            float trackY = 10f;

            int scaleMax = ComputeScaleMax(_items);
            bool anyDefeats = _items.Any(s => s.Outcome == SandboxOutcome.Defeat);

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
                }
            }

            // Axis micro-labels below track
            Font? font = TrainModeStyle.Font ?? GetThemeDefaultFont();
            if (font != null && w > 180f)
            {
                float textY = h - 2f;
                DrawString(font, new Vector2(leftPad, textY), "0 dmg", HorizontalAlignment.Left, -1, 10, TrainModeStyle.MutedGray);
                string rightLbl = anyDefeats ? $"Death ({scaleMax})" : $"-{scaleMax}";
                float rw = font.GetStringSize(rightLbl, HorizontalAlignment.Left, -1, 10).X;
                DrawString(font, new Vector2(Math.Max(leftPad + 50f, leftPad + usableW - rw), textY), rightLbl, HorizontalAlignment.Left, -1, 10, TrainModeStyle.MutedGray);
            }
        }

        private static int ComputeScaleMax(IReadOnlyList<SandboxRunSummary> history)
        {
            int maxLost = 10;
            foreach (SandboxRunSummary s in history)
            {
                maxLost = Math.Max(maxLost, Math.Max(0, -s.NetHpDelta));
                if (s.Outcome == SandboxOutcome.Defeat)
                    maxLost = Math.Max(maxLost, s.StartHp);
            }
            return maxLost;
        }
    }
}

/// <summary>
/// Single-line cell rendering a right-aligned HP delta over a continuous translucent magnitude bar
/// without stacking values vertically.
/// </summary>
internal sealed partial class HpDeltaCell : Control
{
    private readonly SandboxRunSummary _summary;
    private readonly int _scaleMaxHp;
    private readonly Color _color;

    internal HpDeltaCell(SandboxRunSummary summary, int scaleMaxHp, float width, float height = 24f)
    {
        _summary = summary;
        _scaleMaxHp = Math.Max(1, scaleMaxHp);
        _color = TrainModeStyle.SeverityColorForSummary(summary);

        MouseFilter = MouseFilterEnum.Ignore;
        SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        CustomMinimumSize = new Vector2(width, height);
        Size = CustomMinimumSize;

        var lbl = new Label
        {
            Text = TrialTableLogic.FormatHpDelta(summary),
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
            OffsetLeft = 4f,
            OffsetRight = -6f,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            ClipText = true,
        };
        TrainModeStyle.ApplyLabelStyle(lbl, 13, _color);
        AddChild(lbl);
    }

    public override void _Draw()
    {
        float w = Size.X;
        float h = Size.Y;
        if (w <= 4f || h <= 4f)
            return;

        float barH = h - 4f;
        float barY = 2f;

        if (_summary.Outcome == SandboxOutcome.Defeat)
        {
            DrawRect(new Rect2(2f, barY, Math.Max(4f, w - 4f), barH),
                new Color(TrainModeStyle.LossRed.R, TrainModeStyle.LossRed.G, TrainModeStyle.LossRed.B, 0.28f));
            return;
        }

        if (_summary.NetHpDelta < 0)
        {
            float frac = Math.Clamp((-_summary.NetHpDelta) / (float)_scaleMaxHp, 0.08f, 1f);
            float fillW = Math.Max(4f, (w - 4f) * frac);
            DrawRect(new Rect2(w - 2f - fillW, barY, fillW, barH),
                new Color(_color.R, _color.G, _color.B, 0.24f));
            return;
        }

        if (_summary.NetHpDelta > 0)
        {
            float frac = Math.Clamp(_summary.NetHpDelta / (float)_scaleMaxHp, 0.08f, 1f);
            float fillW = Math.Max(4f, (w - 4f) * frac);
            DrawRect(new Rect2(w - 2f - fillW, barY, fillW, barH),
                new Color(TrainModeStyle.HealAqua.R, TrainModeStyle.HealAqua.G, TrainModeStyle.HealAqua.B, 0.22f));
            return;
        }

        // 0 damage: crisp 2px green marker on the right margin so clean clears stand out immediately.
        DrawRect(new Rect2(w - 4f, barY + 2f, 2f, Math.Max(4f, barH - 4f)),
            new Color(TrainModeStyle.WinGreen.R, TrainModeStyle.WinGreen.G, TrainModeStyle.WinGreen.B, 0.85f));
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
        HorizontalAlignment Align);

    private readonly bool _showCandidateColumn;
    private readonly ColumnSpec[] _columns;
    private readonly Dictionary<TrialSortColumn, Button> _headerButtons = new();
    private readonly VBoxContainer _rowsBox;

    private IReadOnlyList<SandboxRunSummary> _history = Array.Empty<SandboxRunSummary>();
    private TrialSortColumn _sortColumn = TrialSortColumn.TrialNumber;
    private bool _sortDescending = true;

    internal NTrialHistoryTable(bool showCandidateColumn, string name = "TrainModeTrialHistoryTable")
    {
        _showCandidateColumn = showCandidateColumn;
        Name = name;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        Visible = false;
        AddThemeConstantOverride("separation", 4);

        _columns = showCandidateColumn
            ? new ColumnSpec[]
            {
                new(TrialSortColumn.TrialNumber, "#", 36f, false, HorizontalAlignment.Right),
                new(TrialSortColumn.Candidate, "Choice", 110f, true, HorizontalAlignment.Left),
                new(TrialSortColumn.Result, "Result", 64f, false, HorizontalAlignment.Left),
                new(TrialSortColumn.HpLost, "HP Lost", 98f, false, HorizontalAlignment.Right),
                new(TrialSortColumn.EndHp, "End HP", 66f, false, HorizontalAlignment.Right),
                new(TrialSortColumn.Turns, "Turns", 54f, false, HorizontalAlignment.Right),
                new(TrialSortColumn.Potions, "Potions", 78f, false, HorizontalAlignment.Left),
            }
            : new ColumnSpec[]
            {
                new(TrialSortColumn.TrialNumber, "#", 36f, false, HorizontalAlignment.Right),
                new(TrialSortColumn.Result, "Result", 68f, false, HorizontalAlignment.Left),
                new(TrialSortColumn.HpLost, "HP Lost", 112f, false, HorizontalAlignment.Right),
                new(TrialSortColumn.EndHp, "End HP", 70f, false, HorizontalAlignment.Right),
                new(TrialSortColumn.Turns, "Turns", 58f, false, HorizontalAlignment.Right),
                new(TrialSortColumn.Potions, "Potions", 88f, false, HorizontalAlignment.Left),
                new(null, "Changes", 90f, true, HorizontalAlignment.Left),
            };

        var headerPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        headerPanel.AddThemeStyleboxOverride("panel", MakeHeaderStyle());
        AddChild(headerPanel);

        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 6);
        headerPanel.AddChild(headerRow);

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
                headerRow.AddChild(btn);
                _headerButtons[sortCol] = btn;
            }
            else
            {
                Label staticHdr = TrainModeStyle.MakeCellLabel(col.Title, col.Width, col.Expand, col.Align, TrainModeStyle.MutedGray, fontSize: 12);
                headerRow.AddChild(staticHdr);
            }
        }

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        AddChild(scroll);

        _rowsBox = new VBoxContainer
        {
            Name = "TrialRows",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _rowsBox.AddThemeConstantOverride("separation", 2);
        scroll.AddChild(_rowsBox);

        RefreshHeaderVisuals();
    }

    internal void SetHistory(IReadOnlyList<SandboxRunSummary> history)
    {
        _history = history;
        Visible = history.Count > 0;
        RenderRows();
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

        int maxScaleHp = 10;
        foreach (SandboxRunSummary s in _history)
        {
            maxScaleHp = Math.Max(maxScaleHp, Math.Max(0, -s.NetHpDelta));
            if (s.Outcome == SandboxOutcome.Defeat)
                maxScaleHp = Math.Max(maxScaleHp, s.StartHp);
        }

        List<IndexedTrial> sorted = TrialTableLogic.Sort(_history, _sortColumn, _sortDescending);
        for (int i = 0; i < sorted.Count; i++)
        {
            IndexedTrial row = sorted[i];
            _rowsBox.AddChild(BuildRowControl(row.TrialNumber, row.Summary, isOddRow: (i & 1) == 1, maxScaleHp));
        }
    }

    private PanelContainer BuildRowControl(int trialNum, SandboxRunSummary s, bool isOddRow, int maxScaleHp)
    {
        StyleBoxFlat normalStyle = MakeRowStyle(isOddRow ? TrainModeStyle.RowOddBg : TrainModeStyle.RowEvenBg);
        StyleBoxFlat hoverStyle = MakeRowStyle(TrainModeStyle.RowHoverBg);

        var rowPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 28f),
            MouseFilter = MouseFilterEnum.Stop,
            TooltipText = TrialTableLogic.BuildRowTooltip(trialNum, s),
        };
        rowPanel.AddThemeStyleboxOverride("panel", normalStyle);
        rowPanel.Connect(Control.SignalName.MouseEntered, Callable.From(() => rowPanel.AddThemeStyleboxOverride("panel", hoverStyle)));
        rowPanel.Connect(Control.SignalName.MouseExited, Callable.From(() => rowPanel.AddThemeStyleboxOverride("panel", normalStyle)));

        var hbox = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        hbox.AddThemeConstantOverride("separation", 6);
        rowPanel.AddChild(hbox);

        string potText = TrialTableLogic.FormatPotionDelta(s);
        Color potColor = potText == "—"
            ? TrainModeStyle.MutedGray
            : (s.PotionsUsed.Count > 0 ? TrainModeStyle.PotionBlue : TrainModeStyle.WinGreen);

        foreach (ColumnSpec col in _columns)
        {
            switch (col.SortCol)
            {
                case TrialSortColumn.TrialNumber:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        $"#{trialNum.ToString(CultureInfo.InvariantCulture)}",
                        col.Width, col.Expand, col.Align, TrainModeStyle.MutedGray));
                    break;
                case TrialSortColumn.Candidate:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        s.CandidateLabel,
                        col.Width, col.Expand, col.Align, TrainModeStyle.Cream));
                    break;
                case TrialSortColumn.Result:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        TrialTableLogic.FormatOutcome(s.Outcome),
                        col.Width, col.Expand, col.Align, TrainModeStyle.OutcomeColor(s.Outcome)));
                    break;
                case TrialSortColumn.HpLost:
                    hbox.AddChild(new HpDeltaCell(s, maxScaleHp, col.Width, height: 22f));
                    break;
                case TrialSortColumn.EndHp:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        TrialTableLogic.FormatEndHp(s),
                        col.Width, col.Expand, col.Align,
                        s.Outcome == SandboxOutcome.Defeat ? TrainModeStyle.LossRed : TrainModeStyle.LightSlate));
                    break;
                case TrialSortColumn.Turns:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        s.TurnsTaken.ToString(CultureInfo.InvariantCulture),
                        col.Width, col.Expand, col.Align, TrainModeStyle.LightSlate));
                    break;
                case TrialSortColumn.Potions:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        potText,
                        col.Width, col.Expand, col.Align, potColor));
                    break;
                default:
                    string other = TrialTableLogic.FormatOtherChanges(s);
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        other,
                        col.Width, col.Expand, col.Align,
                        other == "—" ? TrainModeStyle.MutedGray : TrainModeStyle.LightSlate));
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

    private static void StyleHeaderButton(Button btn)
    {
        static StyleBoxFlat MakeBtnBox(Color bg) => new()
        {
            BgColor = bg,
            CornerRadiusBottomLeft = 3,
            CornerRadiusBottomRight = 3,
            CornerRadiusTopLeft = 3,
            CornerRadiusTopRight = 3,
            ContentMarginLeft = 3,
            ContentMarginRight = 3,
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

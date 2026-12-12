using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using TrainMode.UI;

namespace TrainMode.MapPredictor;

/// <summary>
/// Non-interactive floating HUD card attached to NMapScreen that displays ex-seed room-type
/// and encounter/event probabilities — with live in-game enemy visuals — for any hovered map
/// node in both Classic Map and FlatMap.
/// </summary>
internal sealed partial class NMapNodePredictorPanel : Panel
{
    private const float PanelWidth = 470f;
    private const float MinPanelHeight = 156f;
    private const float MaxPanelHeight = 680f;
    private const float TopSafeMargin = 96f;
    private const float BottomSafeMargin = 96f;
    private const float SidePadding = 18f;

    private readonly Label _titleLabel;
    private readonly RichTextLabel _summaryLabel;
    private readonly VBoxContainer _sectionsBox;
    private readonly StyleBoxFlat _portraitStyle;
    private MapCoord? _activeCoord;

    public NMapNodePredictorPanel()
    {
        Name = "TrainModeMapPredictorPanel";
        MouseFilter = MouseFilterEnum.Ignore;
        Visible = false;
        ZIndex = 60;
        ClipContents = true;
        AnchorLeft = 0f;
        AnchorTop = 0f;
        AnchorRight = 0f;
        AnchorBottom = 0f;
        CustomMinimumSize = new Vector2(PanelWidth, MinPanelHeight);
        Size = new Vector2(PanelWidth, MinPanelHeight);

        var style = new StyleBoxFlat
        {
            BgColor = TrainModeStyle.FrameBg,
            BorderColor = TrainModeStyle.FrameBorder,
            CornerRadiusTopLeft = 8,
            CornerRadiusTopRight = 8,
            CornerRadiusBottomLeft = 8,
            CornerRadiusBottomRight = 8,
            BorderWidthLeft = 2,
            BorderWidthTop = 2,
            BorderWidthRight = 2,
            BorderWidthBottom = 2,
        };
        AddThemeStyleboxOverride("panel", style);

        _portraitStyle = new StyleBoxFlat
        {
            BgColor = TrainModeStyle.CardBg,
            BorderColor = TrainModeStyle.CardBorder,
            CornerRadiusTopLeft = 5,
            CornerRadiusTopRight = 5,
            CornerRadiusBottomLeft = 5,
            CornerRadiusBottomRight = 5,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
        };

        var margin = new MarginContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f,
        };
        margin.AddThemeConstantOverride("margin_left", 14);
        margin.AddThemeConstantOverride("margin_right", 14);
        margin.AddThemeConstantOverride("margin_top", 12);
        margin.AddThemeConstantOverride("margin_bottom", 12);
        AddChild(margin);

        var vbox = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        vbox.AddThemeConstantOverride("separation", 6);
        margin.AddChild(vbox);

        _titleLabel = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            Text = "Room odds",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(PanelWidth - 32f, 0f),
        };
        TrainModeStyle.ApplyLabelStyle(_titleLabel, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Gold, bold: true, titleFont: true);
        vbox.AddChild(_titleLabel);

        _summaryLabel = new RichTextLabel
        {
            MouseFilter = MouseFilterEnum.Ignore,
            FitContent = true,
            ScrollActive = false,
            ClipContents = true,
            BbcodeEnabled = false,
            SelectionEnabled = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(PanelWidth - 32f, 0f),
            Visible = false,
        };
        TrainModeStyle.ApplyRichTextStyle(_summaryLabel, TrainModeStyle.SizeCaption, TrainModeStyle.LightSlate);
        vbox.AddChild(_summaryLabel);

        _sectionsBox = new VBoxContainer
        {
            Name = "EncounterSections",
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Visible = false,
        };
        _sectionsBox.AddThemeConstantOverride("separation", 5);
        vbox.AddChild(_sectionsBox);
    }

    internal bool IsShowing(MapCoord coord) => Visible && _activeCoord == coord;

    internal void ShowPrediction(Control anchorControl, MapPredictionResult result)
    {
        _activeCoord = result.Coord;
        _titleLabel.Text = result.Headline;

        bool hasSummary = !string.IsNullOrEmpty(result.SummaryText);
        _summaryLabel.Visible = hasSummary;
        _summaryLabel.Text = hasSummary ? result.SummaryText : string.Empty;

        Visible = true;
        MoveToFront();
        float maxHeight = Math.Clamp(GetViewportRect().Size.Y - TopSafeMargin - BottomSafeMargin, MinPanelHeight, MaxPanelHeight);
        float innerWidth = PanelWidth - 32f;
        float height = 38f + EstimateWrappedHeight(result.Headline, innerWidth, TrainModeStyle.SizeSectionHeader);
        if (hasSummary)
            height += 8f + EstimateWrappedHeight(result.SummaryText, innerWidth, TrainModeStyle.SizeCaption);

        var sections = result.EncounterSections;
        int totalRows = sections.Sum(s => s.Rows.Count);
        bool compact = totalRows > 5 || (hasSummary && totalRows > 3);
        float thumbW = compact ? 76f : 88f;
        float thumbH = compact ? 42f : 50f;
        float rowStep = Math.Max(thumbH, 44f) + 6f;
        // This hover cannot scroll. Preserve at least one example from each
        // category and account for all other probability mass in an explicit row.
        if (sections.Count > 0)
        {
            height += 8f + 28f * sections.Count;
            int allowed = Math.Max(sections.Count,
                (int)((maxHeight - height - 24f * sections.Count) / rowStep));
            if (totalRows > allowed)
            {
                int remaining = allowed;
                var visible = new List<EncounterPreviewSection>();
                foreach (var section in sections)
                {
                    int take = Math.Min(section.Rows.Count, remaining - (sections.Count - visible.Count - 1));
                    remaining -= take;
                    var skipped = section.Rows.Skip(take).Where(r => r.Probability > 0).ToList();
                    visible.Add(section with
                    {
                        Rows = section.Rows.Take(take).ToArray(),
                        OverflowCount = section.OverflowCount + skipped.Count,
                        OverflowMass = section.OverflowMass + skipped.Sum(r => r.Probability),
                    });
                }
                sections = visible;
            }
            height += sections.Sum(s => s.Rows.Count * rowStep + (s.OverflowCount > 0 ? 24f : 0));
        }
        RebuildEncounterSections(sections, thumbW, thumbH);
        height = Math.Clamp(height, MinPanelHeight, maxHeight);
        CustomMinimumSize = new Vector2(PanelWidth, height);
        Size = new Vector2(PanelWidth, height);

        PositionBesideNode(anchorControl, PanelWidth, height);
    }

    private void RebuildEncounterSections(
        IReadOnlyList<EncounterPreviewSection> sections,
        float thumbW,
        float thumbH)
    {
        ClearEncounterSections();
        if (sections.Count == 0)
        {
            _sectionsBox.Visible = false;
            return;
        }

        _sectionsBox.Visible = true;
        foreach (EncounterPreviewSection section in sections)
        {
            var headerLabel = new Label
            {
                MouseFilter = MouseFilterEnum.Ignore,
                Text = section.Header,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            TrainModeStyle.ApplyLabelStyle(headerLabel, TrainModeStyle.SizeCaption, TrainModeStyle.HealAqua, bold: true);
            _sectionsBox.AddChild(headerLabel);

            foreach (EncounterPreviewRow row in section.Rows)
                AddEncounterRow(row, thumbW, thumbH);

            if (section.OverflowCount > 0)
            {
                var more = new Label
                {
                    MouseFilter = MouseFilterEnum.Ignore,
                    Text = section.MoreLabel,
                };
                TrainModeStyle.ApplyLabelStyle(more, TrainModeStyle.SizeMicro, TrainModeStyle.MutedGray);
                _sectionsBox.AddChild(more);
            }
        }
    }

    private void AddEncounterRow(EncounterPreviewRow row, float thumbW, float thumbH)
    {
        var hbox = new HBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, thumbH),
        };
        hbox.AddThemeConstantOverride("separation", 8);

        Color pctColor = row.ExcludedByLastTag
            ? TrainModeStyle.MutedGray
            : TrainModeStyle.Gold;
        hbox.AddChild(TrainModeStyle.MakeDecimalAlignedCell(
            row.PercentLabel,
            intWidth: 36f,
            tailWidth: 30f,
            color: pctColor,
            fontSize: TrainModeStyle.SizeCaption,
            height: thumbH));

        var portraitFrame = new Panel
        {
            Name = $"EnemyPortrait_{row.EncounterId}",
            MouseFilter = MouseFilterEnum.Ignore,
            ClipContents = true,
            CustomMinimumSize = new Vector2(thumbW, thumbH),
            Size = new Vector2(thumbW, thumbH),
        };
        portraitFrame.AddThemeStyleboxOverride("panel", _portraitStyle);
        hbox.AddChild(portraitFrame);

        var textCol = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        textCol.AddThemeConstantOverride("separation", 2);

        var nameLabel = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            Text = row.DisplayName,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(
            nameLabel,
            TrainModeStyle.SizeCaption,
            row.ExcludedByLastTag ? TrainModeStyle.MutedGray : TrainModeStyle.Cream,
            bold: !row.ExcludedByLastTag);
        textCol.AddChild(nameLabel);

        if (!string.IsNullOrEmpty(row.SecondaryLabel))
        {
            var subLabel = new Label
            {
                MouseFilter = MouseFilterEnum.Ignore,
                Text = row.SecondaryLabel,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            TrainModeStyle.ApplyLabelStyle(subLabel, TrainModeStyle.SizeMicro, TrainModeStyle.MutedGray);
            textCol.AddChild(subLabel);
        }

        hbox.AddChild(textCol);

        // Attach row to the live SceneTree first so NCreatureVisuals._Ready() runs
        // synchronously on AddChild and populates SpineBody and Bounds before framing.
        _sectionsBox.AddChild(hbox);
        MonsterPortraitHelper.Populate(portraitFrame, row.PreviewMonsters, thumbW, thumbH, row.ExcludedByLastTag);
    }

    private void ClearEncounterSections()
    {
        foreach (Node child in _sectionsBox.GetChildren())
        {
            _sectionsBox.RemoveChild(child);
            child.QueueFree();
        }
    }

    private static float EstimateWrappedHeight(string text, float innerWidth, float fontSizePx)
    {
        if (string.IsNullOrEmpty(text))
            return fontSizePx * 1.45f;

        int charsPerLine = Math.Max(12, (int)Math.Floor(innerWidth / (fontSizePx * 0.54f)));
        int totalLines = 0;
        foreach (string rawLine in text.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n'))
        {
            totalLines += rawLine.Length == 0
                ? 1
                : Math.Max(1, (int)Math.Ceiling(rawLine.Length / (double)charsPerLine));
        }
        return totalLines * (fontSizePx * 1.45f);
    }

    internal void HideIfCoord(MapCoord coord)
    {
        if (_activeCoord.HasValue && _activeCoord.Value == coord)
        {
            _activeCoord = null;
            Visible = false;
            ClearEncounterSections();
        }
    }

    internal void HideAll()
    {
        _activeCoord = null;
        Visible = false;
        ClearEncounterSections();
    }

    private void PositionBesideNode(Control node, float width, float height)
    {
        Vector2 vpSize = GetViewportRect().Size;
        if (vpSize.X <= 0f || vpSize.Y <= 0f)
            return;

        Rect2 nodeRect = node.GetGlobalRect();

        float xRight = nodeRect.End.X + SidePadding;
        float xLeft = nodeRect.Position.X - width - SidePadding;
        float x = (xRight + width <= vpSize.X - SidePadding)
            ? xRight
            : (xLeft >= SidePadding ? xLeft : Math.Clamp(vpSize.X - width - SidePadding, SidePadding, vpSize.X - width));

        float preferredY = nodeRect.Position.Y - height * 0.25f;
        float maxY = Math.Max(TopSafeMargin, vpSize.Y - height - BottomSafeMargin);
        float y = Math.Clamp(preferredY, TopSafeMargin, maxY);

        GlobalPosition = new Vector2(x, y);
    }
}

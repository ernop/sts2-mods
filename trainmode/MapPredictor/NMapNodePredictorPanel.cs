using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;

namespace TrainMode.MapPredictor;

/// <summary>
/// Non-interactive floating HUD card attached to NMapScreen that displays ex-seed room-type
/// and encounter/event probabilities — with live in-game enemy visuals — for any hovered map
/// node in both Classic Map and FlatMap.
/// </summary>
internal sealed partial class NMapNodePredictorPanel : Panel
{
    private const float PanelWidth = 430f;
    private const float MinPanelHeight = 140f;
    private const float MaxPanelHeight = 640f;
    private const float TopSafeMargin = 96f;
    private const float BottomSafeMargin = 96f;
    private const float SidePadding = 18f;

    private readonly Label _titleLabel;
    private readonly RichTextLabel _summaryLabel;
    private readonly VBoxContainer _sectionsBox;
    private readonly StyleBoxFlat _portraitStyle;
    private MapCoord? _activeCoord;
    private string? _lastRenderKey;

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
            BgColor = new Color(0.06f, 0.08f, 0.13f, 0.95f),
            BorderColor = new Color(0.45f, 0.72f, 0.98f, 0.85f),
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
            BgColor = new Color(0.03f, 0.05f, 0.09f, 0.9f),
            BorderColor = new Color(0.28f, 0.38f, 0.54f, 0.7f),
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
        margin.AddThemeConstantOverride("margin_left", 12);
        margin.AddThemeConstantOverride("margin_right", 12);
        margin.AddThemeConstantOverride("margin_top", 10);
        margin.AddThemeConstantOverride("margin_bottom", 10);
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
            Text = "Training Mode — Ex-Seed Odds",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(PanelWidth - 28f, 0f),
        };
        _titleLabel.AddThemeFontSizeOverride("font_size", 15);
        _titleLabel.AddThemeColorOverride("font_color", new Color(0.97f, 0.85f, 0.52f));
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
            CustomMinimumSize = new Vector2(PanelWidth - 28f, 0f),
            Visible = false,
        };
        _summaryLabel.AddThemeFontSizeOverride("normal_font_size", 13);
        _summaryLabel.AddThemeColorOverride("default_color", new Color(0.88f, 0.92f, 0.98f));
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

    internal void ShowPrediction(Control anchorControl, MapPredictionResult result)
    {
        string renderKey = $"{result.Coord.col},{result.Coord.row}|{result.Headline}|{result.FormattedText}";
        bool sameRender = Visible && string.Equals(_lastRenderKey, renderKey, StringComparison.Ordinal);
        _activeCoord = result.Coord;
        _lastRenderKey = renderKey;
        _titleLabel.Text = result.Headline;

        bool hasSummary = !string.IsNullOrEmpty(result.SummaryText);
        _summaryLabel.Visible = hasSummary;
        _summaryLabel.Text = hasSummary ? result.SummaryText : string.Empty;

        int totalRows = 0;
        foreach (EncounterPreviewSection sec in result.EncounterSections)
            totalRows += sec.Rows.Count;

        bool compact = totalRows > 5 || (hasSummary && totalRows > 3);
        float thumbW = compact ? 72f : 84f;
        float thumbH = compact ? 36f : 44f;

        if (!sameRender)
            RebuildEncounterSections(result.EncounterSections, thumbW, thumbH);

        Visible = true;
        MoveToFront();

        Vector2 vpSize = GetViewportRect().Size;
        float maxHeight = vpSize.Y > 0f
            ? Math.Min(MaxPanelHeight, Math.Max(MinPanelHeight, vpSize.Y - TopSafeMargin - BottomSafeMargin))
            : MaxPanelHeight;

        float innerWidth = PanelWidth - 28f;
        float height = 34f + EstimateWrappedHeight(result.Headline, innerWidth, 15f);
        if (hasSummary)
            height += 6f + EstimateWrappedHeight(result.SummaryText, innerWidth, 13f);
        if (result.EncounterSections.Count > 0)
        {
            float rowStep = thumbH + 5f;
            foreach (EncounterPreviewSection sec in result.EncounterSections)
            {
                height += 24f; // section header + spacing
                height += sec.Rows.Count * rowStep;
                if (sec.OverflowCount > 0)
                    height += 20f;
            }
            height += 8f;
        }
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
            headerLabel.AddThemeFontSizeOverride("font_size", 13);
            headerLabel.AddThemeColorOverride("font_color", new Color(0.68f, 0.80f, 0.96f));
            _sectionsBox.AddChild(headerLabel);

            foreach (EncounterPreviewRow row in section.Rows)
                AddEncounterRow(row, thumbW, thumbH);

            if (section.OverflowCount > 0)
            {
                var more = new Label
                {
                    MouseFilter = MouseFilterEnum.Ignore,
                    Text = $"  (+{section.OverflowCount} more in pool)",
                };
                more.AddThemeFontSizeOverride("font_size", 12);
                more.AddThemeColorOverride("font_color", new Color(0.62f, 0.70f, 0.82f));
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

        var pctLabel = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            Text = row.PercentLabel,
            CustomMinimumSize = new Vector2(50f, thumbH),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        pctLabel.AddThemeFontSizeOverride("font_size", 13);
        pctLabel.AddThemeColorOverride(
            "font_color",
            row.ExcludedByLastTag
                ? new Color(0.55f, 0.60f, 0.68f)
                : new Color(0.98f, 0.86f, 0.50f));
        hbox.AddChild(pctLabel);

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
        textCol.AddThemeConstantOverride("separation", 1);

        var nameLabel = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            Text = row.DisplayName,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        nameLabel.AddThemeFontSizeOverride("font_size", 13);
        nameLabel.AddThemeColorOverride(
            "font_color",
            row.ExcludedByLastTag
                ? new Color(0.58f, 0.64f, 0.72f)
                : new Color(0.91f, 0.94f, 0.99f));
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
            subLabel.AddThemeFontSizeOverride("font_size", 11);
            subLabel.AddThemeColorOverride("font_color", new Color(0.64f, 0.74f, 0.88f));
            textCol.AddChild(subLabel);
        }

        hbox.AddChild(textCol);

        // Attach row to the live SceneTree first so NCreatureVisuals._Ready() runs
        // synchronously on AddChild and populates SpineBody and Bounds before framing.
        _sectionsBox.AddChild(hbox);
        PopulateMonsterThumbnails(portraitFrame, row.PreviewMonsters, thumbW, thumbH, row.ExcludedByLastTag);
    }

    private static void PopulateMonsterThumbnails(
        Control frame,
        IReadOnlyList<MonsterModel> monsters,
        float frameW,
        float frameH,
        bool dimmed)
    {
        if (monsters.Count == 0)
            return;

        int count = Math.Min(3, monsters.Count);
        float subW = frameW / count;
        const float pad = 3f;

        for (int i = 0; i < count; i++)
        {
            MonsterModel canonical = monsters[i];
            var slot = new Control
            {
                MouseFilter = MouseFilterEnum.Ignore,
                Position = new Vector2(subW * i, 0f),
                Size = new Vector2(subW, frameH),
            };
            frame.AddChild(slot);

            MonsterModel mutable = canonical.ToMutable();
            mutable.Rng = Rng.Chaotic;
            mutable.RunRng = new RunRngSet(Rng.Chaotic);
            _ = new Creature(mutable, CombatSide.Enemy, null);

            NCreatureVisuals visuals = mutable.CreateVisuals();
            slot.AddChild(visuals);
            if (visuals.SpineBody != null)
            {
                mutable.GenerateAnimator(visuals.SpineBody);
                visuals.SetUpSkin(mutable);
            }
            visuals.UpdatePhobiaMode(mutable);

            Vector2 bPos;
            Vector2 bSize;
            if (TryGetLocalBounds(visuals, out Vector2 foundPos, out Vector2 foundSize))
            {
                bPos = foundPos;
                bSize = foundSize;
            }
            else
            {
                bPos = new Vector2(-80f, -160f);
                bSize = new Vector2(160f, 160f);
            }

            float availW = Math.Max(8f, subW - pad * 2f);
            float availH = Math.Max(8f, frameH - pad * 2f);
            float scale = Math.Clamp(Math.Min(availW / bSize.X, availH / bSize.Y), 0.03f, 1.25f);
            visuals.Scale = new Vector2(scale, scale);
            Vector2 boundsCenter = bPos + bSize * 0.5f;
            visuals.Position = new Vector2(subW * 0.5f, frameH * 0.5f) - boundsCenter * scale;

            if (dimmed)
                visuals.Modulate = new Color(0.55f, 0.58f, 0.65f, 0.72f);
        }
    }

    private static bool TryGetLocalBounds(NCreatureVisuals visuals, out Vector2 pos, out Vector2 size)
    {
        Control? bounds = visuals.Bounds;
        if (bounds == null || bounds.Size.X <= 1f || bounds.Size.Y <= 1f)
        {
            pos = Vector2.Zero;
            size = Vector2.Zero;
            return false;
        }

        Vector2 offset = bounds.Position;
        Node? parent = bounds.GetParent();
        while (parent != null && parent != visuals)
        {
            if (parent is Node2D n2)
                offset += n2.Position;
            else if (parent is Control ctrl)
                offset += ctrl.Position;
            parent = parent.GetParent();
        }

        pos = offset;
        size = bounds.Size;
        return true;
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
            _lastRenderKey = null;
            Visible = false;
            ClearEncounterSections();
        }
    }

    internal void HideAll()
    {
        _activeCoord = null;
        _lastRenderKey = null;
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

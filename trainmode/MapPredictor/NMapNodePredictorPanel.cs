using System;
using Godot;
using MegaCrit.Sts2.Core.Map;

namespace TrainMode.MapPredictor;

/// <summary>
/// Non-interactive floating HUD card attached to NMapScreen that displays ex-seed room-type
/// and encounter/event probabilities for any hovered map node in both Classic Map and FlatMap.
/// </summary>
internal sealed partial class NMapNodePredictorPanel : Panel
{
    private const float PanelWidth = 390f;
    private const float MinPanelHeight = 140f;
    private const float MaxPanelHeight = 460f;
    private const float TopSafeMargin = 96f;
    private const float BottomSafeMargin = 96f;
    private const float SidePadding = 18f;

    private readonly Label _titleLabel;
    private readonly RichTextLabel _bodyLabel;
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
            BgColor = new Color(0.06f, 0.08f, 0.13f, 0.94f),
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

        _bodyLabel = new RichTextLabel
        {
            MouseFilter = MouseFilterEnum.Ignore,
            FitContent = false,
            ScrollActive = false,
            ClipContents = true,
            BbcodeEnabled = false,
            SelectionEnabled = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero,
        };
        _bodyLabel.AddThemeFontSizeOverride("normal_font_size", 13);
        _bodyLabel.AddThemeColorOverride("default_color", new Color(0.88f, 0.92f, 0.98f));
        vbox.AddChild(_bodyLabel);
    }

    internal void ShowPrediction(Control anchorControl, MapPredictionResult result)
    {
        _activeCoord = result.Coord;
        _titleLabel.Text = result.Headline;
        _bodyLabel.Text = result.FormattedText;
        Visible = true;
        MoveToFront();

        Vector2 vpSize = GetViewportRect().Size;
        float maxHeight = vpSize.Y > 0f
            ? Math.Min(MaxPanelHeight, Math.Max(MinPanelHeight, vpSize.Y - TopSafeMargin - BottomSafeMargin))
            : MaxPanelHeight;

        float innerWidth = PanelWidth - 28f;
        float titleHeight = EstimateWrappedHeight(result.Headline, innerWidth, 15f);
        float bodyHeight = EstimateWrappedHeight(result.FormattedText, innerWidth, 13f);
        float height = Math.Clamp(titleHeight + bodyHeight + 44f, MinPanelHeight, maxHeight);

        CustomMinimumSize = new Vector2(PanelWidth, height);
        Size = new Vector2(PanelWidth, height);

        PositionBesideNode(anchorControl, PanelWidth, height);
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
        }
    }

    internal void HideAll()
    {
        _activeCoord = null;
        Visible = false;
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

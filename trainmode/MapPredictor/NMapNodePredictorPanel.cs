using System;
using Godot;
using MegaCrit.Sts2.Core.Map;

namespace TrainMode.MapPredictor;

/// <summary>
/// Non-interactive floating HUD card attached to NMapScreen that displays ex-seed room-type
/// and encounter/event probabilities for any hovered map node in both Classic Map and FlatMap.
/// </summary>
internal sealed partial class NMapNodePredictorPanel : PanelContainer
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
        CustomMinimumSize = new Vector2(PanelWidth, MinPanelHeight);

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
            ContentMarginLeft = 12,
            ContentMarginRight = 12,
            ContentMarginTop = 10,
            ContentMarginBottom = 10,
        };
        AddThemeStyleboxOverride("panel", style);

        var vbox = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
        };
        vbox.AddThemeConstantOverride("separation", 6);
        AddChild(vbox);

        _titleLabel = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            Text = "Training Mode — Ex-Seed Odds",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _titleLabel.AddThemeFontSizeOverride("font_size", 15);
        _titleLabel.AddThemeColorOverride("font_color", new Color(0.97f, 0.85f, 0.52f));
        vbox.AddChild(_titleLabel);

        _bodyLabel = new RichTextLabel
        {
            MouseFilter = MouseFilterEnum.Ignore,
            FitContent = true,
            ScrollActive = false,
            BbcodeEnabled = false,
            SelectionEnabled = false,
            CustomMinimumSize = new Vector2(PanelWidth - 28f, 80f),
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

        ResetSize();
        Vector2 desired = GetCombinedMinimumSize();
        float width = Math.Clamp(desired.X, PanelWidth, PanelWidth + 40f);
        float height = Math.Clamp(desired.Y, MinPanelHeight, MaxPanelHeight);
        Size = new Vector2(width, height);

        PositionBesideNode(anchorControl, width, height);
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

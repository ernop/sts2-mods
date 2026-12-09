using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.UI;

namespace TrainMode.Guides;

/// <summary>
/// Floating visual state-machine graph popup displaying a monster's moves, intents, effects,
/// random/conditional branches, initial state (T1), loop-back transitions, and (during live combat)
/// the monster's highlighted currently queued state (NOW) and live HP.
/// </summary>
internal sealed partial class NMonsterBehaviorGraph : PanelContainer
{
    private const float MaxPopupWidth = 1040f;
    private const float MaxPopupHeight = 620f;
    private const float TopSafeMargin = 96f;
    private const float BottomSafeMargin = 40f;
    private const float SidePadding = 18f;

    private readonly Label _titleLabel;
    private readonly Label _metaLabel;
    private readonly HBoxContainer _legendRow;
    private readonly ScrollContainer _canvasScroll;
    private readonly BehaviorGraphCanvas _canvas;

    private string? _activeSubjectKey;
    private object? _activeOwnerTag;

    public NMonsterBehaviorGraph()
    {
        Name = "TrainModeMonsterBehaviorGraph";
        MouseFilter = MouseFilterEnum.Ignore;
        Visible = false;
        ZIndex = 90;
        ClipContents = true;
        AnchorLeft = 0f;
        AnchorTop = 0f;
        AnchorRight = 0f;
        AnchorBottom = 0f;

        TrainModeStyle.StyleFramePanel(this, TrainModeStyle.FrameBorder, radius: 10, padH: 16, padV: 14);

        var vbox = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        vbox.AddThemeConstantOverride("separation", 8);
        AddChild(vbox);

        var headerRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        headerRow.AddThemeConstantOverride("separation", 12);
        vbox.AddChild(headerRow);

        _titleLabel = new Label
        {
            Name = "TrainModeMonsterGraphTitle",
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        TrainModeStyle.ApplyLabelStyle(_titleLabel, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Gold, bold: true, titleFont: true);
        headerRow.AddChild(_titleLabel);

        _metaLabel = new Label
        {
            Name = "TrainModeMonsterGraphMeta",
            MouseFilter = MouseFilterEnum.Ignore,
            VerticalAlignment = VerticalAlignment.Center,
        };
        TrainModeStyle.ApplyLabelStyle(_metaLabel, TrainModeStyle.SizeCaption, TrainModeStyle.LightSlate, bold: true);
        headerRow.AddChild(_metaLabel);

        _legendRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _legendRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(_legendRow);

        _canvasScroll = new ScrollContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        vbox.AddChild(_canvasScroll);

        _canvas = new BehaviorGraphCanvas
        {
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _canvasScroll.AddChild(_canvas);
    }

    internal void ShowForGuide(
        Control anchorControl,
        MonsterGuide guide,
        object? ownerTag,
        string? currentStateId = null,
        int? liveCurrentHp = null,
        int? liveMaxHp = null,
        IReadOnlyList<string>? livePowers = null)
    {
        if (!GodotObject.IsInstanceValid(anchorControl))
            return;

        BehaviorGraphLayout layout = BuildLayoutFromGuide(guide, currentStateId);
        string key = $"{guide.ClassName}|{guide.InitialStateId}|{currentStateId}|{liveCurrentHp}/{liveMaxHp}|{guide.Moves.Count}";

        _activeOwnerTag = ownerTag;
        if (!Visible || !string.Equals(_activeSubjectKey, key, StringComparison.Ordinal))
        {
            _activeSubjectKey = key;
            _titleLabel.Text = guide.Name;

            string hpText = liveCurrentHp.HasValue && liveMaxHp.HasValue
                ? $"HP {liveCurrentHp.Value}/{liveMaxHp.Value}"
                : (guide.MinHp == guide.MaxHp ? $"HP {guide.MinHp}" : $"HP {guide.MinHp}–{guide.MaxHp}");

            IReadOnlyList<string> powers = livePowers != null && livePowers.Count > 0 ? livePowers : guide.StartingPowers;
            _metaLabel.Text = powers.Count > 0
                ? $"{hpText}  ·  {string.Join(", ", powers)}"
                : hpText;

            RebuildLegend(!string.IsNullOrEmpty(currentStateId), guide.StructuredBranches?.Count > 0);
            _canvas.SetLayout(layout);
        }

        Vector2 vpSize = GetViewportRect().Size;
        if (vpSize.X <= 0f || vpSize.Y <= 0f)
            vpSize = new Vector2(1920f, 1080f);

        float maxW = Math.Clamp(vpSize.X - 64f, 480f, MaxPopupWidth);
        float maxH = Math.Clamp(vpSize.Y - TopSafeMargin - BottomSafeMargin, 260f, MaxPopupHeight);

        float headerNeedW = MeasureTextWidth(_titleLabel.Text, TrainModeStyle.SizeSectionHeader, TrainModeStyle.FontTitle)
                          + MeasureTextWidth(_metaLabel.Text, TrainModeStyle.SizeCaption, TrainModeStyle.FontBold)
                          + 72f;
        float contentW = Math.Max(layout.TotalWidth, Math.Max(420f, headerNeedW));
        float panelW = Math.Clamp(contentW + 36f, 440f, maxW);
        float innerW = panelW - 36f;

        float scale = layout.TotalWidth > innerW && layout.TotalWidth > 0f
            ? innerW / layout.TotalWidth
            : 1f;
        _canvas.SetRenderScale(scale);

        float scaledGraphH = layout.TotalHeight * scale;
        float headerH = 74f; // title + legend + spacing
        float panelH = Math.Clamp(headerH + scaledGraphH + 28f, 180f, maxH);

        _canvas.CustomMinimumSize = new Vector2(Math.Max(innerW, layout.TotalWidth * scale), scaledGraphH);
        _canvas.Size = _canvas.CustomMinimumSize;
        _canvasScroll.CustomMinimumSize = new Vector2(innerW, Math.Max(100f, panelH - headerH - 28f));

        CustomMinimumSize = new Vector2(panelW, panelH);
        Size = new Vector2(panelW, panelH);

        Visible = true;
        MoveToFront();
        PositionBeside(anchorControl, panelW, panelH, vpSize);
    }

    internal void HideIfOwner(object? ownerTag)
    {
        if (ownerTag != null && ReferenceEquals(_activeOwnerTag, ownerTag))
            HideGraph();
    }

    internal void HideGraph()
    {
        _activeOwnerTag = null;
        _activeSubjectKey = null;
        Visible = false;
    }

    private void RebuildLegend(bool hasCurrentState, bool hasBranches)
    {
        foreach (Node child in _legendRow.GetChildren())
        {
            _legendRow.RemoveChild(child);
            child.QueueFree();
        }

        _legendRow.AddChild(TrainModeStyle.MakeBadgePill(
            "T1 = First Turn",
            new Color("2A2310"), TrainModeStyle.Gold, TrainModeStyle.Gold,
            fontSize: TrainModeStyle.SizeMicro));

        if (hasCurrentState)
        {
            _legendRow.AddChild(TrainModeStyle.MakeBadgePill(
                "NOW = Queued Move",
                new Color("0E3242"), TrainModeStyle.HealAqua, TrainModeStyle.HealAqua,
                fontSize: TrainModeStyle.SizeMicro));
        }

        if (hasBranches)
        {
            _legendRow.AddChild(TrainModeStyle.MakeBadgePill(
                "Dashed = Branch / % Odds",
                new Color("1B2430"), TrainModeStyle.WarnAmber, TrainModeStyle.LightSlate,
                fontSize: TrainModeStyle.SizeMicro,
                bold: false));
        }
    }

    private void PositionBeside(Control anchorControl, float width, float height, Vector2 vpSize)
    {
        Rect2 rect = anchorControl.GetGlobalRect();
        float xRight = rect.End.X + SidePadding;
        float xLeft = rect.Position.X - width - SidePadding;

        float x;
        if (xRight + width <= vpSize.X - SidePadding)
            x = xRight;
        else if (xLeft >= SidePadding)
            x = xLeft;
        else
            x = Math.Clamp((vpSize.X - width) * 0.5f, SidePadding, Math.Max(SidePadding, vpSize.X - width - SidePadding));

        float maxY = Math.Max(TopSafeMargin, vpSize.Y - height - BottomSafeMargin);
        float preferredY = rect.Position.Y + (rect.Size.Y - height) * 0.35f;
        float y = Math.Clamp(preferredY, TopSafeMargin, maxY);

        // If anchored at top/bottom with overlap and neither side fits, shift cleanly above/below anchor.
        bool horizontalOverlap = x < rect.End.X + 6f && x + width > rect.Position.X - 6f;
        if (horizontalOverlap)
        {
            float yBelow = rect.End.Y + 12f;
            float yAbove = rect.Position.Y - height - 12f;
            if (yBelow + height <= vpSize.Y - BottomSafeMargin)
                y = yBelow;
            else if (yAbove >= TopSafeMargin)
                y = yAbove;
        }

        GlobalPosition = new Vector2(x, y);
    }

    internal static BehaviorGraphLayout BuildLayoutFromGuide(MonsterGuide guide, string? currentStateId)
    {
        var nodes = new List<BehaviorGraphNodeInput>();
        var edges = new List<BehaviorGraphEdgeInput>();

        var idByDisplayName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var validIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (MonsterMoveGuide m in guide.Moves)
        {
            validIds.Add(m.StateId);
            string display = string.IsNullOrEmpty(m.DisplayName) ? MonsterPatternLogic.HumanizeStateName(m.StateId) : m.DisplayName;
            idByDisplayName.TryAdd(display, m.StateId);
        }

        if (guide.StructuredBranches != null)
        {
            foreach (MonsterBranchGuide b in guide.StructuredBranches)
            {
                validIds.Add(b.BranchId);
                idByDisplayName.TryAdd(MonsterPatternLogic.HumanizeStateName(b.BranchId), b.BranchId);
            }
        }

        string? ResolveTargetId(string? rawOrName)
        {
            if (string.IsNullOrWhiteSpace(rawOrName))
                return null;
            if (validIds.Contains(rawOrName))
                return rawOrName;
            return idByDisplayName.TryGetValue(rawOrName, out string? mapped) ? mapped : null;
        }

        foreach (MonsterMoveGuide m in guide.Moves)
        {
            string title = string.IsNullOrEmpty(m.DisplayName)
                ? MonsterPatternLogic.HumanizeStateName(m.StateId)
                : m.DisplayName;
            string detail = MonsterPatternLogic.CleanEffectText(m.ExtractedDetails);
            bool isInit = !string.IsNullOrEmpty(guide.InitialStateId)
                       && string.Equals(m.StateId, guide.InitialStateId, StringComparison.Ordinal);
            bool isCur = !string.IsNullOrEmpty(currentStateId)
                      && string.Equals(m.StateId, currentStateId, StringComparison.Ordinal);

            nodes.Add(new BehaviorGraphNodeInput(
                m.StateId,
                title,
                m.IntentsSummary,
                detail,
                BehaviorNodeKind.Move,
                MapIntent(m.PrimaryIntent),
                m.NextStateId,
                m.MustPerformOnce,
                isInit,
                isCur));

            string? nextId = ResolveTargetId(m.NextStateId);
            if (nextId != null)
            {
                edges.Add(new BehaviorGraphEdgeInput(
                    m.StateId,
                    nextId,
                    m.MustPerformOnce ? "once first" : string.Empty,
                    IsLoopBack: false,
                    IsBranchOption: false));
            }
        }

        if (guide.StructuredBranches != null)
        {
            foreach (MonsterBranchGuide b in guide.StructuredBranches)
            {
                bool isInit = !string.IsNullOrEmpty(guide.InitialStateId)
                           && string.Equals(b.BranchId, guide.InitialStateId, StringComparison.Ordinal);
                bool isCur = !string.IsNullOrEmpty(currentStateId)
                          && string.Equals(b.BranchId, currentStateId, StringComparison.Ordinal);

                nodes.Add(new BehaviorGraphNodeInput(
                    b.BranchId,
                    b.IsRandom ? "Random Pick" : "Branch",
                    b.IsRandom ? "RNG" : "COND",
                    b.IsRandom ? "Weighted choice" : (string.IsNullOrEmpty(b.ConditionHint) ? "Condition check" : b.ConditionHint),
                    b.IsRandom ? BehaviorNodeKind.RandomBranch : BehaviorNodeKind.ConditionalBranch,
                    BehaviorIntentKind.Unknown,
                    string.Empty,
                    MustPerformOnce: false,
                    isInit,
                    isCur));

                if (b.IsRandom)
                {
                    foreach (MonsterRandomOption opt in b.RandomOptions)
                    {
                        string? tid = ResolveTargetId(opt.StateId);
                        if (tid == null)
                            continue;
                        string pct = opt.Probability > 0.0 ? $"{opt.Probability * 100.0:0.#}%" : "?%";
                        string lbl = string.IsNullOrEmpty(opt.RuleText) ? pct : $"{pct} · {opt.RuleText}";
                        edges.Add(new BehaviorGraphEdgeInput(b.BranchId, tid, lbl, IsLoopBack: false, IsBranchOption: true));
                    }
                }
                else
                {
                    IReadOnlyList<string> condList = b.ConditionalTargetIds != null && b.ConditionalTargetIds.Count > 0
                        ? b.ConditionalTargetIds
                        : b.ConditionalTargets;
                    foreach (string rawTarget in condList)
                    {
                        string? tid = ResolveTargetId(rawTarget);
                        if (tid == null)
                            continue;
                        edges.Add(new BehaviorGraphEdgeInput(b.BranchId, tid, string.Empty, IsLoopBack: false, IsBranchOption: true));
                    }
                }
            }
        }

        return MonsterBehaviorGraphLogic.BuildLayout(nodes, edges);
    }

    private static BehaviorIntentKind MapIntent(MoveIntentKind kind) => kind switch
    {
        MoveIntentKind.Attack => BehaviorIntentKind.Attack,
        MoveIntentKind.MultiAttack => BehaviorIntentKind.MultiAttack,
        MoveIntentKind.Debuff => BehaviorIntentKind.Debuff,
        MoveIntentKind.Buff => BehaviorIntentKind.Buff,
        MoveIntentKind.Block => BehaviorIntentKind.Block,
        MoveIntentKind.Status => BehaviorIntentKind.Status,
        MoveIntentKind.Summon => BehaviorIntentKind.Summon,
        MoveIntentKind.Escape => BehaviorIntentKind.Escape,
        MoveIntentKind.Sleep => BehaviorIntentKind.Sleep,
        _ => BehaviorIntentKind.Unknown,
    };

    private static float MeasureTextWidth(string text, int fontSize, Font? font)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        return font != null ? font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X : text.Length * (fontSize * 0.54f);
    }

    private sealed partial class BehaviorGraphCanvas : Control
    {
        private BehaviorGraphLayout? _layout;
        private float _scale = 1f;

        internal void SetLayout(BehaviorGraphLayout layout)
        {
            _layout = layout;
            QueueRedraw();
        }

        internal void SetRenderScale(float scale)
        {
            _scale = Math.Clamp(scale, 0.55f, 1f);
            QueueRedraw();
        }

        public override void _Draw()
        {
            if (_layout == null || _layout.Nodes.Count == 0)
                return;

            BehaviorGraphLayout layout = _layout;
            float s = _scale;

            var byId = new Dictionary<string, BehaviorGraphNodeLayout>(_layout.Nodes.Count, StringComparer.Ordinal);
            foreach (BehaviorGraphNodeLayout n in layout.Nodes)
                byId[n.Input.Id] = n;

            Font boldFont = TrainModeStyle.FontBold ?? ThemeDB.FallbackFont;
            Font regularFont = TrainModeStyle.FontRegular ?? ThemeDB.FallbackFont;
            int labelFontSize = Math.Max(14, (int)MathF.Round(TrainModeStyle.SizeMicro * s));
            int titleFontSize = Math.Max(15, (int)MathF.Round(TrainModeStyle.SizeCaption * s));
            int badgeFontSize = Math.Max(13, (int)MathF.Round(TrainModeStyle.SizeMicro * s));

            // 1. Draw all forward & loop-back edges underneath nodes
            foreach (BehaviorGraphEdgeLayout edge in layout.Edges)
            {
                if (!byId.TryGetValue(edge.FromId, out BehaviorGraphNodeLayout? from)
                    || !byId.TryGetValue(edge.ToId, out BehaviorGraphNodeLayout? to))
                {
                    continue;
                }

                Color edgeColor = edge.IsBranchOption
                    ? TrainModeStyle.WarnAmber
                    : (edge.IsLoopBack ? TrainModeStyle.HealAqua : new Color("7FA8BE"));

                if (edge.IsLoopBack)
                {
                    DrawLoopEdge(from, to, edge, edgeColor, s, regularFont, labelFontSize);
                }
                else
                {
                    DrawForwardEdge(from, to, edge, edgeColor, s, regularFont, labelFontSize);
                }
            }

            // 2. Draw nodes on top
            foreach (BehaviorGraphNodeLayout n in layout.Nodes)
            {
                DrawStateNode(n, s, boldFont, regularFont, titleFontSize, badgeFontSize);
            }
        }

        private void DrawForwardEdge(
            BehaviorGraphNodeLayout from,
            BehaviorGraphNodeLayout to,
            BehaviorGraphEdgeLayout edge,
            Color color,
            float s,
            Font font,
            int fontSize)
        {
            var start = new Vector2((from.X + from.Width) * s, (from.Y + from.Height * 0.5f) * s);
            var end = new Vector2(to.X * s, (to.Y + to.Height * 0.5f) * s);

            if (from.Column == to.Column)
            {
                bool down = to.Y > from.Y;
                start = new Vector2((from.X + from.Width * 0.5f) * s, (down ? from.Y + from.Height : from.Y) * s);
                end = new Vector2((to.X + to.Width * 0.5f) * s, (down ? to.Y : to.Y + to.Height) * s);
            }

            DrawLineOrDashed(start, end, color, 2.2f * s, edge.IsBranchOption);
            DrawArrowHead(start, end, color, 8.5f * s);

            if (!string.IsNullOrEmpty(edge.Label))
            {
                Vector2 mid = (start + end) * 0.5f;
                DrawEdgeLabelPill(mid, edge.Label, color, font, fontSize);
            }
        }

        private void DrawLoopEdge(
            BehaviorGraphNodeLayout from,
            BehaviorGraphNodeLayout to,
            BehaviorGraphEdgeLayout edge,
            Color color,
            float s,
            Font font,
            int fontSize)
        {
            float maxNodeBottom = Math.Max(from.Y + from.Height, to.Y + to.Height);
            float laneY = (maxNodeBottom + 24f + edge.CurveLane * MonsterBehaviorGraphLogic.LoopLaneSpacing) * s;

            var p0 = new Vector2((from.X + from.Width * 0.5f) * s, (from.Y + from.Height) * s);
            var p1 = new Vector2(p0.X, laneY);
            var p3 = new Vector2((to.X + to.Width * 0.5f) * s, (to.Y + to.Height) * s);
            var p2 = new Vector2(p3.X, laneY);

            if (ReferenceEquals(from, to))
            {
                p0.X += 18f * s;
                p1.X = p0.X;
                p3.X -= 18f * s;
                p2.X = p3.X;
            }

            DrawLineOrDashed(p0, p1, color, 2.0f * s, edge.IsBranchOption);
            DrawLineOrDashed(p1, p2, color, 2.0f * s, edge.IsBranchOption);
            DrawLineOrDashed(p2, p3, color, 2.0f * s, edge.IsBranchOption);
            DrawArrowHead(p2, p3, color, 8.5f * s);

            Vector2 labelCenter = new Vector2((p1.X + p2.X) * 0.5f, laneY);
            string lbl = string.IsNullOrEmpty(edge.Label) ? "loop" : edge.Label;
            DrawEdgeLabelPill(labelCenter, lbl, color, font, fontSize);
        }

        private void DrawLineOrDashed(Vector2 from, Vector2 to, Color color, float width, bool dashed)
        {
            if (!dashed)
            {
                DrawLine(from, to, color, width, antialiased: true);
                return;
            }

            Vector2 delta = to - from;
            float len = delta.Length();
            if (len < 1f) return;
            Vector2 dir = delta / len;
            const float dashLen = 8f;
            const float gapLen = 5f;
            float d = 0f;
            while (d < len)
            {
                float segEnd = Math.Min(len, d + dashLen);
                DrawLine(from + dir * d, from + dir * segEnd, color, width, antialiased: true);
                d += dashLen + gapLen;
            }
        }

        private void DrawArrowHead(Vector2 from, Vector2 tip, Color color, float size)
        {
            Vector2 dir = tip - from;
            if (dir.LengthSquared() < 0.01f)
                return;
            dir = dir.Normalized();
            var perp = new Vector2(-dir.Y, dir.X);
            Vector2 back = tip - dir * (size * 1.25f);
            Vector2[] pts = { tip, back + perp * (size * 0.55f), back - perp * (size * 0.55f) };
            DrawColoredPolygon(pts, color);
        }

        private void DrawEdgeLabelPill(Vector2 center, string text, Color borderColor, Font font, int fontSize)
        {
            Vector2 textSz = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
            float padX = 7f;
            float padY = 2f;
            var rect = new Rect2(
                center.X - textSz.X * 0.5f - padX,
                center.Y - textSz.Y * 0.5f - padY,
                textSz.X + padX * 2f,
                textSz.Y + padY * 2f);
            DrawRect(rect, TrainModeStyle.HeaderBg, filled: true);
            DrawRect(rect, new Color(borderColor.R, borderColor.G, borderColor.B, 0.78f), filled: false, width: 1f);
            DrawString(
                font,
                new Vector2(rect.Position.X + padX, rect.Position.Y + padY + font.GetAscent(fontSize)),
                text,
                HorizontalAlignment.Left,
                -1f,
                fontSize,
                TrainModeStyle.Cream);
        }

        private void DrawStateNode(
            BehaviorGraphNodeLayout node,
            float s,
            Font boldFont,
            Font regularFont,
            int titleFontSize,
            int badgeFontSize)
        {
            var rect = new Rect2(node.X * s, node.Y * s, node.Width * s, node.Height * s);
            Color accent = AccentForNode(node.Input);
            Color bg = node.Input.IsCurrent
                ? new Color("10313E")
                : (node.Input.Kind == BehaviorNodeKind.Move ? TrainModeStyle.CardBg : new Color("18222B"));
            Color border = node.Input.IsCurrent ? TrainModeStyle.HealAqua : accent;

            if (node.Input.IsCurrent)
            {
                var glowRect = new Rect2(rect.Position - new Vector2(3f, 3f), rect.Size + new Vector2(6f, 6f));
                DrawRect(glowRect, new Color(TrainModeStyle.HealAqua.R, TrainModeStyle.HealAqua.G, TrainModeStyle.HealAqua.B, 0.25f), filled: true);
                DrawRect(glowRect, TrainModeStyle.HealAqua, filled: false, width: 2f);
            }

            DrawRect(rect, bg, filled: true);
            DrawRect(rect, border, filled: false, width: node.Input.IsCurrent ? 2.5f : 1.5f);

            // Top color accent strip
            var accentStrip = new Rect2(rect.Position.X, rect.Position.Y, rect.Size.X, 4f * s);
            DrawRect(accentStrip, accent, filled: true);

            float padX = 10f * s;
            float y = rect.Position.Y + 9f * s;
            float innerW = rect.Size.X - padX * 2f;

            // Badges top-right (`NOW` / `T1`)
            float rightCursor = rect.End.X - padX;
            if (node.Input.IsCurrent)
                rightCursor -= DrawMiniTag(rightCursor, y, "NOW", TrainModeStyle.HealAqua, new Color("0A2430"), boldFont, badgeFontSize - 1) + 4f;
            if (node.Input.IsInitial)
                DrawMiniTag(rightCursor, y, "T1", TrainModeStyle.Gold, new Color("28200D"), boldFont, badgeFontSize - 1);

            // Title line
            DrawString(
                boldFont,
                new Vector2(rect.Position.X + padX, y + boldFont.GetAscent(titleFontSize)),
                node.Input.Title,
                HorizontalAlignment.Left,
                innerW,
                titleFontSize,
                TrainModeStyle.Cream);
            y += titleFontSize + 6f * s;

            // Intent badge line
            if (!string.IsNullOrEmpty(node.Input.IntentBadge))
            {
                DrawString(
                    boldFont,
                    new Vector2(rect.Position.X + padX, y + boldFont.GetAscent(badgeFontSize)),
                    node.Input.IntentBadge,
                    HorizontalAlignment.Left,
                    innerW,
                    badgeFontSize,
                    accent);
                y += badgeFontSize + 4f * s;
            }

            // Detail text (wrapped, up to remaining height)
            if (!string.IsNullOrEmpty(node.Input.DetailText))
            {
                float maxDetailH = Math.Max(0f, rect.End.Y - y - 4f * s);
                if (maxDetailH >= badgeFontSize * 0.9f)
                {
                    DrawMultilineString(
                        regularFont,
                        new Vector2(rect.Position.X + padX, y + regularFont.GetAscent(badgeFontSize - 1)),
                        node.Input.DetailText,
                        HorizontalAlignment.Left,
                        innerW,
                        badgeFontSize - 1,
                        maxLines: 2,
                        TrainModeStyle.LightSlate);
                }
            }
        }

        private float DrawMiniTag(float rightEdge, float topY, string text, Color fg, Color bg, Font font, int fontSize)
        {
            Vector2 sz = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
            float padX = 5f;
            float w = sz.X + padX * 2f;
            float h = sz.Y + 2f;
            var rect = new Rect2(rightEdge - w, topY, w, h);
            DrawRect(rect, bg, filled: true);
            DrawRect(rect, fg, filled: false, width: 1f);
            DrawString(font, new Vector2(rect.Position.X + padX, rect.Position.Y + 1f + font.GetAscent(fontSize)), text,
                HorizontalAlignment.Left, -1f, fontSize, fg);
            return w;
        }

        private static Color AccentForNode(BehaviorGraphNodeInput input) => input.Kind switch
        {
            BehaviorNodeKind.RandomBranch => TrainModeStyle.WarnAmber,
            BehaviorNodeKind.ConditionalBranch => new Color("B484FF"),
            _ => input.IntentKind switch
            {
                BehaviorIntentKind.Attack or BehaviorIntentKind.MultiAttack => TrainModeStyle.LossRed,
                BehaviorIntentKind.Buff => TrainModeStyle.Gold,
                BehaviorIntentKind.Block => TrainModeStyle.HealAqua,
                BehaviorIntentKind.Debuff or BehaviorIntentKind.Status => new Color("B484FF"),
                BehaviorIntentKind.Summon => TrainModeStyle.WinGreen,
                BehaviorIntentKind.Escape or BehaviorIntentKind.Sleep => TrainModeStyle.MutedGray,
                _ => TrainModeStyle.FrameBorder,
            },
        };
    }
}

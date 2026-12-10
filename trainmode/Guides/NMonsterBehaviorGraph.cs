using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using TrainMode.Core;
using TrainMode.UI;

namespace TrainMode.Guides;

/// <summary>
/// Rich, non-occluding visual state-machine graph popup for a monster's move cycle,
/// random pools, repeat/cooldown lockouts, conditional branches, and live next-turn odds.
/// Uses CanvasItem.SignalName.Draw (never override _Draw) because Godot 4 C++ ignores
/// non-source-generated _Draw overrides in external mod assemblies.
/// </summary>
internal sealed partial class NMonsterBehaviorGraph : PanelContainer
{
    private const float ScreenEdgeMargin = 20f;
    private const float CombatTopClearance = 104f;
    private const float CombatBottomHandClearance = 212f;

    private static readonly Color FrameFillColor = new("0C161DF8");
    private static readonly Color PoolBgColor = new("0F212DE0");
    private static readonly Color PoolActiveBorderColor = new("45E0B5");
    private static readonly Color PoolIdleBorderColor = new("2B5368");
    private static readonly Color CardBgDefault = new("11202AB8");
    private static readonly Color CardBgCurrent = new("1A3342F2");
    private static readonly Color CardBgNext = new("102B27EE");
    private static readonly Color CardBgBlocked = new("0B1318C8");
    private static readonly Color BranchBgColor = new("142A38EB");

    private static readonly Color EdgeForwardColor = new("78B6D2");
    private static readonly Color EdgeBranchColor = new("F4B24A");
    private static readonly Color EdgeLoopColor = new("5E93AC");
    private static readonly Color EdgeHighlightColor = new("4FF5C4");
    private static readonly Color EdgeHighlightGlow = new(0.31f, 0.96f, 0.77f, 0.20f);
    private static readonly Color EdgeLabelBg = new("091319F0");
    private static readonly Color EdgeLabelBorder = new("355D72");

    private static readonly Dictionary<string, Texture2D?> IntentTextureCache = new(StringComparer.Ordinal);
    private static readonly HashSet<string> LoggedMissingTextures = new(StringComparer.Ordinal);

    private readonly VBoxContainer _sectionsRoot;
    private object? _ownerTag;
    private Control? _lastAnchor;
    private bool _lastIsCombatHover;
    private readonly List<PendingSectionRender> _pendingSections = new();

    private sealed class PendingSectionRender
    {
        public readonly MonsterGuide Guide;
        public readonly BehaviorGraphLayout Layout;
        public readonly Control DiagramCanvas;
        public readonly StyleBoxFlat EdgePillBox;

        public PendingSectionRender(MonsterGuide guide, BehaviorGraphLayout layout, Control diagramCanvas)
        {
            Guide = guide;
            Layout = layout;
            DiagramCanvas = diagramCanvas;
            EdgePillBox = TrainModeStyle.MakeFlatBox(EdgeLabelBg, EdgeLabelBorder, borderWidth: 1, radius: 5, padH: 5, padV: 2);
        }

        public void DrawEdges()
        {
            if (!GodotObject.IsInstanceValid(DiagramCanvas) || Layout.Edges.Count == 0)
                return;

            foreach (BehaviorGraphEdgeLayout edge in Layout.Edges)
            {
                DrawSingleEdge(DiagramCanvas, edge, Layout.TotalWidth, EdgePillBox);
            }
        }
    }

    internal NMonsterBehaviorGraph()
    {
        Name = "TrainModeMonsterBehaviorGraph";
        Visible = false;
        MouseFilter = MouseFilterEnum.Ignore;
        ZIndex = 95;

        StyleBoxFlat frameStyle = TrainModeStyle.MakeFlatBox(
            FrameFillColor,
            TrainModeStyle.FrameBorder,
            borderWidth: 2,
            radius: 10,
            padH: 14,
            padV: 12);
        frameStyle.ShadowColor = new Color(0f, 0f, 0f, 0.65f);
        frameStyle.ShadowSize = 14;
        frameStyle.ShadowOffset = new Vector2(0f, 6f);
        AddThemeStyleboxOverride("panel", frameStyle);

        _sectionsRoot = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
        };
        _sectionsRoot.AddThemeConstantOverride("separation", 12);
        AddChild(_sectionsRoot);
    }

    internal void ShowForGuide(
        Control anchorControl,
        MonsterGuide guide,
        object? ownerTag = null,
        string? currentStateId = null,
        int? liveHp = null,
        int? liveMaxHp = null,
        IReadOnlyList<string>? livePowers = null,
        bool isCombatHover = false)
    {
        ShowForGuides(
            anchorControl,
            new[] { guide },
            ownerTag,
            currentStateId,
            liveHp,
            liveMaxHp,
            livePowers,
            isCombatHover);
    }

    internal void ShowForGuides(
        Control anchorControl,
        IReadOnlyList<MonsterGuide> guides,
        object? ownerTag = null,
        string? currentStateId = null,
        int? liveHp = null,
        int? liveMaxHp = null,
        IReadOnlyList<string>? livePowers = null,
        bool isCombatHover = false)
    {
        if (guides.Count == 0 || !GodotObject.IsInstanceValid(anchorControl))
        {
            HideGraph();
            return;
        }

        _ownerTag = ownerTag ?? anchorControl;
        _lastAnchor = anchorControl;
        _lastIsCombatHover = isCombatHover;

        foreach (Node child in _sectionsRoot.GetChildren())
        {
            _sectionsRoot.RemoveChild(child);
            child.QueueFree();
        }
        _pendingSections.Clear();

        int maxSections = guides.Count > 1 ? 2 : 1;
        int shown = Math.Min(maxSections, guides.Count);
        float maxCanvasW = 360f;
        float estTotalH = 24f;

        for (int s = 0; s < shown; s++)
        {
            MonsterGuide guide = guides[s];
            string? sectionStateId = s == 0 ? currentStateId : null;
            int? sectionHp = s == 0 ? liveHp : null;
            int? sectionMaxHp = s == 0 ? liveMaxHp : null;
            IReadOnlyList<string>? sectionPowers = s == 0 ? livePowers : null;
            int extraCount = (s == 0 && guides.Count > maxSections) ? (guides.Count - maxSections) : 0;

            (BehaviorGraphNodeInput[] nodes, BehaviorGraphEdgeInput[] edges) = BuildGraphInputs(guide, sectionStateId);
            BehaviorGraphLayout layout = MonsterBehaviorGraphLogic.BuildLayout(nodes, edges, guide.ExecutedMoveLog);

            maxCanvasW = Math.Max(maxCanvasW, layout.TotalWidth);
            estTotalH += 40f + layout.TotalHeight + (s > 0 ? 12f : 0f);

            var sectionBox = BuildMonsterSection(
                guide,
                layout,
                sectionHp,
                sectionMaxHp,
                sectionPowers,
                extraCount,
                s);
            _sectionsRoot.AddChild(sectionBox);
        }

        float estW = maxCanvasW + 28f;
        Size = new Vector2(estW, estTotalH);
        PositionSmartly(anchorControl, estW, estTotalH, isCombatHover);
        Visible = true;
        MoveToFront();

        foreach (PendingSectionRender sec in _pendingSections)
            sec.DiagramCanvas.QueueRedraw();

        Callable.From(RepositionAfterLayout).CallDeferred();
    }

    internal void HideGraph(object? ownerTag = null)
    {
        if (ownerTag != null && _ownerTag != null && !ReferenceEquals(_ownerTag, ownerTag))
            return;
        _ownerTag = null;
        _lastAnchor = null;
        Visible = false;
    }

    internal void HideIfOwner(object ownerTag) => HideGraph(ownerTag);

    private void RepositionAfterLayout()
    {
        if (!Visible || _lastAnchor == null || !GodotObject.IsInstanceValid(_lastAnchor))
            return;
        Vector2 targetSize = GetCombinedMinimumSize();
        Size = targetSize;
        PositionSmartly(_lastAnchor, targetSize.X, targetSize.Y, _lastIsCombatHover);
        foreach (PendingSectionRender sec in _pendingSections)
        {
            if (GodotObject.IsInstanceValid(sec.DiagramCanvas))
                sec.DiagramCanvas.QueueRedraw();
        }
    }

    private VBoxContainer BuildMonsterSection(
        MonsterGuide guide,
        BehaviorGraphLayout layout,
        int? liveHp,
        int? liveMaxHp,
        IReadOnlyList<string>? livePowers,
        int extraMonstersHidden,
        int sectionIndex)
    {
        var section = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
        };
        section.AddThemeConstantOverride("separation", 6);

        section.AddChild(BuildHeaderBar(guide, layout, liveHp, liveMaxHp, livePowers, extraMonstersHidden));

        var diagram = new Control
        {
            Name = sectionIndex == 0 ? "TrainModeGraphDiagram" : $"TrainModeGraphDiagram_{sectionIndex}",
            CustomMinimumSize = new Vector2(layout.TotalWidth, layout.TotalHeight),
            Size = new Vector2(layout.TotalWidth, layout.TotalHeight),
            MouseFilter = MouseFilterEnum.Ignore,
            ClipContents = false,
        };

        // Layer 0: Random Pool containers behind cards
        for (int p = 0; p < layout.Pools.Count; p++)
        {
            diagram.AddChild(BuildPoolGroupContainer(layout.Pools[p], p));
        }

        // Layer 1: Individual move and branch cards
        for (int i = 0; i < layout.Nodes.Count; i++)
        {
            diagram.AddChild(BuildNodeCard(layout.Nodes[i], guide.AscensionLevel, i));
        }

        // Layer 2: Edge Canvas connected via SignalName.Draw (sits above nodes so arrowheads & edge pills never get clipped)
        var edgeCanvas = new Control
        {
            Name = sectionIndex == 0 ? "TrainModeGraphEdgeCanvas" : $"TrainModeGraphEdgeCanvas_{sectionIndex}",
            Position = Vector2.Zero,
            CustomMinimumSize = new Vector2(layout.TotalWidth, layout.TotalHeight),
            Size = new Vector2(layout.TotalWidth, layout.TotalHeight),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var pending = new PendingSectionRender(guide, layout, edgeCanvas);
        edgeCanvas.Connect(CanvasItem.SignalName.Draw, Callable.From(pending.DrawEdges));
        _pendingSections.Add(pending);
        diagram.AddChild(edgeCanvas);

        section.AddChild(diagram);
        return section;
    }

    private static HBoxContainer BuildHeaderBar(
        MonsterGuide guide,
        BehaviorGraphLayout layout,
        int? liveHp,
        int? liveMaxHp,
        IReadOnlyList<string>? livePowers,
        int extraMonstersHidden)
    {
        var header = new HBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        header.AddThemeConstantOverride("separation", 8);

        var titleLbl = new Label
        {
            Text = guide.Name,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        TrainModeStyle.ApplyLabelStyle(titleLbl, TrainModeStyle.SizeSectionHeader, TrainModeStyle.Gold, bold: true);
        header.AddChild(titleLbl);

        string hpText = liveHp.HasValue && liveMaxHp.HasValue
            ? $"{liveHp.Value}/{liveMaxHp.Value} HP"
            : (guide.MinHp == guide.MaxHp ? $"{guide.MaxHp} HP" : $"{guide.MinHp}-{guide.MaxHp} HP");
        header.AddChild(TrainModeStyle.MakeBadgePill(
            hpText,
            new Color("162630"),
            new Color("3E6578"),
            TrainModeStyle.Cream,
            fontSize: TrainModeStyle.SizeMicro,
            bold: true));

        IReadOnlyList<string> rawPowers = livePowers ?? guide.StartingPowers;
        int shownPowers = 0;
        foreach (string rawPower in rawPowers)
        {
            if (shownPowers >= 3)
                break;
            string cleanPower = MonsterPatternLogic.FormatCombatEffect(rawPower, guide.AscensionLevel);
            if (string.IsNullOrWhiteSpace(cleanPower))
                continue;
            header.AddChild(TrainModeStyle.MakeBadgePill(
                cleanPower,
                new Color("1F1D14"),
                new Color("6C5A2B"),
                TrainModeStyle.Gold,
                fontSize: TrainModeStyle.SizeMicro,
                bold: false));
            shownPowers++;
        }

        if (extraMonstersHidden > 0)
        {
            header.AddChild(TrainModeStyle.MakeBadgePill(
                $"+{extraMonstersHidden} more",
                new Color("14232C"),
                TrainModeStyle.CardBorder,
                TrainModeStyle.MutedGray,
                fontSize: TrainModeStyle.SizeMicro,
                bold: false));
        }

        var spacer = new Control
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        header.AddChild(spacer);

        BehaviorGraphNodeLayout? nextMove = layout.Nodes.FirstOrDefault(n => n.Input.IsNext && !n.Input.IsBlockedNextTurn && n.Input.PoolGroupId == null);
        BehaviorPoolGroupLayout? nextPool = layout.Pools.FirstOrDefault(p => p.IsActiveNext);
        BehaviorGraphNodeLayout? nowMove = layout.Nodes.FirstOrDefault(n => n.Input.IsCurrent);

        if (nextMove != null)
        {
            header.AddChild(TrainModeStyle.MakeBadgePill(
                $"Next: {nextMove.Input.Title}",
                new Color("102B24"),
                TrainModeStyle.HealAqua,
                TrainModeStyle.WinGreen,
                fontSize: TrainModeStyle.SizeMicro,
                bold: true));
        }
        else if (nextPool != null)
        {
            header.AddChild(TrainModeStyle.MakeBadgePill(
                "Next: Random Pool",
                new Color("102B24"),
                TrainModeStyle.HealAqua,
                TrainModeStyle.HealAqua,
                fontSize: TrainModeStyle.SizeMicro,
                bold: true));
        }
        else if (nowMove != null)
        {
            header.AddChild(TrainModeStyle.MakeBadgePill(
                $"Now: {nowMove.Input.Title}",
                new Color("2B2413"),
                TrainModeStyle.Gold,
                TrainModeStyle.Gold,
                fontSize: TrainModeStyle.SizeMicro,
                bold: true));
        }
        else if (guide.Moves.Count > 0)
        {
            string t1Name = layout.Nodes.FirstOrDefault(n => n.Input.IsInitial)?.Input.Title ?? guide.Moves[0].DisplayName;
            if (!string.IsNullOrEmpty(t1Name))
            {
                header.AddChild(TrainModeStyle.MakeBadgePill(
                    $"T1: {t1Name}",
                    new Color("10232E"),
                    TrainModeStyle.CardBorder,
                    TrainModeStyle.HealAqua,
                    fontSize: TrainModeStyle.SizeMicro,
                    bold: false));
            }
        }

        return header;
    }

    private static PanelContainer BuildPoolGroupContainer(BehaviorPoolGroupLayout pool, int index)
    {
        var panel = new PanelContainer
        {
            Name = $"TrainModeGraphPool_{index}",
            Position = new Vector2(pool.X, pool.Y),
            CustomMinimumSize = new Vector2(pool.Width, pool.Height),
            Size = new Vector2(pool.Width, pool.Height),
            MouseFilter = MouseFilterEnum.Ignore,
        };

        Color border = pool.IsActiveNext ? PoolActiveBorderColor : PoolIdleBorderColor;
        panel.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            PoolBgColor,
            border,
            borderWidth: pool.IsActiveNext ? 2 : 1,
            radius: 10,
            padH: 10,
            padV: 6));

        var vbox = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        panel.AddChild(vbox);

        var topRow = new HBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            CustomMinimumSize = new Vector2(0f, 22f),
        };
        topRow.AddThemeConstantOverride("separation", 6);

        var titleLbl = new Label
        {
            Text = pool.Title.ToUpperInvariant(),
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(
            titleLbl,
            13,
            pool.IsActiveNext ? TrainModeStyle.HealAqua : TrainModeStyle.MutedGray,
            bold: true);
        topRow.AddChild(titleLbl);

        if (pool.IsActiveNext)
        {
            topRow.AddChild(TrainModeStyle.MakeBadgePill(
                "NEXT",
                new Color("0E3229"),
                TrainModeStyle.HealAqua,
                TrainModeStyle.WinGreen,
                fontSize: 12,
                bold: true));
        }
        else if (pool.IsInitial)
        {
            topRow.AddChild(TrainModeStyle.MakeBadgePill(
                "T1",
                new Color("102633"),
                TrainModeStyle.HealAqua,
                TrainModeStyle.HealAqua,
                fontSize: 12,
                bold: true));
        }

        vbox.AddChild(topRow);
        return panel;
    }

    private static PanelContainer BuildNodeCard(BehaviorGraphNodeLayout nodeLayout, int? ascensionLevel, int index)
    {
        BehaviorGraphNodeInput node = nodeLayout.Input;
        var card = new PanelContainer
        {
            Name = $"TrainModeGraphNode_{index}",
            Position = new Vector2(nodeLayout.X, nodeLayout.Y),
            CustomMinimumSize = new Vector2(nodeLayout.Width, nodeLayout.Height),
            Size = new Vector2(nodeLayout.Width, nodeLayout.Height),
            MouseFilter = MouseFilterEnum.Ignore,
        };

        if (node.Kind != BehaviorNodeKind.Move)
        {
            Color branchBorder = node.IsCurrent ? TrainModeStyle.Gold
                : (node.IsNext ? TrainModeStyle.HealAqua : TrainModeStyle.WarnAmber);
            card.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
                BranchBgColor,
                branchBorder,
                borderWidth: 2,
                radius: 12,
                padH: 10,
                padV: 6));

            var centerBox = new VBoxContainer
            {
                MouseFilter = MouseFilterEnum.Ignore,
                Alignment = BoxContainer.AlignmentMode.Center,
            };
            var lbl = new Label
            {
                Text = node.Title,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            TrainModeStyle.ApplyLabelStyle(lbl, 15, branchBorder, bold: true);
            centerBox.AddChild(lbl);

            var sub = new Label
            {
                Text = node.DetailText,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            TrainModeStyle.ApplyLabelStyle(sub, 13, TrainModeStyle.MutedGray);
            centerBox.AddChild(sub);

            card.AddChild(centerBox);
            return card;
        }

        Color accent = IntentAccentColor(node.IntentKind);
        Color bg = node.IsCurrent
            ? CardBgCurrent
            : (node.IsBlockedNextTurn
                ? CardBgBlocked
                : (node.IsNext ? CardBgNext : CardBgDefault));

        Color outerBorder = node.IsCurrent
            ? TrainModeStyle.Gold
            : (node.IsNext && !node.IsBlockedNextTurn
                ? TrainModeStyle.WinGreen
                : new Color("254252"));

        var style = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = outerBorder,
            BorderWidthLeft = 4,
            BorderWidthTop = node.IsCurrent || (node.IsNext && !node.IsBlockedNextTurn) ? 2 : 1,
            BorderWidthRight = node.IsCurrent || (node.IsNext && !node.IsBlockedNextTurn) ? 2 : 1,
            BorderWidthBottom = node.IsCurrent || (node.IsNext && !node.IsBlockedNextTurn) ? 2 : 1,
            CornerRadiusBottomLeft = 8,
            CornerRadiusBottomRight = 8,
            CornerRadiusTopLeft = 8,
            CornerRadiusTopRight = 8,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 7,
            ContentMarginBottom = 7,
        };
        if (!node.IsCurrent && !(node.IsNext && !node.IsBlockedNextTurn))
        {
            // Give subtle intent tint border on non-active cards; draw thick left bar overlay via custom StyleBox trick:
            style.BorderColor = accent with { A = node.IsBlockedNextTurn ? 0.35f : 0.78f };
        }
        card.AddThemeStyleboxOverride("panel", style);

        var body = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        body.AddThemeConstantOverride("separation", 3);
        card.AddChild(body);

        // Row 1: Intent Icon(s) + Title + State Pill
        var titleRow = new HBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        titleRow.AddThemeConstantOverride("separation", 5);

        bool addedAnyIcon = false;
        if (node.Intents != null)
        {
            int iconLimit = Math.Min(2, node.Intents.Count);
            for (int k = 0; k < iconLimit; k++)
            {
                BehaviorIntentSpec spec = node.Intents[k];
                int dmg = spec.LiveDamage >= 0 ? spec.LiveDamage : spec.BaseDamage;
                Texture2D? tex = TryLoadIntentTexture(spec.IntentTypeInt, dmg);
                if (tex != null)
                {
                    var rect = new TextureRect
                    {
                        Texture = tex,
                        CustomMinimumSize = new Vector2(22f, 22f),
                        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                        MouseFilter = MouseFilterEnum.Ignore,
                        Modulate = node.IsBlockedNextTurn ? new Color(1f, 1f, 1f, 0.45f) : Colors.White,
                    };
                    titleRow.AddChild(rect);
                    addedAnyIcon = true;
                }
            }
        }
        if (!addedAnyIcon)
        {
            var dot = new Label
            {
                Text = IntentGlyphFallback(node.IntentKind),
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            TrainModeStyle.ApplyLabelStyle(dot, 15, accent, bold: true);
            titleRow.AddChild(dot);
        }

        var moveTitle = new Label
        {
            Text = node.Title,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        TrainModeStyle.ApplyLabelStyle(
            moveTitle,
            16,
            node.IsBlockedNextTurn ? TrainModeStyle.MutedGray : TrainModeStyle.Cream,
            bold: true);
        titleRow.AddChild(moveTitle);

        if (node.IsCurrent)
        {
            titleRow.AddChild(TrainModeStyle.MakeBadgePill(
                "NOW",
                new Color("382B11"),
                TrainModeStyle.Gold,
                TrainModeStyle.Gold,
                fontSize: 12,
                bold: true));
        }
        else if (node.IsNext && !node.IsBlockedNextTurn)
        {
            titleRow.AddChild(TrainModeStyle.MakeBadgePill(
                "NEXT",
                new Color("0E3229"),
                TrainModeStyle.WinGreen,
                TrainModeStyle.WinGreen,
                fontSize: 12,
                bold: true));
        }
        else if (node.IsInitial)
        {
            titleRow.AddChild(TrainModeStyle.MakeBadgePill(
                "T1",
                new Color("102633"),
                TrainModeStyle.HealAqua,
                TrainModeStyle.HealAqua,
                fontSize: 12,
                bold: true));
        }
        else if (node.MustPerformOnce)
        {
            titleRow.AddChild(TrainModeStyle.MakeBadgePill(
                "ONCE",
                new Color("2E2212"),
                TrainModeStyle.WarnAmber,
                TrainModeStyle.WarnAmber,
                fontSize: 12,
                bold: false));
        }
        body.AddChild(titleRow);

        // Row 2: Intent Headline (live damage, repeat hits, buff/debuff/block)
        string headlineText = FormatIntentHeadline(node);
        var headlineLbl = new Label
        {
            Text = headlineText,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        Color headlineColor = node.IsBlockedNextTurn ? TrainModeStyle.MutedGray : accent;
        TrainModeStyle.ApplyLabelStyle(headlineLbl, 15, headlineColor, bold: true);
        body.AddChild(headlineLbl);

        // Row 3: Cleaned effect detail
        string detail = MonsterPatternLogic.FormatCombatEffect(node.DetailText, ascensionLevel);
        if (!string.IsNullOrEmpty(detail))
        {
            var detailLbl = new Label
            {
                Text = detail,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                MouseFilter = MouseFilterEnum.Ignore,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            TrainModeStyle.ApplyLabelStyle(
                detailLbl,
                14,
                node.IsBlockedNextTurn ? new Color("6A7785") : TrainModeStyle.LightSlate);
            body.AddChild(detailLbl);
        }

        // Row 4: Pool Odds & Lockout Rules
        if (!string.IsNullOrEmpty(node.PoolOddsText) || !string.IsNullOrEmpty(node.PoolRuleText))
        {
            var poolRow = new HBoxContainer
            {
                MouseFilter = MouseFilterEnum.Ignore,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            poolRow.AddThemeConstantOverride("separation", 6);

            if (!string.IsNullOrEmpty(node.PoolOddsText))
            {
                string oddsLabel = node.IsBlockedNextTurn && !string.IsNullOrEmpty(node.BlockedReason)
                    ? $"0% ({node.BlockedReason})"
                    : node.PoolOddsText;
                Color oddsFg = node.IsBlockedNextTurn
                    ? TrainModeStyle.LossCoral
                    : (node.IsNext ? TrainModeStyle.WinGreen : TrainModeStyle.HealAqua);
                Color oddsBg = node.IsBlockedNextTurn ? new Color("2B1519") : new Color("102630");
                Color oddsBorder = node.IsBlockedNextTurn ? TrainModeStyle.LossCoral : oddsFg with { A = 0.65f };

                poolRow.AddChild(TrainModeStyle.MakeBadgePill(
                    oddsLabel,
                    oddsBg,
                    oddsBorder,
                    oddsFg,
                    fontSize: 12,
                    bold: true));
            }

            if (!string.IsNullOrEmpty(node.PoolRuleText) &&
                (!node.IsBlockedNextTurn || string.IsNullOrEmpty(node.BlockedReason) ||
                 !node.PoolRuleText.Contains(node.BlockedReason, StringComparison.OrdinalIgnoreCase)))
            {
                var ruleLbl = new Label
                {
                    Text = node.PoolRuleText,
                    VerticalAlignment = VerticalAlignment.Center,
                    MouseFilter = MouseFilterEnum.Ignore,
                    ClipText = true,
                    TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                    SizeFlagsHorizontal = SizeFlags.ExpandFill,
                };
                TrainModeStyle.ApplyLabelStyle(ruleLbl, 12, TrainModeStyle.MutedGray);
                poolRow.AddChild(ruleLbl);
            }

            body.AddChild(poolRow);
        }

        return card;
    }

    private static string FormatIntentHeadline(BehaviorGraphNodeInput node)
    {
        if (node.Intents != null && node.Intents.Count > 0)
        {
            var parts = new List<string>(node.Intents.Count);
            foreach (BehaviorIntentSpec spec in node.Intents)
            {
                if (spec.IsAttack && spec.LiveDamage >= 0)
                {
                    string rep = spec.Repeats > 1 ? $"×{spec.Repeats}" : "";
                    string mod = spec.BaseDamage >= 0 && spec.LiveDamage != spec.BaseDamage
                        ? $" (base {spec.BaseDamage})"
                        : "";
                    parts.Add($"Attack {spec.LiveDamage}{rep}{mod}");
                }
                else
                {
                    parts.Add(spec.Label);
                }
            }
            return string.Join(" + ", parts);
        }

        return string.IsNullOrEmpty(node.IntentBadge) ? "Special" : node.IntentBadge;
    }

    private static void DrawSingleEdge(Control canvas, BehaviorGraphEdgeLayout edge, float totalWidth, StyleBoxFlat pillStyle)
    {
        Vector2 start = new(edge.StartX, edge.StartY);
        Vector2 end = new(edge.EndX, edge.EndY);

        Color color = edge.IsHighlighted
            ? EdgeHighlightColor
            : (edge.IsBranchOption
                ? EdgeBranchColor
                : (edge.IsLoopBack ? EdgeLoopColor : EdgeForwardColor));
        float width = edge.IsHighlighted ? 3.0f : (edge.IsLoopBack ? 1.9f : 2.3f);
        bool dashed = edge.IsBranchOption || edge.IsLoopBack;

        Vector2 arrowTangent;
        Vector2 labelCenter;

        if (edge.IsLoopBack)
        {
            (Vector2[] pts, Vector2 tan, Vector2 mid) = BuildLoopBackPolyline(start, end, edge, totalWidth);
            arrowTangent = tan;
            labelCenter = mid;

            if (edge.IsHighlighted)
                DrawCurvePolyline(canvas, pts, EdgeHighlightGlow, 6.2f, dashed: false);
            DrawCurvePolyline(canvas, pts, color, width, dashed: dashed && !edge.IsHighlighted);
        }
        else
        {
            Vector2 cp1 = start + SideTangent(edge.FromSide, start, end);
            Vector2 cp2 = end + SideTangent(edge.ToSide, end, start);

            const int segments = 24;
            var pts = new Vector2[segments + 1];
            for (int i = 0; i <= segments; i++)
                pts[i] = CubicBezier(start, cp1, cp2, end, i / (float)segments);

            arrowTangent = end - pts[segments - 2];
            if (arrowTangent.LengthSquared() < 0.001f)
                arrowTangent = end - start;
            labelCenter = CubicBezier(start, cp1, cp2, end, 0.5f);

            if (edge.IsHighlighted)
                DrawCurvePolyline(canvas, pts, EdgeHighlightGlow, 6.4f, dashed: false);
            DrawCurvePolyline(canvas, pts, color, width, dashed: dashed && !edge.IsHighlighted);
        }

        DrawArrowHead(canvas, end, arrowTangent, color, size: edge.IsHighlighted ? 9.5f : 8f);

        if (!string.IsNullOrEmpty(edge.Label))
        {
            DrawEdgeLabelPill(canvas, labelCenter, edge.Label, pillStyle, edge.IsHighlighted ? EdgeHighlightColor : (edge.IsBranchOption ? TrainModeStyle.WarnAmber : TrainModeStyle.Cream));
        }
    }

    private static (Vector2[] Points, Vector2 EndTangent, Vector2 LabelMid) BuildLoopBackPolyline(
        Vector2 start,
        Vector2 end,
        BehaviorGraphEdgeLayout edge,
        float totalWidth)
    {
        float cornerR = 12f;
        var pts = new List<Vector2>();

        // Case 1: Lower-band -> upper-band loop-back routed cleanly inside BandGap corridor (never crossing Band 1 nodes).
        if (edge.FromSide == BehaviorEdgeSide.Top && edge.ToSide == BehaviorEdgeSide.Bottom)
        {
            float corridorY = (start.Y + end.Y) * 0.5f + ((edge.CurveLane % 3) - 1) * 14f;
            Vector2 c1 = new(start.X, corridorY);
            Vector2 c2 = new(end.X, corridorY);
            AppendRoundedCorners(pts, new[] { start, c1, c2, end }, cornerR);
            return (pts.ToArray(), new Vector2(0f, end.Y - c2.Y), new Vector2((start.X + end.X) * 0.5f, corridorY));
        }

        // Case 2: Self-loop (Right -> tight outer loop -> Bottom).
        if (string.Equals(edge.FromId, edge.ToId, StringComparison.Ordinal))
        {
            float swingX = MathF.Min(totalWidth - 10f, start.X + 26f + edge.CurveLane * 10f);
            float loopY = MathF.Max(start.Y + 26f, end.Y + 18f);
            Vector2 c1 = new(swingX, start.Y);
            Vector2 c2 = new(swingX, loopY);
            Vector2 c3 = new(end.X, loopY);
            AppendRoundedCorners(pts, new[] { start, c1, c2, c3, end }, 10f);
            return (pts.ToArray(), new Vector2(0f, end.Y - c3.Y), new Vector2(swingX, (start.Y + loopY) * 0.5f));
        }

        float channelY = edge.GlobalLoopBottomY + 18f + edge.CurveLane * 26f;

        // Case 3: Row 0 above Row 1 loop-back exiting Left or Right outer gutter down to global loop channel.
        if (edge.FromSide == BehaviorEdgeSide.Right || edge.FromSide == BehaviorEdgeSide.Left)
        {
            float gutterX = edge.FromSide == BehaviorEdgeSide.Right
                ? MathF.Min(totalWidth - 10f, start.X + 24f + edge.CurveLane * 12f)
                : MathF.Max(10f, start.X - 24f - edge.CurveLane * 12f);
            Vector2 c1 = new(gutterX, start.Y);
            Vector2 c2 = new(gutterX, channelY);
            Vector2 c3 = new(end.X, channelY);
            AppendRoundedCorners(pts, new[] { start, c1, c2, c3, end }, cornerR);
            return (pts.ToArray(), new Vector2(0f, end.Y - c3.Y), new Vector2((gutterX + end.X) * 0.5f, channelY));
        }

        // Case 4: Same-band Bottom -> global bottom channel -> Bottom.
        if (MathF.Abs(start.X - end.X) < 12f)
        {
            float swingX = MathF.Min(totalWidth - 10f, start.X + 44f + edge.CurveLane * 14f);
            Vector2 c1 = new(start.X, channelY);
            Vector2 c2 = new(swingX, channelY);
            Vector2 c3 = new(end.X, MathF.Max(end.Y + 14f, channelY - 10f));
            AppendRoundedCorners(pts, new[] { start, c1, c2, c3, end }, cornerR);
            return (pts.ToArray(), end - c3, new Vector2((start.X + swingX) * 0.5f, channelY));
        }

        Vector2 b1 = new(start.X, channelY);
        Vector2 b2 = new(end.X, channelY);
        AppendRoundedCorners(pts, new[] { start, b1, b2, end }, cornerR);
        return (pts.ToArray(), new Vector2(0f, end.Y - b2.Y), new Vector2((start.X + end.X) * 0.5f, channelY));
    }

    private static void AppendRoundedCorners(List<Vector2> outPts, Vector2[] corners, float radius)
    {
        outPts.Add(corners[0]);
        for (int i = 1; i < corners.Length - 1; i++)
        {
            Vector2 prev = corners[i - 1];
            Vector2 cur = corners[i];
            Vector2 next = corners[i + 1];

            Vector2 inVec = cur - prev;
            Vector2 outVec = next - cur;
            float inLen = inVec.Length();
            float outLen = outVec.Length();
            if (inLen < 1f || outLen < 1f)
            {
                outPts.Add(cur);
                continue;
            }

            float r = MathF.Min(radius, MathF.Min(inLen, outLen) * 0.45f);
            Vector2 pEnter = cur - inVec.Normalized() * r;
            Vector2 pExit = cur + outVec.Normalized() * r;
            const int arcSteps = 5;
            for (int k = 0; k <= arcSteps; k++)
            {
                float t = k / (float)arcSteps;
                float u = 1f - t;
                Vector2 pt = (u * u) * pEnter + (2f * u * t) * cur + (t * t) * pExit;
                outPts.Add(pt);
            }
        }
        outPts.Add(corners[^1]);
    }

    private static Vector2 SideTangent(BehaviorEdgeSide side, Vector2 anchor, Vector2 other)
    {
        float dist = (other - anchor).Length();
        float handle = Math.Clamp(dist * 0.42f, 26f, 96f);
        return side switch
        {
            BehaviorEdgeSide.Left => new Vector2(-handle, 0f),
            BehaviorEdgeSide.Right => new Vector2(handle, 0f),
            BehaviorEdgeSide.Top => new Vector2(0f, -handle),
            BehaviorEdgeSide.Bottom => new Vector2(0f, handle),
            _ => Vector2.Zero,
        };
    }

    private static Vector2 CubicBezier(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float u = 1f - t;
        return (u * u * u) * p0
             + (3f * u * u * t) * p1
             + (3f * u * t * t) * p2
             + (t * t * t) * p3;
    }

    private static void DrawCurvePolyline(Control canvas, Vector2[] pts, Color color, float width, bool dashed)
    {
        if (pts.Length < 2)
            return;
        if (!dashed)
        {
            canvas.DrawPolyline(pts, color, width, antialiased: true);
            return;
        }

        const float dashLen = 8f;
        const float gapLen = 5f;
        float accum = 0f;
        bool drawing = true;
        for (int i = 0; i < pts.Length - 1; i++)
        {
            Vector2 a = pts[i];
            Vector2 b = pts[i + 1];
            Vector2 delta = b - a;
            float segLen = delta.Length();
            if (segLen < 0.01f)
                continue;
            Vector2 dir = delta / segLen;
            float pos = 0f;
            while (pos < segLen)
            {
                float target = (drawing ? dashLen : gapLen) - accum;
                float step = MathF.Min(target, segLen - pos);
                if (drawing && step > 0.4f)
                    canvas.DrawLine(a + dir * pos, a + dir * (pos + step), color, width, antialiased: true);
                pos += step;
                accum += step;
                if (accum >= (drawing ? dashLen : gapLen) - 0.01f)
                {
                    accum = 0f;
                    drawing = !drawing;
                }
            }
        }
    }

    private static void DrawArrowHead(Control canvas, Vector2 tip, Vector2 direction, Color color, float size)
    {
        if (direction.LengthSquared() < 0.001f)
            return;
        Vector2 dir = direction.Normalized();
        Vector2 perp = new(-dir.Y, dir.X);
        Vector2 p1 = tip - dir * size + perp * (size * 0.48f);
        Vector2 p2 = tip - dir * size - perp * (size * 0.48f);
        canvas.DrawColoredPolygon(new[] { tip, p1, p2 }, color);
    }

    private static void DrawEdgeLabelPill(Control canvas, Vector2 center, string label, StyleBoxFlat pillStyle, Color textColor)
    {
        Font? font = TrainModeStyle.FontBold ?? TrainModeStyle.FontRegular;
        if (font == null)
            return;

        const int fontSize = 12;
        Vector2 textSize = font.GetStringSize(label, HorizontalAlignment.Left, -1f, fontSize);
        float pillW = textSize.X + 12f;
        float pillH = textSize.Y + 4f;
        var rect = new Rect2(center.X - pillW * 0.5f, center.Y - pillH * 0.5f, pillW, pillH);

        pillStyle.Draw(canvas.GetCanvasItem(), rect);
        Vector2 textPos = new(rect.Position.X + 6f, rect.Position.Y + pillH - 4f);
        canvas.DrawString(font, textPos, label, HorizontalAlignment.Left, -1f, fontSize, textColor);
    }

    private void PositionSmartly(Control anchorControl, float panelW, float panelH, bool isCombatHover)
    {
        Vector2 vp = GetViewport()?.GetVisibleRect().Size ?? new Vector2(1920f, 1080f);
        float minY = isCombatHover ? CombatTopClearance : ScreenEdgeMargin;
        float maxYBottom = isCombatHover ? (vp.Y - CombatBottomHandClearance) : (vp.Y - ScreenEdgeMargin);

        Rect2 anchorRect = anchorControl.GetGlobalRect();
        if (isCombatHover)
        {
            // Protect the hovered creature's live intent icon above its headbox and HP bar below.
            anchorRect = new Rect2(
                anchorRect.Position.X - 18f,
                anchorRect.Position.Y - 82f,
                anchorRect.Size.X + 36f,
                anchorRect.Size.Y + 110f);
        }

        var obstacles = new List<Rect2> { anchorRect };
        Node? hoverContainer = NGame.Instance?.HoverTipsContainer;
        if (hoverContainer != null && GodotObject.IsInstanceValid(hoverContainer))
            CollectHoverTipObstacleRects(hoverContainer, vp, obstacles);

        var candidates = new List<Vector2>();
        if (isCombatHover)
        {
            // Prefer open upper-battlefield left / upper-center zone first, then beside anchor, never obscuring tips/enemy.
            candidates.Add(new Vector2(28f, minY));
            candidates.Add(new Vector2(Math.Max(28f, (vp.X - panelW) * 0.36f), minY));
            candidates.Add(new Vector2(anchorRect.Position.X - panelW - 18f, Math.Clamp(anchorRect.Position.Y, minY, maxYBottom - panelH)));
            candidates.Add(new Vector2(anchorRect.End.X + 18f, Math.Clamp(anchorRect.Position.Y, minY, maxYBottom - panelH)));
            candidates.Add(new Vector2(28f, Math.Max(minY, maxYBottom - panelH)));
            candidates.Add(new Vector2(vp.X - panelW - 28f, minY));
            // Also scan every visible hovertip left/bottom edges to find exact zero-overlap slots.
            foreach (Rect2 tip in obstacles.Skip(1))
            {
                candidates.Add(new Vector2(tip.Position.X - panelW - 14f, minY));
                candidates.Add(new Vector2(tip.Position.X - panelW - 14f, tip.Position.Y));
                candidates.Add(new Vector2(28f, tip.End.Y + 14f));
            }
        }
        else
        {
            candidates.Add(new Vector2(anchorRect.Position.X, anchorRect.End.Y + 12f));
            candidates.Add(new Vector2(anchorRect.End.X + 14f, anchorRect.Position.Y));
            candidates.Add(new Vector2(anchorRect.Position.X - panelW - 14f, anchorRect.Position.Y));
            candidates.Add(new Vector2(anchorRect.Position.X, anchorRect.Position.Y - panelH - 12f));
            candidates.Add(new Vector2((vp.X - panelW) * 0.5f, (vp.Y - panelH) * 0.5f));
        }

        Vector2 bestPos = candidates[0];
        float bestScore = float.MaxValue;

        foreach (Vector2 raw in candidates)
        {
            float cx = Math.Clamp(raw.X, ScreenEdgeMargin, Math.Max(ScreenEdgeMargin, vp.X - panelW - ScreenEdgeMargin));
            float cy = Math.Clamp(raw.Y, minY, Math.Max(minY, maxYBottom - panelH));
            var box = new Rect2(cx, cy, panelW, panelH);

            float overlapArea = 0f;
            foreach (Rect2 obs in obstacles)
            {
                if (!box.Intersects(obs))
                    continue;
                Rect2 inter = box.Intersection(obs);
                overlapArea += inter.Size.X * inter.Size.Y;
            }

            // Slight tie-breaker favoring upper-left visibility in combat or directly near anchor in overlays.
            float tieBreaker = isCombatHover
                ? (cy - minY) * 0.25f + cx * 0.1f
                : MathF.Abs(cx - anchorRect.Position.X) * 0.05f;
            float score = overlapArea + tieBreaker;
            if (score < bestScore)
            {
                bestScore = score;
                bestPos = new Vector2(cx, cy);
                if (overlapArea <= 0.1f && !isCombatHover)
                    break;
            }
        }

        GlobalPosition = bestPos;
    }

    private static void CollectHoverTipObstacleRects(Node root, Vector2 vp, List<Rect2> dest)
    {
        foreach (Node tipSetNode in root.GetChildren())
        {
            if (tipSetNode is Control tipSet && GodotObject.IsInstanceValid(tipSet) && tipSet.IsVisibleInTree())
            {
                if (tipSet.Size.X > 10f && tipSet.Size.Y > 10f && tipSet.Size.X < vp.X * 0.85f && tipSet.Size.Y < vp.Y * 0.85f)
                    dest.Add(tipSet.GetGlobalRect().Grow(10f));

                // NHoverTipSet often keeps Size == (0,0) and aligns its child VFlowContainer / card container via Position.
                foreach (Node subNode in tipSet.GetChildren())
                {
                    if (subNode is Control sub && GodotObject.IsInstanceValid(sub) && sub.IsVisibleInTree() &&
                        sub.Size.X > 10f && sub.Size.Y > 10f && sub.Size.X < vp.X * 0.85f && sub.Size.Y < vp.Y * 0.85f)
                    {
                        dest.Add(sub.GetGlobalRect().Grow(10f));
                    }
                }
            }
        }
    }

    private static (BehaviorGraphNodeInput[] Nodes, BehaviorGraphEdgeInput[] Edges) BuildGraphInputs(MonsterGuide guide, string? currentStateId)
    {
        var nodes = new List<BehaviorGraphNodeInput>();
        var edges = new List<BehaviorGraphEdgeInput>();
        var moveIds = new HashSet<string>(StringComparer.Ordinal);
        var branchIds = new HashSet<string>(StringComparer.Ordinal);

        if (guide.StructuredBranches != null)
        {
            foreach (MonsterBranchGuide br in guide.StructuredBranches)
                branchIds.Add(br.BranchId);
        }

        foreach (MonsterMoveGuide mv in guide.Moves)
        {
            moveIds.Add(mv.StateId);
            string title = string.IsNullOrEmpty(mv.DisplayName)
                ? MonsterPatternLogic.HumanizeStateName(mv.StateId)
                : mv.DisplayName;
            IReadOnlyList<BehaviorIntentSpec>? specs = mv.IntentSpecs?.Select(s => new BehaviorIntentSpec(
                (int)s.IntentType,
                s.Label,
                s.LiveDamage,
                s.BaseDamage,
                s.Repeats,
                s.LiveDamage >= 0 || s.BaseDamage >= 0)).ToArray();

            string detail = MonsterPatternLogic.FormatCombatEffect(mv.ExtractedDetails, guide.AscensionLevel);
            nodes.Add(new BehaviorGraphNodeInput(
                mv.StateId,
                title,
                mv.IntentsSummary,
                detail,
                BehaviorNodeKind.Move,
                ToBehaviorIntentKind(mv.PrimaryIntent),
                mv.NextStateId,
                mv.MustPerformOnce,
                string.Equals(mv.StateId, guide.InitialStateId, StringComparison.Ordinal),
                !string.IsNullOrEmpty(currentStateId) && string.Equals(mv.StateId, currentStateId, StringComparison.Ordinal),
                Intents: specs));
        }

        if (guide.StructuredBranches != null)
        {
            foreach (MonsterBranchGuide br in guide.StructuredBranches)
            {
                bool brIsCurrent = !string.IsNullOrEmpty(currentStateId) && string.Equals(br.BranchId, currentStateId, StringComparison.Ordinal);
                bool brIsInit = string.Equals(br.BranchId, guide.InitialStateId, StringComparison.Ordinal);

                if (br.IsRandom)
                {
                    var rules = br.RandomOptions.Select(o => new BehaviorRandomRule(
                        o.StateId,
                        o.Probability,
                        ToBehaviorRepeatType(o.RepeatType),
                        o.MaxTimes,
                        o.Cooldown,
                        o.RawWeight)).ToArray();

                    nodes.Add(new BehaviorGraphNodeInput(
                        br.BranchId,
                        "Random Pick",
                        "RNG",
                        "Weighted pool",
                        BehaviorNodeKind.RandomBranch,
                        BehaviorIntentKind.Unknown,
                        "",
                        false,
                        brIsInit,
                        brIsCurrent,
                        RandomRules: rules));

                    foreach (MonsterRandomOption opt in br.RandomOptions)
                    {
                        if (!moveIds.Contains(opt.StateId) && !branchIds.Contains(opt.StateId))
                            continue;
                        string pct = $"{opt.Probability * 100.0:0.#}%";
                        string label = string.IsNullOrEmpty(opt.RuleText) ? pct : $"{pct} · {opt.RuleText}";
                        edges.Add(new BehaviorGraphEdgeInput(br.BranchId, opt.StateId, label, IsLoopBack: false, IsBranchOption: true));
                    }
                }
                else
                {
                    Dictionary<string, string> perTargetCond = MonsterPatternLogic.ParsePerTargetBranchConditions(guide.RawBranchConditions, br.BranchId);
                    IReadOnlyList<string> rawTargets = (br.ConditionalTargetIds != null && br.ConditionalTargetIds.Count > 0)
                        ? br.ConditionalTargetIds
                        : (perTargetCond.Count > 0 ? perTargetCond.Keys.ToArray() : br.ConditionalTargets);

                    nodes.Add(new BehaviorGraphNodeInput(
                        br.BranchId,
                        "Check",
                        "Branch",
                        perTargetCond.Count > 0 ? "Condition" : "State gate",
                        BehaviorNodeKind.ConditionalBranch,
                        BehaviorIntentKind.Unknown,
                        "",
                        false,
                        brIsInit,
                        brIsCurrent));

                    foreach (string targetId in rawTargets)
                    {
                        if (!moveIds.Contains(targetId) && !branchIds.Contains(targetId))
                            continue;
                        string condLabel = perTargetCond.TryGetValue(targetId, out string? c) ? c : "if match";
                        edges.Add(new BehaviorGraphEdgeInput(br.BranchId, targetId, condLabel, IsLoopBack: false, IsBranchOption: true));
                    }
                }
            }
        }

        foreach (MonsterMoveGuide mv in guide.Moves)
        {
            if (string.IsNullOrEmpty(mv.NextStateId))
                continue;
            if (!moveIds.Contains(mv.NextStateId) && !branchIds.Contains(mv.NextStateId))
                continue;
            edges.Add(new BehaviorGraphEdgeInput(mv.StateId, mv.NextStateId, "", IsLoopBack: false, IsBranchOption: false));
        }

        return (nodes.ToArray(), edges.ToArray());
    }

    private static Texture2D? TryLoadIntentTexture(int intentTypeInt, int damage)
    {
        string inner = intentTypeInt switch
        {
            0 => damage switch
            {
                >= 40 => "atlases/intent_atlas.sprites/attack/intent_attack_5.tres",
                >= 20 => "atlases/intent_atlas.sprites/attack/intent_attack_4.tres",
                >= 10 => "atlases/intent_atlas.sprites/attack/intent_attack_3.tres",
                >= 5 => "atlases/intent_atlas.sprites/attack/intent_attack_2.tres",
                _ => "atlases/intent_atlas.sprites/attack/intent_attack_1.tres",
            },
            1 => "atlases/intent_atlas.sprites/intent_buff.tres",
            2 or 3 => "atlases/intent_atlas.sprites/intent_debuff.tres",
            4 => "atlases/intent_atlas.sprites/intent_defend.tres",
            5 => "atlases/intent_atlas.sprites/intent_escape.tres",
            6 => "atlases/intent_atlas.sprites/intent_heal.tres",
            8 => "atlases/intent_atlas.sprites/intent_summon.tres",
            9 => "atlases/intent_atlas.sprites/intent_sleep.tres",
            10 => "atlases/intent_atlas.sprites/intent_stun.tres",
            11 => "atlases/intent_atlas.sprites/intent_status_card.tres",
            12 => "atlases/intent_atlas.sprites/intent_card_debuff.tres",
            13 => "atlases/intent_atlas.sprites/intent_death_blow.tres",
            _ => "atlases/intent_atlas.sprites/intent_unknown.tres",
        };

        if (IntentTextureCache.TryGetValue(inner, out Texture2D? cached))
            return cached;

        Texture2D? loaded = TryLoadImageInner(inner);
        if (loaded == null && intentTypeInt == 0)
            loaded = TryLoadImageInner("atlases/intent_atlas.sprites/intent_attack.tres");

        IntentTextureCache[inner] = loaded;
        return loaded;
    }

    private static Texture2D? TryLoadImageInner(string inner)
    {
        try
        {
            string resPath = ImageHelper.GetImagePath(inner);
            if (ResourceLoader.Exists(resPath))
                return GD.Load<Texture2D>(resPath);
            if (LoggedMissingTextures.Add(resPath))
                MegaCrit.Sts2.Core.Logging.Log.Info($"[TrainingMode] Intent sprite missing: {resPath}");
        }
        catch
        {
            // Ignore in headless tests without full Godot resource tree.
        }
        return null;
    }

    private static Color IntentAccentColor(BehaviorIntentKind kind) => kind switch
    {
        BehaviorIntentKind.Attack or BehaviorIntentKind.MultiAttack => TrainModeStyle.LossCoral,
        BehaviorIntentKind.Block => TrainModeStyle.HealAqua,
        BehaviorIntentKind.Buff => TrainModeStyle.Gold,
        BehaviorIntentKind.Debuff or BehaviorIntentKind.Status => new Color("BA8EFF"),
        BehaviorIntentKind.Summon => TrainModeStyle.WinGreen,
        BehaviorIntentKind.Escape or BehaviorIntentKind.Sleep => TrainModeStyle.MutedGray,
        _ => TrainModeStyle.Cream,
    };

    private static string IntentGlyphFallback(BehaviorIntentKind kind) => kind switch
    {
        BehaviorIntentKind.Attack => "⚔",
        BehaviorIntentKind.MultiAttack => "⚔+",
        BehaviorIntentKind.Block => "🛡",
        BehaviorIntentKind.Buff => "▲",
        BehaviorIntentKind.Debuff => "▼",
        BehaviorIntentKind.Status => "✦",
        BehaviorIntentKind.Summon => "✚",
        BehaviorIntentKind.Escape => "➜",
        BehaviorIntentKind.Sleep => "☾",
        _ => "•",
    };

    private static BehaviorIntentKind ToBehaviorIntentKind(MoveIntentKind kind) => kind switch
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

    private static BehaviorRepeatType ToBehaviorRepeatType(MoveRepeatType repeat) => repeat switch
    {
        MoveRepeatType.CannotRepeat => BehaviorRepeatType.CannotRepeat,
        MoveRepeatType.UseOnlyOnce => BehaviorRepeatType.UseOnlyOnce,
        MoveRepeatType.CanRepeatXTimes => BehaviorRepeatType.CanRepeatXTimes,
        MoveRepeatType.CanRepeatForever => BehaviorRepeatType.CanRepeatForever,
        _ => BehaviorRepeatType.CanRepeatForever,
    };
}

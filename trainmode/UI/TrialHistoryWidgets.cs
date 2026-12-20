using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using TrainMode.Core;

namespace TrainMode.UI;

internal enum ActionButtonRole
{
    SafeTest,
    RealCommit,
    Neutral,
}

internal enum TablePresentationContext
{
    Staging,
    Refight,
    WhatIf,
}

internal static class TrainModeStyle
{
    // Keep columns and their headers in one scrollable area. The screen's
    // controls stay reachable even when trial rows exceed the viewport.
    internal static VBoxContainer AddResultsScroll(Control parent)
    {
        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
        };
        var contents = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        contents.AddThemeConstantOverride("separation", 10);
        parent.AddChild(scroll);
        scroll.AddChild(contents);
        return contents;
    }

    internal const int SizePageTitle = 30;
    internal const int SizeSectionHeader = 22;
    internal const int SizeActionButton = 20;
    internal const int SizeBody = 19;
    internal const int SizeTableHeader = 18;
    internal const int SizeTableCell = 18;
    internal const int SizeCaption = 16;
    internal const int SizeMicro = 15;

    internal static readonly Color Cream = StsColors.cream;
    internal static readonly Color Gold = StsColors.gold;
    internal static readonly Color WinGreen = new("72E09B");
    internal static readonly Color HealAqua = StsColors.aqua;
    internal static readonly Color WarnAmber = StsColors.orange;
    internal static readonly Color LossCoral = new("FF8A65");
    internal static readonly Color LossRed = StsColors.red;
    internal static readonly Color PotionBlue = StsColors.blue;
    internal static readonly Color MutedGray = new("9AA6B8");
    internal static readonly Color LightSlate = new("DCE4EE");
    internal static readonly Color SubtleShadow = new(0f, 0f, 0f, 0.50f);

    // STS2 slate-teal palette matching hover_tip / run_history / reward screens
    internal static readonly Color BackdropColor = StsColors.screenBackdrop;
    internal static readonly Color FrameBg = new("0F1B22F7");
    internal static readonly Color FrameBorder = new("3A6070");
    internal static readonly Color RowEvenBg = new("101E26");
    internal static readonly Color RowOddBg = new("152630");
    internal static readonly Color RowHoverBg = new("1E3645");
    internal static readonly Color HeaderBg = new("091218");
    internal static readonly Color CardBg = new("0C161D");
    internal static readonly Color CardBorder = new("2D4D5E");
    internal static readonly Color BarTrackBg = StsColors.hpBarBackground;
    internal static readonly Color LatestRowBg = new("282414");
    internal static readonly Color LatestRowHoverBg = new("352F1A");
    internal static readonly Color RealRowBg = new("0E2A33");

    private static readonly StringName ThemeFontKey = new("font");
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
        int fontSize = SizeTableCell)
    {
        Color accent = dimmed ? MutedGray : GetCandidateAccentColor(info);
        Color textColor = dimmed
            ? MutedGray
            : (info.IsReal ? HealAqua : (info.IsBaseline ? LightSlate : Cream));

        if (!showColorMarker && string.IsNullOrEmpty(info.BadgeTag))
            return MakeCellLabel(info.ShortLabel, width, expand, HorizontalAlignment.Left, textColor, fontSize, bold: info.IsReal);

        var row = new HBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = expand ? Control.SizeFlags.ExpandFill : Control.SizeFlags.ShrinkBegin,
            CustomMinimumSize = new Vector2(width, 30f),
        };
        row.AddThemeConstantOverride("separation", 6);

        if (!string.IsNullOrEmpty(info.BadgeTag))
        {
            var pill = new PanelContainer
            {
                MouseFilter = Control.MouseFilterEnum.Ignore,
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            };
            Color pillBg = new(accent.R, accent.G, accent.B, dimmed ? 0.12f : 0.22f);
            Color pillBorder = new(accent.R, accent.G, accent.B, dimmed ? 0.40f : 0.88f);
            pill.AddThemeStyleboxOverride("panel", MakeFlatBox(pillBg, pillBorder, borderWidth: 1, radius: 4, padH: 6, padV: 1));

            var badgeLbl = new Label
            {
                Text = info.BadgeTag,
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            ApplyLabelStyle(badgeLbl, Math.Max(SizeMicro, fontSize - 2), accent, bold: true);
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
                CustomMinimumSize = new Vector2(14f, 30f),
            };
            ApplyLabelStyle(dot, Math.Max(SizeMicro, fontSize - 2), accent);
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
            CustomMinimumSize = new Vector2(60f, 30f),
        };
        ApplyLabelStyle(nameLbl, fontSize, textColor, bold: info.IsReal);
        row.AddChild(nameLbl);
        return row;
    }

    private sealed class FontSlot
    {
        public readonly string PrimaryPath;
        public readonly string? FallbackPath;
        public Font? Cached;
        public bool CheckedMissing;

        public FontSlot(string primaryPath, string? fallbackPath = null)
        {
            PrimaryPath = primaryPath;
            FallbackPath = fallbackPath;
        }

        public Font? Get()
        {
            if (Cached != null && GodotObject.IsInstanceValid(Cached))
                return Cached;
            Cached = null;
            if (CheckedMissing)
                return null;
            Cached = TryLoad(PrimaryPath) ?? (FallbackPath != null ? TryLoad(FallbackPath) : null);
            if (Cached == null)
                CheckedMissing = true;
            return Cached != null && GodotObject.IsInstanceValid(Cached) ? Cached : null;
        }

        private static Font? TryLoad(string path)
        {
            try
            {
                if (ResourceLoader.Exists(path))
                    return GD.Load<Font>(path);
            }
            catch
            {
                // Ignore missing/invalid font resource in standalone tests.
            }
            return null;
        }
    }

    private static readonly FontSlot RegularSlot = new("res://themes/kreon_regular_glyph_space_one.tres", "res://themes/kreon_regular_shared.tres");
    private static readonly FontSlot BoldSlot = new("res://themes/kreon_bold_glyph_space_one.tres", "res://themes/kreon_bold_shared.tres");
    private static readonly FontSlot TitleSlot = new("res://themes/spectral_bold_shared.tres", "res://themes/kreon_bold_shared.tres");
    private static readonly FontSlot ItalicSlot = new("res://themes/bitter_medium_italic_glyph_space_one.tres", "res://themes/kreon_regular_shared.tres");

    internal static Font? Font => RegularSlot.Get();
    internal static Font? FontRegular => RegularSlot.Get();
    internal static Font? FontBold => BoldSlot.Get() ?? RegularSlot.Get();
    internal static Font? FontTitle => TitleSlot.Get() ?? FontBold;
    internal static Font? FontItalic => ItalicSlot.Get() ?? RegularSlot.Get();

    internal static void ApplyLabelStyle(
        Label label,
        int fontSize,
        Color color,
        bool bold = false,
        bool titleFont = false,
        bool italic = false,
        int outlineSize = 0,
        Color? outlineColor = null)
    {
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeColorOverride("font_shadow_color", SubtleShadow);
        label.AddThemeConstantOverride("shadow_offset_x", 2);
        label.AddThemeConstantOverride("shadow_offset_y", 2);
        if (outlineSize > 0)
        {
            label.AddThemeConstantOverride("outline_size", outlineSize);
            label.AddThemeColorOverride("font_outline_color", outlineColor ?? new Color("0A171E"));
        }

        Font? chosen = titleFont ? FontTitle : (italic ? FontItalic : (bold ? FontBold : FontRegular));
        if (chosen != null)
            label.AddThemeFontOverride("font", chosen);

        FontType fType = titleFont || bold ? FontType.Bold : (italic ? FontType.Italic : FontType.Regular);
        TryApplyLocaleSubstitution(label, fType);
    }

    internal static void ApplyButtonTextStyle(
        Button button,
        int fontSize,
        Color normalColor,
        Color hoverColor,
        bool bold = true,
        int outlineSize = 0,
        Color? outlineColor = null)
    {
        button.AddThemeFontSizeOverride("font_size", fontSize);
        button.AddThemeColorOverride("font_color", normalColor);
        button.AddThemeColorOverride("font_hover_color", hoverColor);
        button.AddThemeColorOverride("font_pressed_color", hoverColor);
        button.AddThemeColorOverride("font_focus_color", hoverColor);
        button.AddThemeColorOverride("font_disabled_color", new Color("6A7785"));
        button.AddThemeColorOverride("font_shadow_color", SubtleShadow);
        button.AddThemeConstantOverride("shadow_offset_x", 2);
        button.AddThemeConstantOverride("shadow_offset_y", 2);
        if (outlineSize > 0)
        {
            button.AddThemeConstantOverride("outline_size", outlineSize);
            button.AddThemeColorOverride("font_outline_color", outlineColor ?? new Color("0A171E"));
        }

        Font? chosen = bold ? FontBold : FontRegular;
        if (chosen != null)
            button.AddThemeFontOverride("font", chosen);

        TryApplyLocaleSubstitution(button, bold ? FontType.Bold : FontType.Regular);
    }

    internal static void ApplyRichTextStyle(RichTextLabel rtl, int fontSize, Color color)
    {
        rtl.AddThemeFontSizeOverride("normal_font_size", fontSize);
        rtl.AddThemeColorOverride("default_color", color);
        if (FontRegular != null)
            rtl.AddThemeFontOverride("normal_font", FontRegular);
        if (FontBold != null)
            rtl.AddThemeFontOverride("bold_font", FontBold);
        TryApplyLocaleSubstitution(rtl, FontType.Regular);
    }

    internal static void StyleActionButton(
        Button btn,
        ActionButtonRole role,
        int fontSize = SizeActionButton,
        float minHeight = 46f,
        int radius = 7,
        int padH = 16,
        int padV = 7)
    {
        (Color normalBg, Color hoverBg, Color pressedBg, Color border, Color text, Color outline, int outlinePx) = role switch
        {
            ActionButtonRole.SafeTest => (
                new Color("10394D"),
                new Color("18526E"),
                new Color("0A2736"),
                new Color("4CC3F0"),
                new Color("EAF9FF"),
                new Color("081E29"),
                4),
            ActionButtonRole.RealCommit => (
                new Color("4A1C24"),
                new Color("632630"),
                new Color("331217"),
                new Color("E06372"),
                new Color("FFF0F2"),
                new Color("260A0E"),
                4),
            _ => (
                new Color("15252E"),
                new Color("203744"),
                new Color("0E1920"),
                new Color("3D5E6E"),
                Cream,
                new Color("0A141A"),
                2),
        };

        if (minHeight > 0f)
        {
            btn.CustomMinimumSize = new Vector2(btn.CustomMinimumSize.X, Math.Max(btn.CustomMinimumSize.Y, minHeight));
        }

        btn.AddThemeStyleboxOverride("normal", MakeFlatBox(normalBg, border, borderWidth: 2, radius: radius, padH: padH, padV: padV));
        btn.AddThemeStyleboxOverride("hover", MakeFlatBox(hoverBg, border, borderWidth: 2, radius: radius, padH: padH, padV: padV));
        btn.AddThemeStyleboxOverride("pressed", MakeFlatBox(pressedBg, border, borderWidth: 2, radius: radius, padH: padH, padV: padV));
        btn.AddThemeStyleboxOverride("focus", MakeFlatBox(hoverBg, Gold, borderWidth: 2, radius: radius, padH: padH, padV: padV));
        btn.AddThemeStyleboxOverride("disabled", MakeFlatBox(new Color("101920"), new Color("253742"), borderWidth: 1, radius: radius, padH: padH, padV: padV));
        ApplyButtonTextStyle(btn, fontSize, text, Cream, bold: true, outlineSize: outlinePx, outlineColor: outline);
    }

    internal static void StyleOptionButton(OptionButton opt, int fontSize = SizeTableCell, float minHeight = 42f)
    {
        opt.CustomMinimumSize = new Vector2(opt.CustomMinimumSize.X, Math.Max(opt.CustomMinimumSize.Y, minHeight));
        opt.AddThemeStyleboxOverride("normal", MakeFlatBox(RowOddBg, CardBorder, borderWidth: 1, radius: 6, padH: 12, padV: 6));
        opt.AddThemeStyleboxOverride("hover", MakeFlatBox(RowHoverBg, Gold, borderWidth: 1, radius: 6, padH: 12, padV: 6));
        opt.AddThemeStyleboxOverride("pressed", MakeFlatBox(HeaderBg, Gold, borderWidth: 1, radius: 6, padH: 12, padV: 6));
        opt.AddThemeStyleboxOverride("focus", MakeFlatBox(RowHoverBg, Gold, borderWidth: 1, radius: 6, padH: 12, padV: 6));
        opt.AddThemeStyleboxOverride("disabled", MakeFlatBox(CardBg, new Color("223540"), borderWidth: 1, radius: 6, padH: 12, padV: 6));
        ApplyButtonTextStyle(opt, fontSize, Cream, Gold, bold: true);

        PopupMenu? popup = opt.GetPopup();
        if (popup != null && GodotObject.IsInstanceValid(popup))
        {
            popup.AddThemeFontSizeOverride("font_size", fontSize);
            if (FontRegular != null)
                popup.AddThemeFontOverride("font", FontRegular);
            popup.AddThemeColorOverride("font_color", Cream);
            popup.AddThemeColorOverride("font_hover_color", Gold);
        }
    }

    internal static void StyleFramePanel(PanelContainer panel, Color? borderColor = null, int radius = 10, int padH = 20, int padV = 16)
    {
        panel.AddThemeStyleboxOverride("panel", MakeFlatBox(
            FrameBg,
            borderColor ?? FrameBorder,
            borderWidth: 2,
            radius: radius,
            padH: padH,
            padV: padV));
    }

    internal static void StyleCardPanel(PanelContainer panel, Color? borderColor = null, int radius = 8, int padH = 14, int padV = 12)
    {
        panel.AddThemeStyleboxOverride("panel", MakeFlatBox(
            CardBg,
            borderColor ?? CardBorder,
            borderWidth: 1,
            radius: radius,
            padH: padH,
            padV: padV));
    }

    internal static PanelContainer MakeBadgePill(string text, Color bg, Color border, Color fg, int fontSize = SizeCaption, bool bold = true)
    {
        var pill = new PanelContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        pill.AddThemeStyleboxOverride("panel", MakeFlatBox(bg, border, borderWidth: 1, radius: 5, padH: 10, padV: 3));
        var lbl = new Label
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        ApplyLabelStyle(lbl, fontSize, fg, bold: bold);
        pill.AddChild(lbl);
        return pill;
    }

    private static void TryApplyLocaleSubstitution(Control control, FontType fontType)
    {
        try
        {
            control.ApplyLocaleFontSubstitution(fontType, ThemeFontKey);
        }
        catch
        {
            // Safe no-op outside full Godot runtime.
        }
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

    internal static Label CreateErrorNotice(string name)
    {
        var notice = new Label
        {
            Name = name,
            Visible = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        ApplyLabelStyle(notice, SizeBody, LossCoral, bold: true);
        return notice;
    }

    internal static void ShowFailure(Label notice, string action, Exception error)
    {
        if (!GodotObject.IsInstanceValid(notice)) return;
        string detail = error is InvalidOperationException ? error.Message : "See the game log for details.";
        notice.Text = $"{action}. {detail} Review your choices and try again.";
        notice.Visible = true;
    }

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

    internal static Color PlotColorForNetHp(int netHpDelta, int startHp)
    {
        if (netHpDelta > 0)
            return HealAqua;
        if (netHpDelta == 0)
            return WinGreen;

        int lost = -netHpDelta;
        double fracLost = startHp > 0 ? lost / (double)startHp : 1.0;
        if (fracLost <= 0.15 && lost <= 8)
            return new Color("FF7373");
        if (fracLost <= 0.35 && lost <= 22)
            return new Color("F55252");
        return LossRed;
    }

    internal static Color AverageChangeColor(double avgNetHpDelta)
    {
        if (avgNetHpDelta > 0.05)
            return HealAqua;
        if (avgNetHpDelta >= -0.05)
            return WinGreen;
        if (avgNetHpDelta >= -8.0)
            return new Color("FF7373");
        if (avgNetHpDelta >= -22.0)
            return new Color("F55252");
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
        int fontSize = SizeTableCell,
        bool bold = false,
        float minHeight = 30f)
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
            CustomMinimumSize = new Vector2(width, minHeight),
        };
        ApplyLabelStyle(lbl, fontSize, color, bold: bold);
        return lbl;
    }

    internal static Control MakeDecimalAlignedCell(
        string text,
        float intWidth,
        float tailWidth,
        Color color,
        int fontSize = SizeTableCell,
        float height = 30f)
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
/// Signed HP distribution for completed independent wins. Deaths, stops, and replays stay visible as counts.
/// </summary>
internal sealed partial class NOutcomeRangeStrip : PanelContainer
{
    private readonly bool _compact;
    private readonly TablePresentationContext _context;
    private readonly Label _recordLabel;
    private readonly Label _hpRangeLabel;
    private readonly HBoxContainer _plotHeaderRow;
    private readonly Label _plotTitleLabel;
    private readonly HBoxContainer _legendGainItem;
    private readonly HBoxContainer _legendRealItem;
    private readonly OutcomeDotPlot _dotPlot;

    internal NOutcomeRangeStrip(bool compact = false, TablePresentationContext context = TablePresentationContext.WhatIf)
    {
        _compact = compact;
        _context = context;
        Name = "TrainModeOutcomeRangeStrip";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Visible = false;
        AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.CardBg, TrainModeStyle.CardBorder, borderWidth: 1, radius: 6, padH: 12, padV: 9));

        var vbox = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 6);
        AddChild(vbox);

        var kpiRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        kpiRow.AddThemeConstantOverride("separation", compact ? 10 : 18);
        vbox.AddChild(kpiRow);

        int kpiSize = compact ? TrainModeStyle.SizeMicro : TrainModeStyle.SizeTableCell;
        _recordLabel = CreateKpiLabel(expand: false, kpiSize, bold: true);
        _hpRangeLabel = CreateKpiLabel(expand: true, kpiSize, bold: false);
        kpiRow.AddChild(_recordLabel);
        kpiRow.AddChild(_hpRangeLabel);

        _plotHeaderRow = new HBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        _plotHeaderRow.AddThemeConstantOverride("separation", 12);
        vbox.AddChild(_plotHeaderRow);

        _plotTitleLabel = CreateKpiLabel(expand: true, TrainModeStyle.SizeMicro, bold: false);
        _plotTitleLabel.AddThemeColorOverride("font_color", TrainModeStyle.MutedGray);
        _plotHeaderRow.AddChild(_plotTitleLabel);

        var legendRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        legendRow.AddThemeConstantOverride("separation", 12);
        _plotHeaderRow.AddChild(legendRow);

        legendRow.AddChild(CreateLegendItem("●", TrainModeStyle.WinGreen, "0 HP"));
        legendRow.AddChild(CreateLegendItem("●", new Color("FF7373"), "Loss"));
        _legendGainItem = CreateLegendItem("●", TrainModeStyle.HealAqua, "Gain");
        _legendGainItem.Visible = false;
        legendRow.AddChild(_legendGainItem);
        legendRow.AddChild(CreateLegendItem("│", TrainModeStyle.Gold, "Average"));
        _legendRealItem = CreateLegendItem("◆", TrainModeStyle.HealAqua, "Real fight");
        _legendRealItem.Visible = false;
        legendRow.AddChild(_legendRealItem);

        _dotPlot = new OutcomeDotPlot(compact)
        {
            CustomMinimumSize = new Vector2(0f, compact ? 58f : 72f),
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
        Visible = history.Count > 0;
        if (!Visible) return;

        // A plot is meaningful only for one loadout. Other choices are compared on
        // separate rows with their own denominators.
        var practice = history.Where(s => !s.IsReal).ToList();
        if (practice.Count != history.Count)
            stats = AltSeedSession.ComputeOutcomeRangeStats(practice);

        var scored = TrialComparison.Scored(practice);
        bool multiple = scored.Select(TrialComparison.Key).Distinct().Take(2).Count() > 1;
        var notes = new List<string>();
        if (stats.EndedEarly != 0) notes.Add($"{stats.EndedEarly} stopped");
        if (stats.Cancelled != 0) notes.Add($"{stats.Cancelled} excluded");
        if (stats.Replays != 0) notes.Add($"{stats.Replays} replayed");
        string extras = string.Join(" · ", notes);
        string record = scored.Count > 0 && scored.All(s => s.Outcome == SandboxOutcome.Completed)
            ? $"{stats.Trials} completed"
            : (stats.Defeats > 0
                ? $"{stats.Wins}/{stats.Trials} wins · {stats.Defeats} deaths"
                : $"{stats.Wins}/{stats.Trials} wins");
        _recordLabel.Text = multiple
            ? "Compare each choice above"
            : (stats.Trials == 0 ? "No completed practice fights yet" : record);
        _recordLabel.AddThemeColorOverride("font_color",
            stats.Defeats > 0 || stats.Trials == 0 ? TrainModeStyle.WarnAmber : TrainModeStyle.Cream);
        var detail = new List<string>();
        if (extras.Length > 0) detail.Add(extras);
        if (!multiple && stats.Trials > 0 && stats.Wins > 0)
        {
            string avgStr = TrialTableLogic.FormatSignedOneDecimal(stats.AvgNetHpDelta);
            detail.Add(stats.Defeats > 0
                ? $"average HP change on wins: {avgStr} HP"
                : $"average HP change: {avgStr} HP");
        }
        _hpRangeLabel.Text = string.Join(" · ", detail);
        _hpRangeLabel.TooltipText = _hpRangeLabel.Text;
        _dotPlot.Visible = !multiple && stats.Wins > 0;
        _plotHeaderRow.Visible = _dotPlot.Visible;
        if (_dotPlot.Visible)
        {
            List<SandboxRunSummary> wins = scored.Where(s => s.IsWin).ToList();
            SandboxRunSummary? matchedReal = realOverlay is { IsReal: true, IsWin: true } && scored.All(s =>
                TrialComparison.Matches(s, realOverlay.EncounterId, realOverlay.EffectiveStateId,
                    realOverlay.StartHp, realOverlay.StartMaxHp, realOverlay.StartGold))
                ? realOverlay
                : null;
            bool hasGain = wins.Any(w => w.NetHpDelta > 0) || (matchedReal?.NetHpDelta > 0);
            _plotTitleLabel.Text = hasGain
                ? "Distribution of HP change in this fight"
                : "Distribution of HP loss in this fight";
            _legendGainItem.Visible = hasGain;
            _legendRealItem.Visible = matchedReal != null;
            _dotPlot.SetData(wins, stats.AvgNetHpDelta, matchedReal);
        }
    }

    private static HBoxContainer CreateLegendItem(string glyph, Color glyphColor, string text)
    {
        var box = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 4);
        var g = new Label { Text = glyph, MouseFilter = MouseFilterEnum.Ignore };
        TrainModeStyle.ApplyLabelStyle(g, TrainModeStyle.SizeMicro, glyphColor, bold: true);
        box.AddChild(g);
        var l = new Label { Text = text, MouseFilter = MouseFilterEnum.Ignore };
        TrainModeStyle.ApplyLabelStyle(l, TrainModeStyle.SizeMicro, TrainModeStyle.MutedGray);
        box.AddChild(l);
        return box;
    }

    private static Label CreateKpiLabel(bool expand, int fontSize, bool bold)
    {
        var lbl = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            TextOverrunBehavior = expand ? TextServer.OverrunBehavior.TrimEllipsis : TextServer.OverrunBehavior.NoTrimming,
            ClipText = expand,
            SizeFlagsHorizontal = expand ? SizeFlags.ExpandFill : SizeFlags.ShrinkBegin,
        };
        TrainModeStyle.ApplyLabelStyle(lbl, fontSize, TrainModeStyle.Cream, bold: bold);
        return lbl;
    }

    private sealed partial class OutcomeDotPlot : Control
    {
        private readonly bool _compact;
        private List<SandboxRunSummary> _wins = new();
        private double _avg;
        private SandboxRunSummary? _real;

        internal OutcomeDotPlot(bool compact)
        {
            _compact = compact;
            MouseFilter = MouseFilterEnum.Stop;
            Draw += DrawPlot;
        }

        internal void SetData(List<SandboxRunSummary> wins, double average, SandboxRunSummary? real)
        {
            _wins = wins;
            _avg = average;
            _real = real;
            TooltipText = "Signed net HP change on completed practice wins (green = 0 HP, red = loss, gold line = average" +
                (real != null ? ", cyan diamond = real fight" : "") + ").";
            CustomMinimumSize = new Vector2(0f, _compact ? 64f : 74f);
            QueueRedraw();
        }

        private void DrawPlot()
        {
            if (_wins.Count == 0 || Size.X < 120f) return;
            int lo = Math.Min(_wins.Min(s => s.NetHpDelta), Math.Min(0, _real?.NetHpDelta ?? 0));
            int hi = Math.Max(_wins.Max(s => s.NetHpDelta), Math.Max(0, _real?.NetHpDelta ?? 0));
            const float pad = 28f;
            float y = Size.Y - 26f;
            float X(double value) => hi == lo ? Size.X * 0.5f :
                pad + (Size.X - 2f * pad) * (float)((value - lo) / (hi - lo));
            Font font = TrainModeStyle.FontBold ?? TrainModeStyle.FontRegular ?? GetThemeDefaultFont();
            int fs = _compact ? 13 : TrainModeStyle.SizeMicro;

            float MeasureWidth(string text) => font.GetStringSize(text, HorizontalAlignment.Left, -1, fs).X;
            float ClampedLeft(float centerX, float width) => Math.Clamp(centerX - width / 2f, 0f, Math.Max(0f, Size.X - width));
            void TextAt(float centerX, float baseline, string text, Color color)
            {
                float width = MeasureWidth(text);
                DrawString(font, new Vector2(ClampedLeft(centerX, width), baseline),
                    text, HorizontalAlignment.Left, -1, fs, color);
            }

            // Semantic axis segments: red tint for negative loss range, aqua tint for healing range.
            if (lo < 0)
            {
                float zeroX = hi > 0 ? X(0) : Size.X - pad;
                DrawLine(new Vector2(pad, y), new Vector2(zeroX, y), new Color("6E3840"), 3f);
            }
            if (hi > 0)
            {
                float zeroX = lo < 0 ? X(0) : pad;
                DrawLine(new Vector2(zeroX, y), new Vector2(Size.X - pad, y), new Color("2C6673"), 3f);
            }
            if (lo == 0 && hi == 0)
                DrawLine(new Vector2(pad, y), new Vector2(Size.X - pad, y), TrainModeStyle.FrameBorder, 3f);

            foreach (int tick in new[] { lo, 0, hi }.Distinct())
            {
                if (tick == 0 && lo < 0 && hi > 0 && (X(0) - X(lo) < 64f || X(hi) - X(0) < 64f))
                    continue;
                Color tickColor = tick == 0
                    ? TrainModeStyle.WinGreen
                    : (tick < 0 ? new Color("FF7373") : TrainModeStyle.HealAqua);
                DrawLine(new Vector2(X(tick), y - 6f), new Vector2(X(tick), y + 6f), tickColor, 2f);
                TextAt(X(tick), Size.Y - 3f, $"{TrainModeStyle.FormatSignedInt(tick)} HP", tickColor);
            }

            // Practice win dots on the axis
            foreach (var group in _wins.GroupBy(s => s.NetHpDelta))
            {
                int n = group.Count();
                float x = X(group.Key);
                Vector2 position = new(x, y);
                float radius = Math.Min(10f, 5f + MathF.Sqrt(n));
                Color dotColor = TrainModeStyle.PlotColorForNetHp(group.Key, group.First().StartHp);
                DrawCircle(position, radius + 1.5f, TrainModeStyle.HeaderBg);
                DrawCircle(position, radius, dotColor);
                if (n > 1)
                    TextAt(x, y - 14f, $"×{n}", TrainModeStyle.Cream);
            }

            // Gold vertical average tick + direct label
            float avgX = X(_avg);
            DrawLine(new Vector2(avgX, y - 12f), new Vector2(avgX, y + 12f), TrainModeStyle.Gold, 3f);
            string avgLabel = $"Avg {TrialTableLogic.FormatSignedOneDecimal(_avg)}";
            float avgW = MeasureWidth(avgLabel);
            float avgLeft = ClampedLeft(avgX, avgW);
            float avgBaseline = y - 17f;
            DrawString(font, new Vector2(avgLeft, avgBaseline), avgLabel, HorizontalAlignment.Left, -1, fs, TrainModeStyle.Gold);

            // Real fight diamond anchored directly on the axis at its exact HP change
            if (_real != null)
            {
                float rx = X(_real.NetHpDelta);
                Vector2[] outer = { new(rx, y - 9.5f), new(rx + 9.5f, y), new(rx, y + 9.5f), new(rx - 9.5f, y) };
                Vector2[] inner = { new(rx, y - 7.5f), new(rx + 7.5f, y), new(rx, y + 7.5f), new(rx - 7.5f, y) };
                DrawColoredPolygon(outer, TrainModeStyle.HeaderBg);
                DrawColoredPolygon(inner, TrainModeStyle.HealAqua);

                string realLabel = $"Real ({TrainModeStyle.FormatSignedInt(_real.NetHpDelta)})";
                float realW = MeasureWidth(realLabel);
                float realLeft = ClampedLeft(rx, realW);
                bool overlapsAvg = realLeft < avgLeft + avgW + 8f && avgLeft < realLeft + realW + 8f;
                float realBaseline = overlapsAvg ? y - 34f : y - 17f;
                if (overlapsAvg && (rx < avgLeft - 4f || rx > avgLeft + avgW + 4f))
                    DrawLine(new Vector2(rx, y - 10f), new Vector2(rx, realBaseline + 3f), TrainModeStyle.HealAqua with { A = 0.65f }, 1.5f);
                DrawString(font, new Vector2(realLeft, realBaseline), realLabel, HorizontalAlignment.Left, -1, fs, TrainModeStyle.HealAqua);
            }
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

    internal HpOutcomeBarCell(SandboxRunSummary summary, float width, float height = 30f, int fontSize = TrainModeStyle.SizeCaption)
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
            OffsetLeft = 8f,
            OffsetRight = -8f,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        row.AddThemeConstantOverride("separation", 6);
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
        TrainModeStyle.ApplyLabelStyle(endLbl, fontSize, endColor);
        row.AddChild(endLbl);

        string deltaStr = summary.NetHpDelta == 0 ? "0" : TrialTableLogic.FormatHpDelta(summary);
        var deltaLbl = new Label
        {
            Text = deltaStr,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            CustomMinimumSize = new Vector2(fontSize >= 16 ? 48f : 38f, height),
            ClipText = true,
        };
        TrainModeStyle.ApplyLabelStyle(deltaLbl, fontSize, cancelled ? TrainModeStyle.MutedGray : _deltaColor, bold: true);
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
        _exactBtn = BuildScopeButton("TrainModeScopeExact", "+ History (0)", StateMatchScope.ExactState,
            "Include saved attempts for each tested loadout, encounter, game version, ascension, HP, gold, deck, relics and potions. Counts include stopped attempts and replays.", compact);

        AddChild(_sessionBtn);
        AddChild(_exactBtn);
        RefreshStyles();
    }

    internal void UpdateCounts(int sessionCount, int exactCount)
    {
        _sessionBtn.Text = $"Session ({sessionCount.ToString(CultureInfo.InvariantCulture)})";
        _exactBtn.Text = $"+ History ({exactCount.ToString(CultureInfo.InvariantCulture)})";
    }

    private Button BuildScopeButton(string name, string label, StateMatchScope scope, string tip, bool compact)
    {
        var btn = new Button
        {
            Name = name,
            Text = label,
            ToggleMode = true,
            FocusMode = FocusModeEnum.All,
            SizeFlagsHorizontal = compact ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(compact ? 118f : 0f, 34f),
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

        btn.AddThemeStyleboxOverride("normal", TrainModeStyle.MakeFlatBox(bg, border, 1, 5, 12, 4));
        btn.AddThemeStyleboxOverride("hover", TrainModeStyle.MakeFlatBox(hoverBg, border, 1, 5, 12, 4));
        btn.AddThemeStyleboxOverride("pressed", TrainModeStyle.MakeFlatBox(bg, border, 1, 5, 12, 4));
        btn.AddThemeStyleboxOverride("focus", TrainModeStyle.MakeFlatBox(TrainModeStyle.RowHoverBg, TrainModeStyle.Gold, 2, 5, 12, 4));
        TrainModeStyle.ApplyButtonTextStyle(btn, TrainModeStyle.SizeCaption, text, TrainModeStyle.Cream);
    }
}

/// <summary>
/// Compare effective starting states. HP is signed and conditional on winning.
/// </summary>
internal sealed partial class NComparisonSummaryTable : PanelContainer
{
    private readonly TablePresentationContext _context;
    private readonly bool _showRangeColumn;
    private readonly int _fontSize;
    private readonly float _choiceW;
    private readonly float _nW;
    private readonly float _wlW;
    private readonly float _avgIntW;
    private readonly float _avgTailW;
    private readonly float _rangeW;
    private readonly float _turnsIntW;
    private readonly float _turnsTailW;
    private readonly float _rowH;
    private readonly VBoxContainer _rowsBox;

    internal NComparisonSummaryTable(TablePresentationContext context = TablePresentationContext.WhatIf)
    {
        _context = context;
        _showRangeColumn = context == TablePresentationContext.WhatIf;
        _fontSize = TrainModeStyle.SizeTableCell;
        _choiceW = 200f;
        _nW = 56f;
        _wlW = 110f;
        _avgIntW = 96f;
        _avgTailW = 34f;
        _rangeW = 118f;
        _turnsIntW = 80f;
        _turnsTailW = 28f;
        _rowH = 34f;

        Name = "TrainModeWhatIfComparisonTable";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Visible = false;
        AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.CardBg, TrainModeStyle.CardBorder, borderWidth: 1, radius: 6, padH: 8, padV: 6));

        var vbox = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 4);
        AddChild(vbox);

        var headerPad = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        headerPad.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.HeaderBg, TrainModeStyle.CardBorder, borderWidth: 0, radius: 4, padH: 6, padV: 3));
        vbox.AddChild(headerPad);

        int hdrSize = TrainModeStyle.SizeTableHeader;
        var header = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        header.AddThemeConstantOverride("separation", 10);
        string firstColTitle = _context == TablePresentationContext.WhatIf ? "Choice" : "Attempts";
        header.AddChild(TrainModeStyle.MakeCellLabel(firstColTitle, _choiceW, true, HorizontalAlignment.Left, TrainModeStyle.MutedGray, hdrSize, bold: true, minHeight: _rowH));
        header.AddChild(TrainModeStyle.MakeCellLabel("N", _nW, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, hdrSize, bold: true, minHeight: _rowH));
        header.AddChild(TrainModeStyle.MakeCellLabel("W/L", _wlW, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, hdrSize, bold: true, minHeight: _rowH));
        header.AddChild(TrainModeStyle.MakeCellLabel("Avg HP change", _avgIntW + _avgTailW, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, hdrSize, bold: true, minHeight: _rowH));
        if (_showRangeColumn)
            header.AddChild(TrainModeStyle.MakeCellLabel("Win range", _rangeW, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, hdrSize, bold: true, minHeight: _rowH));
        header.AddChild(TrainModeStyle.MakeCellLabel("Avg turns", _turnsIntW + _turnsTailW, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, hdrSize, bold: true, minHeight: _rowH));
        headerPad.AddChild(header);

        _rowsBox = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _rowsBox.AddThemeConstantOverride("separation", 3);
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
        var groups = trials.GroupBy(TrialComparison.Key)
            .OrderByDescending(g => g.Key.Real)
            .ThenBy(g => g.Key.Replay)
            .ToList();
        bool showColorMarkers = groups.Count > 1;
        bool hpDiffers = groups.Select(g => g.Key.StartHp).Distinct().Count() > 1;
        bool goldDiffers = _context == TablePresentationContext.WhatIf &&
            groups.Select(g => g.Key.Gold).Distinct().Count() > 1;
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            List<SandboxRunSummary> items = g.ToList();
            OutcomeRangeStats st = AltSeedSession.ComputeOutcomeRangeStats(items);
            string label = items[0].CandidateLabel;
            CandidateDisplayInfo info = displayMap[label] with { IsReal = g.Key.Real };
            string displayText;
            if (_context != TablePresentationContext.WhatIf)
            {
                displayText = g.Key.Real ? "Real fight"
                    : g.Key.Replay ? "Same-seed replays"
                    : "Practice fights";
            }
            else
            {
                string baseName = string.Equals(info.ShortLabel, "Current State", StringComparison.Ordinal)
                    ? "Unchanged deck"
                    : info.ShortLabel;
                var parts = new List<string> { g.Key.Real ? "Real fight" : baseName };
                if (g.Key.Replay)
                    parts.Add("Replay");
                if (hpDiffers)
                    parts.Add($"{g.Key.StartHp} HP");
                if (goldDiffers && g.Key.Gold.HasValue)
                    parts.Add($"{g.Key.Gold}g");
                displayText = string.Join(" · ", parts);
            }
            info = info with { ShortLabel = displayText };

            bool isRealRow = info.IsReal;
            bool isLatestGroup = highlightedTrial != null && items.Any(x => TrialTableLogic.IsSameTrial(x, highlightedTrial));
            string badgePrefix = !string.IsNullOrEmpty(info.BadgeTag) ? $"[{info.BadgeTag}] " : "";
            string latestNote = isLatestGroup ? " (includes latest run)" : "";
            string cancTipPart = st.Cancelled > 0 ? $", {st.Cancelled} cancelled" : "";
            string rowTip = st.Trials > 0
                ? $"{badgePrefix}{displayText}{latestNote}\n{st.Trials} completed attempt(s){cancTipPart}"
                : $"{badgePrefix}{displayText}{latestNote}\n{st.Replays} replay(s), {st.EndedEarly} stopped{cancTipPart}";
            var rowPanel = new PanelContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0f, _rowH + 2f),
                MouseFilter = MouseFilterEnum.Stop,
                TooltipText = rowTip,
            };

            Color bg = isRealRow
                ? TrainModeStyle.RealRowBg
                : (isLatestGroup ? TrainModeStyle.LatestRowBg : ((i & 1) == 1 ? TrainModeStyle.RowOddBg : TrainModeStyle.RowEvenBg));
            StyleBoxFlat panelBox = TrainModeStyle.MakeFlatBox(
                bg,
                isRealRow ? TrainModeStyle.HealAqua : (isLatestGroup ? TrainModeStyle.Gold : Colors.Transparent),
                borderWidth: (isRealRow || isLatestGroup) ? 1 : 0,
                radius: 4,
                padH: 6,
                padV: 3);
            if (isLatestGroup && !isRealRow)
                panelBox.BorderWidthLeft = 3;
            rowPanel.AddThemeStyleboxOverride("panel", panelBox);

            var hbox = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            hbox.AddThemeConstantOverride("separation", 10);
            rowPanel.AddChild(hbox);

            if (st.Trials == 0)
            {
                int shownCount = g.Key.Replay ? items.Count(x => !x.IsCancelledEffective) : 0;
                string nText = shownCount > 0 ? $"{shownCount}x" : "0x";
                string wlEmpty = g.Key.Replay && shownCount > 0
                    ? $"{items.Count(x => !x.IsCancelledEffective && x.IsWin)}/{items.Count(x => !x.IsCancelledEffective && x.Outcome == SandboxOutcome.Defeat)}"
                    : "—";
                string avgEmpty = g.Key.Replay && shownCount > 0 ? "excluded" : "—";
                hbox.AddChild(TrainModeStyle.MakeCandidateCell(info, _choiceW, true, dimmed: true, showColorMarker: showColorMarkers, fontSize: _fontSize));
                hbox.AddChild(TrainModeStyle.MakeCellLabel(nText, _nW, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, _fontSize, minHeight: _rowH));
                hbox.AddChild(TrainModeStyle.MakeCellLabel(wlEmpty, _wlW, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, _fontSize, minHeight: _rowH));
                hbox.AddChild(TrainModeStyle.MakeCellLabel(avgEmpty, _avgIntW + _avgTailW, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, _fontSize, minHeight: _rowH));
                if (_showRangeColumn)
                    hbox.AddChild(TrainModeStyle.MakeCellLabel("—", _rangeW, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, _fontSize, minHeight: _rowH));
                hbox.AddChild(TrainModeStyle.MakeCellLabel("—", _turnsIntW + _turnsTailW, false, HorizontalAlignment.Right, TrainModeStyle.MutedGray, _fontSize, minHeight: _rowH));
                _rowsBox.AddChild(rowPanel);
                continue;
            }

            string avgStr = st.Wins > 0 ? TrialTableLogic.FormatSignedOneDecimal(st.AvgNetHpDelta) : "—";
            Color avgColor = st.Wins > 0 ? TrainModeStyle.AverageChangeColor(st.AvgNetHpDelta) : TrainModeStyle.MutedGray;
            string rangeStr = st.Wins == 0 ? "—" : st.BestNetHpDelta == st.WorstNetHpDelta
                ? TrainModeStyle.FormatSignedInt(st.BestNetHpDelta)
                : $"{TrainModeStyle.FormatSignedInt(st.BestNetHpDelta)}..{TrainModeStyle.FormatSignedInt(st.WorstNetHpDelta)}";
            string wlText = $"{st.Wins}/{st.Defeats}";
            Color wlColor = st.Defeats > 0 ? TrainModeStyle.WarnAmber : TrainModeStyle.WinGreen;

            hbox.AddChild(TrainModeStyle.MakeCandidateCell(info, _choiceW, true, dimmed: false, showColorMarker: showColorMarkers, fontSize: _fontSize));
            hbox.AddChild(TrainModeStyle.MakeCellLabel($"{st.Trials}x", _nW, false, HorizontalAlignment.Right, TrainModeStyle.Gold, _fontSize, bold: true, minHeight: _rowH));
            hbox.AddChild(TrainModeStyle.MakeCellLabel(wlText, _wlW, false, HorizontalAlignment.Right, wlColor, _fontSize, minHeight: _rowH));
            hbox.AddChild(TrainModeStyle.MakeDecimalAlignedCell(avgStr, _avgIntW, _avgTailW, avgColor, _fontSize, _rowH));
            if (_showRangeColumn)
                hbox.AddChild(TrainModeStyle.MakeCellLabel(rangeStr, _rangeW, false, HorizontalAlignment.Right, TrainModeStyle.LightSlate, _fontSize, minHeight: _rowH));
            hbox.AddChild(TrainModeStyle.MakeDecimalAlignedCell(st.AvgTurns.ToString("0.0", CultureInfo.InvariantCulture), _turnsIntW, _turnsTailW, TrainModeStyle.LightSlate, _fontSize, _rowH));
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
        bool IsCancelColumn = false);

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
        string name = "TrainModeTrialHistoryTable",
        Action<SandboxRunSummary, bool>? onToggleCancelled = null)
    {
        _showCandidateColumn = showCandidateColumn;
        _showSourceColumn = showSourceColumn;
        _showChangesColumn = true;
        _onToggleCancelled = onToggleCancelled;
        Name = name;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ShrinkBegin;
        Visible = false;
        AddThemeConstantOverride("separation", 5);

        var headerPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        headerPanel.AddThemeStyleboxOverride("panel", MakeHeaderStyle());
        AddChild(headerPanel);

        _headerRow = new HBoxContainer();
        _headerRow.AddThemeConstantOverride("separation", 18);
        headerPanel.AddChild(_headerRow);

        _rowsBox = new VBoxContainer
        {
            Name = "TrialRows",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _rowsBox.AddThemeConstantOverride("separation", 3);

        AddChild(_rowsBox);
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
        _showChangesColumn = true;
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
                    FocusMode = FocusModeEnum.All,
                    ClipText = true,
                    SizeFlagsHorizontal = col.Expand ? SizeFlags.ExpandFill : SizeFlags.ShrinkBegin,
                    CustomMinimumSize = new Vector2(col.Width, 32f),
                    TooltipText = $"Sort by {col.Title}",
                };
                StyleHeaderButton(btn);
                btn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => OnHeaderClicked(sortCol)));
                _headerRow.AddChild(btn);
                _headerButtons[sortCol] = btn;
            }
            else
            {
                Label staticHdr = TrainModeStyle.MakeCellLabel(col.Title, col.Width, col.Expand, col.Align, TrainModeStyle.MutedGray, fontSize: TrainModeStyle.SizeTableHeader, bold: true, minHeight: 32f);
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
        var list = new List<ColumnSpec>(12)
        {
            new(TrialSortColumn.TrialNumber, "#", 46f, false, HorizontalAlignment.Right),
        };
        if (showSourceColumn)
            list.Add(new(TrialSortColumn.Source, "Src", 118f, false, HorizontalAlignment.Left));

        if (showCandidateColumn)
        {
            list.Add(new(TrialSortColumn.Candidate, "Choice", 180f, true, HorizontalAlignment.Left));
            list.Add(new(TrialSortColumn.Result, "Result", 126f, false, HorizontalAlignment.Left));
            list.Add(new(TrialSortColumn.HpLost, "HP", 220f, false, HorizontalAlignment.Left));
            list.Add(new(TrialSortColumn.EnemyHp, "Enemy HP", 104f, false, HorizontalAlignment.Right));
            list.Add(new(TrialSortColumn.Turns, "Turns", 68f, false, HorizontalAlignment.Right));
            list.Add(new(null, "Changes", 180f, true, HorizontalAlignment.Left));
        }
        else
        {
            list.Add(new(TrialSortColumn.Result, "Result", 136f, false, HorizontalAlignment.Left));
            list.Add(new(TrialSortColumn.HpLost, "HP", 232f, false, HorizontalAlignment.Left));
            list.Add(new(TrialSortColumn.EnemyHp, "Enemy HP", 110f, false, HorizontalAlignment.Right));
            list.Add(new(TrialSortColumn.Turns, "Turns", 72f, false, HorizontalAlignment.Right));
            list.Add(new(null, "Changes", 220f, true, HorizontalAlignment.Left));
        }

        if (showCancelAction)
            list.Add(new(null, "", 34f, false, HorizontalAlignment.Center, IsCancelColumn: true));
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
            TrainModeStyle.ApplyButtonTextStyle(btn, TrainModeStyle.SizeTableHeader, fg, TrainModeStyle.Cream, bold: true);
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
        bool isRealRow = s.IsReal;
        bool isLatest = TrialTableLogic.IsSameTrial(s, _highlightedTrial);
        StyleBoxFlat normalStyle = isRealRow
            ? MakeRealRowStyle()
            : (isLatest ? MakeLatestRowStyle(TrainModeStyle.LatestRowBg) : MakeRowStyle(isOddRow ? TrainModeStyle.RowOddBg : TrainModeStyle.RowEvenBg));
        StyleBoxFlat hoverStyle = isLatest && !isRealRow
            ? MakeLatestRowStyle(TrainModeStyle.LatestRowHoverBg)
            : MakeRowStyle(TrainModeStyle.RowHoverBg);

        var rowPanel = new PanelContainer
        {
            Name = isLatest ? "TrainModeLatestTrialRow" : $"TrainModeTrialRow_{trialNum}",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 36f),
            MouseFilter = MouseFilterEnum.Stop,
            TooltipText = TrialTableLogic.BuildRowTooltip(trialNum, s, isLatest),
        };
        rowPanel.AddThemeStyleboxOverride("panel", normalStyle);
        rowPanel.Connect(Control.SignalName.MouseEntered, Callable.From(() => rowPanel.AddThemeStyleboxOverride("panel", hoverStyle)));
        rowPanel.Connect(Control.SignalName.MouseExited, Callable.From(() => rowPanel.AddThemeStyleboxOverride("panel", normalStyle)));

        var hbox = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        hbox.AddThemeConstantOverride("separation", 18);
        rowPanel.AddChild(hbox);

        bool cancelled = s.IsCancelledEffective;
        bool showColorMarkers = _candidateDisplay.Count > 1;
        string potText = TrialTableLogic.FormatPotionDelta(s);
        Color potColor = cancelled || potText == "—"
            ? TrainModeStyle.MutedGray
            : (s.PotionsUsed.Count > 0 ? TrainModeStyle.PotionBlue : TrainModeStyle.WinGreen);

        foreach (ColumnSpec col in _columns)
        {
            if (col.IsCancelColumn)
            {
                if (!s.IsReal && _onToggleCancelled != null)
                {
                    SandboxRunSummary captured = s;
                    bool nextCancelled = !cancelled;
                    var actBtn = new Button
                    {
                        Name = "TrainModeToggleCancelTrialBtn",
                        Text = cancelled ? "↺" : "×",
                        FocusMode = FocusModeEnum.All,
                        CustomMinimumSize = new Vector2(col.Width, 28f),
                        TooltipText = cancelled
                            ? "Restore cancelled trial to summary stats"
                            : "Mark trial Cancelled (exclude from summary stats)",
                    };
                    StyleHeaderButton(actBtn);
                    TrainModeStyle.ApplyButtonTextStyle(actBtn, TrainModeStyle.SizeCaption,
                        cancelled ? TrainModeStyle.Gold : TrainModeStyle.MutedGray,
                        cancelled ? TrainModeStyle.Cream : TrainModeStyle.LossCoral);
                    actBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() => _onToggleCancelled(captured, nextCancelled)));
                    hbox.AddChild(actBtn);
                }
                else
                {
                    hbox.AddChild(new Control
                    {
                        CustomMinimumSize = new Vector2(col.Width, 28f),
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
                        isLatest ? TrainModeStyle.Gold : TrainModeStyle.MutedGray,
                        fontSize: TrainModeStyle.SizeTableCell));
                    break;
                case TrialSortColumn.Source:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        TrialTableLogic.FormatSourceBadge(s),
                        col.Width, col.Expand, col.Align,
                        cancelled ? TrainModeStyle.MutedGray : (s.IsReal ? TrainModeStyle.Gold : TrainModeStyle.PotionBlue),
                        fontSize: TrainModeStyle.SizeTableCell,
                        bold: s.IsReal));
                    break;
                case TrialSortColumn.Candidate:
                    CandidateDisplayInfo info = _candidateDisplay.TryGetValue(s.CandidateLabel, out CandidateDisplayInfo? found)
                        ? found
                        : new CandidateDisplayInfo(s.CandidateLabel, s.CandidateLabel, null, -1, false, s.IsReal);
                    hbox.AddChild(TrainModeStyle.MakeCandidateCell(
                        info, col.Width, col.Expand, cancelled, showColorMarker: showColorMarkers, fontSize: TrainModeStyle.SizeTableCell));
                    break;
                case TrialSortColumn.Result:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        TrialTableLogic.FormatOutcome(s),
                        col.Width, col.Expand, col.Align, TrainModeStyle.OutcomeColor(s),
                        fontSize: TrainModeStyle.SizeTableCell,
                        bold: true));
                    break;
                case TrialSortColumn.HpLost:
                    hbox.AddChild(new HpOutcomeBarCell(s, col.Width, height: 30f, fontSize: TrainModeStyle.SizeCaption));
                    break;
                case TrialSortColumn.EndHp:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        TrialTableLogic.FormatEndHp(s),
                        col.Width, col.Expand, col.Align,
                        cancelled ? TrainModeStyle.MutedGray : (s.Outcome == SandboxOutcome.Defeat ? TrainModeStyle.LossRed : TrainModeStyle.LightSlate),
                        fontSize: TrainModeStyle.SizeTableCell));
                    break;
                case TrialSortColumn.EnemyHp:
                    string enemyHpText = TrialTableLogic.FormatEnemyHpLeft(s);
                    Color enemyHpColor = cancelled || enemyHpText == "—"
                        ? TrainModeStyle.MutedGray
                        : (s.Outcome == SandboxOutcome.Defeat ? TrainModeStyle.LossRed : TrainModeStyle.WarnAmber);
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        enemyHpText,
                        col.Width, col.Expand, col.Align, enemyHpColor,
                        fontSize: TrainModeStyle.SizeTableCell));
                    break;
                case TrialSortColumn.Turns:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        s.TurnsTaken.ToString(CultureInfo.InvariantCulture),
                        col.Width, col.Expand, col.Align,
                        cancelled ? TrainModeStyle.MutedGray : TrainModeStyle.LightSlate,
                        fontSize: TrainModeStyle.SizeTableCell));
                    break;
                case TrialSortColumn.Potions:
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        potText,
                        col.Width, col.Expand, col.Align, potColor,
                        fontSize: TrainModeStyle.SizeTableCell));
                    break;
                default:
                    string allChanges = TrialTableLogic.FormatAllChanges(s);
                    Color changesColor = cancelled || allChanges == "—"
                        ? TrainModeStyle.MutedGray
                        : (s.HasStolenCards
                            ? TrainModeStyle.LossCoral
                            : (s.PotionsUsed.Count > 0 ? TrainModeStyle.PotionBlue : TrainModeStyle.LightSlate));
                    hbox.AddChild(TrainModeStyle.MakeCellLabel(
                        allChanges,
                        col.Width, col.Expand, col.Align, changesColor,
                        fontSize: TrainModeStyle.SizeTableCell));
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
        ContentMarginLeft = 8,
        ContentMarginRight = 8,
        ContentMarginTop = 5,
        ContentMarginBottom = 5,
    };

    private static StyleBoxFlat MakeRowStyle(Color bg) => new()
    {
        BgColor = bg,
        CornerRadiusBottomLeft = 4,
        CornerRadiusBottomRight = 4,
        CornerRadiusTopLeft = 4,
        CornerRadiusTopRight = 4,
        ContentMarginLeft = 8,
        ContentMarginRight = 8,
        ContentMarginTop = 3,
        ContentMarginBottom = 3,
    };

    private static StyleBoxFlat MakeLatestRowStyle(Color bg) => new()
    {
        BgColor = bg,
        BorderColor = TrainModeStyle.Gold,
        BorderWidthLeft = 3,
        BorderWidthTop = 1,
        BorderWidthRight = 1,
        BorderWidthBottom = 1,
        CornerRadiusBottomLeft = 4,
        CornerRadiusBottomRight = 4,
        CornerRadiusTopLeft = 4,
        CornerRadiusTopRight = 4,
        ContentMarginLeft = 8,
        ContentMarginRight = 8,
        ContentMarginTop = 3,
        ContentMarginBottom = 3,
    };

    private static StyleBoxFlat MakeRealRowStyle() => new()
    {
        BgColor = TrainModeStyle.RealRowBg,
        BorderColor = TrainModeStyle.HealAqua,
        BorderWidthLeft = 3,
        BorderWidthTop = 1,
        BorderWidthRight = 1,
        BorderWidthBottom = 1,
        CornerRadiusBottomLeft = 4,
        CornerRadiusBottomRight = 4,
        CornerRadiusTopLeft = 4,
        CornerRadiusTopRight = 4,
        ContentMarginLeft = 8,
        ContentMarginRight = 8,
        ContentMarginTop = 3,
        ContentMarginBottom = 3,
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
            ContentMarginTop = 2,
            ContentMarginBottom = 2,
        };
        btn.AddThemeStyleboxOverride("normal", MakeBtnBox(Colors.Transparent));
        btn.AddThemeStyleboxOverride("hover", MakeBtnBox(TrainModeStyle.RowHoverBg));
        btn.AddThemeStyleboxOverride("pressed", MakeBtnBox(TrainModeStyle.RowOddBg));
        btn.AddThemeStyleboxOverride("focus", MakeBtnBox(TrainModeStyle.FrameBorder));
        TrainModeStyle.ApplyButtonTextStyle(btn, TrainModeStyle.SizeTableHeader, TrainModeStyle.MutedGray, TrainModeStyle.Cream, bold: true);
    }
}

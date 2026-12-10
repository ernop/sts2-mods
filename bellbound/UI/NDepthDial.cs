using System;
using System.Collections.Generic;
using Bellbound.Core;
using Bellbound.Runtime;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.HoverTips;

namespace Bellbound.UI;

internal sealed partial class NDepthDial : Control
{
    private const float DialSize = 96f;
    private static readonly Color AbyssBg = new("07151D");
    private static readonly Color Verdigris = new("1EA896");
    private static readonly Color CyanGlow = new("80F8FF");
    private static readonly Color BrassMid = new("A87D3A");
    private static readonly Color BrassLight = new("E6BD70");
    private static readonly Color BrassDark = new("402B14");
    private static readonly Color CoralWarn = new("E86358");

    private Player? _player;
    private Font? _font;
    private int _lastDepth = -1;
    private Tween? _pulseTween;

    internal NDepthDial(Player player)
    {
        _player = player;
        Name = "BellboundDepthDial";
        Size = new Vector2(DialSize, DialSize + 24f);
        CustomMinimumSize = Size;
        PivotOffset = new Vector2(DialSize * 0.5f, DialSize * 0.5f);
        MouseFilter = MouseFilterEnum.Stop;
        ZIndex = 20;

        TryLoadFont();
        Connect(CanvasItem.SignalName.Draw, Callable.From(OnDraw));
        Connect(Node.SignalName.TreeEntered, Callable.From(OnTreeEntered));
        Connect(Node.SignalName.TreeExited, Callable.From(OnTreeExited));
        Connect(Control.SignalName.MouseEntered, Callable.From(OnHovered));
        Connect(Control.SignalName.MouseExited, Callable.From(OnUnhovered));
    }

    internal void SetPlayer(Player? player)
    {
        _player = player;
        RefreshVisuals();
    }

    internal void PulseTrigger()
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

        _pulseTween?.Kill();
        Scale = Vector2.One * 1.26f;
        _pulseTween = CreateTween();
        _pulseTween.TweenProperty(this, "scale", Vector2.One, 0.30f)
            .SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Back);
        QueueRedraw();
    }

    private void TryLoadFont()
    {
        if (_font != null && GodotObject.IsInstanceValid(_font))
            return;
        try
        {
            _font = ResourceLoader.Load<Font>("res://themes/kreon_bold_shared.tres", null, ResourceLoader.CacheMode.Reuse)
                ?? ResourceLoader.Load<Font>("res://themes/kreon_regular_shared.tres", null, ResourceLoader.CacheMode.Reuse);
        }
        catch
        {
            _font = null;
        }
    }

    private void OnTreeEntered()
    {
        BellboundCombatState.OnDepthChanged += OnDepthChanged;
        if (CombatManager.Instance != null)
            CombatManager.Instance.StateTracker.CombatStateChanged += OnCombatStateChanged;
        RefreshVisuals();
    }

    private void OnTreeExited()
    {
        BellboundCombatState.OnDepthChanged -= OnDepthChanged;
        if (CombatManager.Instance != null)
            CombatManager.Instance.StateTracker.CombatStateChanged -= OnCombatStateChanged;
        _pulseTween?.Kill();
    }

    private void OnDepthChanged(Player player)
    {
        if (player == _player)
            RefreshVisuals();
    }

    private void OnCombatStateChanged(CombatState _)
    {
        RefreshVisuals();
    }

    private void RefreshVisuals()
    {
        if (!GodotObject.IsInstanceValid(this) || _player == null)
            return;

        var state = BellboundCombatState.Get(_player);
        bool show = _player.Character is Models.Bellbound || state.Depth > 0;
        Visible = show;
        if (!show)
            return;

        if (_lastDepth != state.Depth)
        {
            bool grew = _lastDepth >= 0 && state.Depth != _lastDepth;
            _lastDepth = state.Depth;
            if (grew && IsInsideTree())
            {
                _pulseTween?.Kill();
                Scale = Vector2.One * 1.18f;
                _pulseTween = CreateTween();
                _pulseTween.TweenProperty(this, "scale", Vector2.One, 0.25f)
                    .SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Back);
            }
        }
        QueueRedraw();
    }

    private void OnDraw()
    {
        if (!ModRuntime.Enabled || _player == null || !Visible)
            return;

        var state = BellboundCombatState.Get(_player);
        int depth = state.Depth;
        int selfPressure = BellboundCmd.ComputeIncomingPlayerPressure(_player);
        int unblockedSelf = Math.Max(0, selfPressure - _player.Creature.Block);
        int enemyPressure = BellboundCmd.ComputeEnemyPressureBase(_player);

        Vector2 center = new Vector2(DialSize * 0.5f, DialSize * 0.5f);
        float r = DialSize * 0.44f;

        // Outer brass bezel & abyssal dial face
        DrawCircle(center, r + 4f, BrassDark);
        Color rimColor = unblockedSelf > 0 ? CoralWarn : BrassLight;
        DrawArc(center, r + 3f, 0f, Mathf.Tau, 40, rimColor, 3f, antialiased: true);
        DrawCircle(center, r, AbyssBg);

        // Progress arc around bezel representing depth (saturates at 10)
        float ratio = Mathf.Clamp(depth / 10f, 0f, 1f);
        Color arcColor = depth <= 0
            ? new Color(Verdigris, 0.35f)
            : unblockedSelf > 0 ? CoralWarn : CyanGlow;
        DrawArc(center, r - 4f, -Mathf.Pi * 0.5f, -Mathf.Pi * 0.5f + Mathf.Tau * Math.Max(0.03f, ratio), 36, arcColor, 4.5f, antialiased: true);

        // 8 brass rivets / tick marks
        for (int i = 0; i < 8; i++)
        {
            float ang = i * (Mathf.Tau / 8f);
            Vector2 p = center + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * (r + 1f);
            DrawCircle(p, 2.2f, BrassLight);
        }

        Font? font = _font ?? GetThemeDefaultFont();
        if (font == null)
            return;

        // "DEPTH" caption
        string cap = "DEPTH";
        Vector2 capSize = font.GetStringSize(cap, HorizontalAlignment.Left, -1, 13);
        DrawStringOutline(font, new Vector2(center.X - capSize.X * 0.5f, center.Y - 14f), cap, HorizontalAlignment.Left, -1, 13, 3, Colors.Black);
        DrawString(font, new Vector2(center.X - capSize.X * 0.5f, center.Y - 14f), cap, HorizontalAlignment.Left, -1, 13, BrassLight);

        // Large depth readout
        string depthText = depth.ToString();
        Vector2 numSize = font.GetStringSize(depthText, HorizontalAlignment.Left, -1, 34);
        Color numColor = depth > 0 ? CyanGlow : new Color("9EC0BE");
        DrawStringOutline(font, new Vector2(center.X - numSize.X * 0.5f, center.Y + 18f), depthText, HorizontalAlignment.Left, -1, 34, 5, Colors.Black);
        DrawString(font, new Vector2(center.X - numSize.X * 0.5f, center.Y + 18f), depthText, HorizontalAlignment.Left, -1, 34, numColor);

        // Lower pressure pill badge: You / All Enemies
        string badge = depth <= 0
            ? "SURFACED"
            : unblockedSelf > 0
                ? $"-{unblockedSelf} HP / +{enemyPressure} ALL"
                : selfPressure == 0
                    ? $"0 / +{enemyPressure} ALL"
                    : $"BLK / +{enemyPressure} ALL";
        Color badgeColor = depth <= 0 ? Verdigris : (unblockedSelf == 0 ? CyanGlow : CoralWarn);
        Color pillBorder = unblockedSelf > 0 ? CoralWarn : BrassMid;
        var pillRect = new Rect2(-10f, DialSize - 2f, DialSize + 20f, 22f);
        DrawRect(pillRect, new Color(AbyssBg, 0.94f));
        DrawRect(pillRect, pillBorder, filled: false, width: 1.5f);
        Vector2 bSize = font.GetStringSize(badge, HorizontalAlignment.Left, -1, 13);
        DrawStringOutline(font, new Vector2(center.X - bSize.X * 0.5f, DialSize + 14f), badge, HorizontalAlignment.Left, -1, 13, 3, Colors.Black);
        DrawString(font, new Vector2(center.X - bSize.X * 0.5f, DialSize + 14f), badge, HorizontalAlignment.Left, -1, 13, badgeColor);
    }

    private void OnHovered()
    {
        if (_player == null || !Visible)
            return;

        var state = BellboundCombatState.Get(_player);
        int selfDmg = BellboundCmd.ComputeIncomingPlayerPressure(_player);
        int enemyDmg = BellboundCmd.ComputeEnemyPressureBase(_player);

        var desc = new LocString("static_hover_tips", "BELLBOUND_DIAL.description");
        desc.Add("Depth", state.Depth);
        desc.Add("SelfPressure", selfDmg);
        desc.Add("EnemyPressure", enemyDmg);
        var tip = new HoverTip(new LocString("static_hover_tips", "BELLBOUND_DIAL.title"), desc);
        NHoverTipSet.CreateAndShow(this, new IHoverTip[] { tip }, HoverTipAlignment.Right)
            ?.SetGlobalPosition(GlobalPosition + new Vector2(DialSize + 14f, -40f));
    }

    private void OnUnhovered()
    {
        NHoverTipSet.Remove(this);
    }
}

using System;
using Bellbound.Core;
using Bellbound.Runtime;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace Bellbound.UI;

internal sealed partial class NEndTurnPressureWarning : Control
{
    private static readonly Color BgColor = new("240B0DE6");
    private static readonly Color Coral = new("FF6E61");

    private Player? _player;
    private Font? _font;
    private int _unblockedSelf;

    internal NEndTurnPressureWarning(Player player)
    {
        _player = player;
        Name = "BellboundEndTurnWarning";
        MouseFilter = MouseFilterEnum.Ignore;
        ZIndex = 12;
        Size = new Vector2(180f, 28f);
        CustomMinimumSize = Size;

        TryLoadFont();
        Connect(CanvasItem.SignalName.Draw, Callable.From(OnDraw));
        Connect(Node.SignalName.TreeEntered, Callable.From(OnTreeEntered));
        Connect(Node.SignalName.TreeExited, Callable.From(OnTreeExited));
    }

    internal void SetPlayer(Player? player)
    {
        _player = player;
        RefreshState();
    }

    private void TryLoadFont()
    {
        try
        {
            _font = ResourceLoader.Load<Font>("res://themes/kreon_bold_shared.tres", null, ResourceLoader.CacheMode.Reuse);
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
        RefreshState();
    }

    private void OnTreeExited()
    {
        BellboundCombatState.OnDepthChanged -= OnDepthChanged;
        if (CombatManager.Instance != null)
            CombatManager.Instance.StateTracker.CombatStateChanged -= OnCombatStateChanged;
    }

    private void OnDepthChanged(Player player)
    {
        if (player == _player)
            RefreshState();
    }

    private void OnCombatStateChanged(CombatState _)
    {
        RefreshState();
    }

    internal void RefreshState()
    {
        if (!GodotObject.IsInstanceValid(this) || _player == null)
            return;

        CombatState? cs = CombatManager.Instance?.DebugOnlyGetState();
        bool playerTurn = (CombatManager.Instance?.IsInProgress ?? false)
            && cs?.CurrentSide == CombatSide.Player
            && _player.Creature.IsAlive;

        int rawSelf = BellboundCmd.ComputeIncomingPlayerPressure(_player);
        _unblockedSelf = Math.Max(0, rawSelf - _player.Creature.Block);

        bool show = playerTurn && _unblockedSelf > 0 && GetParent() is NEndTurnButton etb && etb.IsEnabled;
        Visible = show;
        if (show)
        {
            if (GetParent() is Control parent)
            {
                float pw = parent.Size.X > 10f ? parent.Size.X : 120f;
                Position = new Vector2((pw - Size.X) * 0.5f, -34f);
            }
            QueueRedraw();
        }
    }

    private void OnDraw()
    {
        if (!ModRuntime.Enabled || !Visible || _unblockedSelf <= 0)
            return;

        Font? font = _font ?? GetThemeDefaultFont();
        string msg = $"DEPTH -{_unblockedSelf} HP";
        Vector2 txtSize = font?.GetStringSize(msg, HorizontalAlignment.Left, -1, 14) ?? new Vector2(120f, 18f);
        float pillW = Math.Max(124f, txtSize.X + 20f);
        float pillH = 24f;
        float x0 = (Size.X - pillW) * 0.5f;

        var rect = new Rect2(x0, 2f, pillW, pillH);
        DrawRect(rect, BgColor);
        DrawRect(rect, Coral, filled: false, width: 1.8f);
        if (font != null)
        {
            Vector2 pos = new Vector2(x0 + (pillW - txtSize.X) * 0.5f, 19f);
            DrawStringOutline(font, pos, msg, HorizontalAlignment.Left, -1, 14, 3, Colors.Black);
            DrawString(font, pos, msg, HorizontalAlignment.Left, -1, 14, Coral);
        }
    }
}

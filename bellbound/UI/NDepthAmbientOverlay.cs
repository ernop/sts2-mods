using System;
using Bellbound.Core;
using Bellbound.Runtime;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;

namespace Bellbound.UI;

internal sealed partial class NDepthAmbientOverlay : Control
{
    private static readonly Color AbyssTeal = new("0C686B");
    private static readonly Color BubbleCyan = new("80F8FF");
    private static readonly Color CoralDanger = new("E86358");

    private Player? _player;
    private Timer? _animTimer;
    private int _depth;
    private int _unblockedSelf;
    private float _phase;
    private float _flashAlpha;
    private bool _shimmering;

    internal NDepthAmbientOverlay(Player player)
    {
        _player = player;
        Name = "BellboundDepthAmbient";
        MouseFilter = MouseFilterEnum.Ignore;
        ZIndex = -5;
        SetAnchorsPreset(LayoutPreset.FullRect);

        _animTimer = new Timer
        {
            WaitTime = 0.04,
            OneShot = false,
            Autostart = false,
        };
        _animTimer.Connect(Timer.SignalName.Timeout, Callable.From(OnTick));
        AddChild(_animTimer);

        Connect(CanvasItem.SignalName.Draw, Callable.From(OnDraw));
        Connect(Node.SignalName.TreeEntered, Callable.From(OnTreeEntered));
        Connect(Node.SignalName.TreeExited, Callable.From(OnTreeExited));
    }

    internal void SetPlayer(Player? player)
    {
        _player = player;
        RefreshState();
    }

    internal void TriggerSurfaceShimmer()
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

        _flashAlpha = 0.42f;
        _shimmering = true;
        Visible = true;
        _animTimer?.Start();
        QueueRedraw();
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
        _animTimer?.Stop();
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

        var state = BellboundCombatState.Get(_player);
        _depth = Math.Max(0, state.Depth);
        int rawSelf = BellboundCmd.ComputeIncomingPlayerPressure(_player);
        _unblockedSelf = Math.Max(0, rawSelf - _player.Creature.Block);

        bool active = _depth > 0 || (_shimmering && _flashAlpha > 0.01f);
        Visible = active;
        if (active)
        {
            if (_animTimer != null && _animTimer.IsStopped())
                _animTimer.Start();
            QueueRedraw();
        }
        else
        {
            _animTimer?.Stop();
        }
    }

    private void OnTick()
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

        _phase += 0.04f;
        if (_phase > 1000f)
            _phase -= 1000f;

        if (_shimmering)
        {
            _flashAlpha = Math.Max(0f, _flashAlpha - 0.04f);
            if (_flashAlpha <= 0.01f)
            {
                _flashAlpha = 0f;
                _shimmering = false;
                if (_depth <= 0)
                {
                    Visible = false;
                    _animTimer?.Stop();
                }
            }
        }

        if (Visible)
            QueueRedraw();
    }

    private void OnDraw()
    {
        if (!ModRuntime.Enabled || !Visible)
            return;

        Vector2 vpSize = Size;
        if (vpSize.X < 64f || vpSize.Y < 64f)
            vpSize = GetViewportRect().Size;

        float w = vpSize.X;
        float h = vpSize.Y;

        float depthAlpha = _depth switch
        {
            <= 0 => 0f,
            1 => 0.10f,
            2 => 0.18f,
            3 => 0.27f,
            4 => 0.34f,
            _ => 0.40f
        };

        if (depthAlpha > 0f)
        {
            // Keep edge strips crisp and layered so the playfield remains completely clear.
            float edge = 44f + Math.Min(_depth, 6) * 10f;
            for (int band = 0; band < 3; band++)
            {
                float frac = (3 - band) / 3f;
                float t = edge * (0.35f + band * 0.32f);
                float a = depthAlpha * 0.38f * frac;
                Color c = new Color(AbyssTeal, a);
                DrawRect(new Rect2(0f, 0f, w, t * 0.7f), c);
                DrawRect(new Rect2(0f, h - t * 0.7f, w, t * 0.7f), c);
                DrawRect(new Rect2(0f, 0f, t, h), c);
                DrawRect(new Rect2(w - t, 0f, t, h), c);
            }

            if (_unblockedSelf > 0)
            {
                float pulse = 0.55f + 0.45f * Mathf.Sin(_phase * 4.2f);
                Color warnC = new Color(CoralDanger, 0.11f + 0.10f * pulse);
                DrawRect(new Rect2(0f, h - 22f, w, 22f), warnC);
                DrawRect(new Rect2(0f, 0f, 18f, h), warnC);
                DrawRect(new Rect2(w - 18f, 0f, 18f, h), warnC);
            }

            int bubbleCount = Math.Min(18, 4 + _depth * 3);
            for (int i = 0; i < bubbleCount; i++)
            {
                bool rightSide = (i & 1) == 1;
                float seedX = ((i * 53) % 97) / 97f;
                float bx = rightSide ? (w - 20f - seedX * 110f) : (20f + seedX * 110f);
                float speed = 42f + (i % 4) * 14f;
                float by = h - (((_phase * speed + i * 117f) % (h + 80f)) - 40f);
                float rad = 3f + (i % 3) * 2.1f;
                float sway = Mathf.Sin(_phase * 2.1f + i) * 7f;
                Color bc = new Color(BubbleCyan, Math.Min(0.45f, 0.14f + _depth * 0.05f));
                DrawArc(new Vector2(bx + sway, by), rad, 0f, Mathf.Tau, 14, bc, 1.3f, antialiased: true);
                DrawCircle(new Vector2(bx + sway - rad * 0.3f, by - rad * 0.3f), Math.Max(1f, rad * 0.25f), new Color(Colors.White, bc.A * 0.8f));
            }
        }

        if (_shimmering && _flashAlpha > 0.01f)
        {
            Color flashC = new Color(BubbleCyan, _flashAlpha * 0.35f);
            DrawRect(new Rect2(0f, 0f, w, 40f), flashC);
            DrawRect(new Rect2(0f, h - 40f, w, 40f), flashC);
            DrawRect(new Rect2(0f, 0f, 48f, h), flashC);
            DrawRect(new Rect2(w - 48f, 0f, 48f, h), flashC);
        }
    }
}

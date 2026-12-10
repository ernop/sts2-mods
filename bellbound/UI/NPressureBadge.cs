using Bellbound.Runtime;
using Godot;

namespace Bellbound.UI;

internal sealed partial class NPressureBadge : Control
{
    private static readonly Color BgColor = new("071820E6");
    private static readonly Color TealText = new("4CF5DE");
    private static readonly Color LethalText = new("9CFFFB");
    private static readonly Color CoralText = new("FF7A6E");
    private static readonly Color TealBorder = new("1EA896");

    private Font? _font;
    private string _label = "";
    private bool _isWarning;
    private bool _isLethal;

    internal NPressureBadge()
    {
        Name = "BellboundPressureBadge";
        MouseFilter = MouseFilterEnum.Ignore;
        ZIndex = 6;
        Size = new Vector2(68f, 20f);
        CustomMinimumSize = Size;
        Visible = false;

        TryLoadFont();
        Connect(CanvasItem.SignalName.Draw, Callable.From(OnDraw));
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

    internal void UpdateState(int amount, bool isPlayerWarning, bool isLethal)
    {
        if (amount <= 0)
        {
            if (Visible)
                Visible = false;
            return;
        }

        string next = isLethal ? $"-{amount}!" : $"-{amount}";
        bool changed = !Visible || _label != next || _isWarning != isPlayerWarning || _isLethal != isLethal;
        _label = next;
        _isWarning = isPlayerWarning;
        _isLethal = isLethal;
        Visible = true;
        if (changed)
            QueueRedraw();
    }

    private void OnDraw()
    {
        if (!ModRuntime.Enabled || !Visible || string.IsNullOrEmpty(_label))
            return;

        Font? font = _font ?? GetThemeDefaultFont();
        Vector2 txtSize = font?.GetStringSize(_label, HorizontalAlignment.Left, -1, 14) ?? new Vector2(30f, 16f);
        float w = Mathf.Max(34f, txtSize.X + 12f);
        float h = 19f;
        var rect = new Rect2(0f, 0f, w, h);

        Color border = _isWarning ? CoralText : (_isLethal ? LethalText : TealBorder);
        Color textC = _isWarning ? CoralText : (_isLethal ? LethalText : TealText);

        DrawRect(rect, BgColor);
        DrawRect(rect, border, filled: false, width: 1.4f);

        if (font != null)
        {
            Vector2 pos = new Vector2((w - txtSize.X) * 0.5f, 14.5f);
            DrawStringOutline(font, pos, _label, HorizontalAlignment.Left, -1, 14, 3, Colors.Black);
            DrawString(font, pos, _label, HorizontalAlignment.Left, -1, 14, textC);
        }
    }
}

using Godot;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;

namespace Bellbound.UI;

internal static class BellboundCombatVfx
{
    private static Font? _cachedFont;

    private static Font? GetFont()
    {
        if (_cachedFont != null && GodotObject.IsInstanceValid(_cachedFont))
            return _cachedFont;
        try
        {
            _cachedFont = ResourceLoader.Load<Font>("res://themes/kreon_bold_shared.tres", null, ResourceLoader.CacheMode.Reuse);
        }
        catch
        {
            _cachedFont = null;
        }
        return _cachedFont;
    }

    internal static void SpawnCallout(Creature? creature, string text, Color color, float yOffset = -96f)
    {
        if (creature == null)
            return;

        NCombatRoom? room = NCombatRoom.Instance;
        Control? container = room?.CombatVfxContainer;
        if (room == null || container == null || !GodotObject.IsInstanceValid(container) || !container.IsInsideTree())
            return;

        NCreature? node = room.GetCreatureNode(creature);
        if (node == null || !GodotObject.IsInstanceValid(node))
            return;

        Font? font = GetFont();
        var label = new Label
        {
            Name = "BellboundCallout",
            Text = text,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ZIndex = 30,
        };
        if (font != null)
            label.AddThemeFontOverride("font", font);
        label.AddThemeFontSizeOverride("font_size", 22);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", 5);

        Vector2 textSize = (font ?? label.GetThemeDefaultFont())?.GetStringSize(text, HorizontalAlignment.Left, -1, 22)
            ?? new Vector2(120f, 26f);
        Vector2 origin = node.VfxSpawnPosition + new Vector2(-textSize.X * 0.5f, yOffset);
        label.Position = origin;
        container.AddChildSafely(label);

        Tween tween = label.CreateTween();
        tween.TweenProperty(label, "position:y", origin.Y - 46f, 0.65f)
            .SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        tween.Parallel().TweenProperty(label, "modulate:a", 0f, 0.40f).SetDelay(0.25f);
        tween.TweenCallback(Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(label))
                label.QueueFree();
        }));
    }

    internal static void SpawnGaseousBurst(Creature? creature, Color tint)
    {
        if (creature == null)
            return;

        NCombatRoom? room = NCombatRoom.Instance;
        Control? container = room?.CombatVfxContainer;
        if (room == null || container == null || !GodotObject.IsInstanceValid(container) || !container.IsInsideTree())
            return;

        NCreature? node = room.GetCreatureNode(creature);
        if (node == null || !GodotObject.IsInstanceValid(node))
            return;

        NGaseousImpactVfx? vfx = NGaseousImpactVfx.Create(node.VfxSpawnPosition, tint);
        if (vfx != null)
            container.AddChildSafely(vfx);
    }
}

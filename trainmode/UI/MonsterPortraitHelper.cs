using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;

namespace TrainMode.UI;

/// <summary>
/// Renders live STS2 NCreatureVisuals Spine portraits inside a clipped frame (either large hero
/// stages on the pre-fight staging screen, miniature section headers, or map hover rows).
/// Frame must be inside the active SceneTree when Populate is called so NCreatureVisuals._Ready()
/// populates SpineBody and Bounds synchronously.
/// </summary>
internal static class MonsterPortraitHelper
{
    internal static Panel CreatePortraitFrame(
        string name,
        float width,
        float height,
        Color? bgColor = null,
        Color? borderColor = null,
        int radius = 6,
        Control.MouseFilterEnum mouseFilter = Control.MouseFilterEnum.Ignore)
    {
        var frame = new Panel
        {
            Name = name,
            MouseFilter = mouseFilter,
            ClipContents = true,
            CustomMinimumSize = new Vector2(width, height),
            Size = new Vector2(width, height),
        };
        frame.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
            bgColor ?? TrainModeStyle.CardBg,
            borderColor ?? TrainModeStyle.CardBorder,
            borderWidth: 1,
            radius: radius,
            padH: 0,
            padV: 0));
        return frame;
    }

    internal static void PopulateWhenInTree(
        Control frame,
        IReadOnlyList<MonsterModel> monsters,
        float frameW,
        float frameH,
        bool dimmed = false,
        int maxShown = 3,
        float pad = 4f,
        float maxScale = 1.35f)
    {
        if (monsters.Count == 0)
            return;

        Vector2 lastSize = Vector2.Zero;
        void TryPopulate()
        {
            if (!GodotObject.IsInstanceValid(frame) || !frame.IsInsideTree())
                return;
            float w = frame.Size.X > 10f ? frame.Size.X : frameW;
            float h = frame.Size.Y > 10f ? frame.Size.Y : frameH;
            var cur = new Vector2(MathF.Round(w), MathF.Round(h));
            if (cur == lastSize)
                return;
            lastSize = cur;
            Populate(frame, monsters, w, h, dimmed, maxShown, pad, maxScale);
        }

        frame.Connect(Control.SignalName.Resized, Callable.From(TryPopulate));
        if (frame.IsInsideTree())
            Callable.From(TryPopulate).CallDeferred();
        else
            frame.Connect(Node.SignalName.TreeEntered, Callable.From(() => Callable.From(TryPopulate).CallDeferred()));
    }

    internal static void Populate(
        Control frame,
        IReadOnlyList<MonsterModel> monsters,
        float frameW,
        float frameH,
        bool dimmed = false,
        int maxShown = 3,
        float pad = 3f,
        float maxScale = 1.25f)
    {
        if (monsters.Count == 0 || !GodotObject.IsInstanceValid(frame))
            return;

        foreach (Node ch in frame.GetChildren())
        {
            frame.RemoveChild(ch);
            ch.QueueFree();
        }

        int count = Math.Min(maxShown, monsters.Count);
        float subW = frameW / count;

        for (int i = 0; i < count; i++)
        {
            MonsterModel canonical = monsters[i];
            var slot = new Control
            {
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Position = new Vector2(subW * i, 0f),
                Size = new Vector2(subW, frameH),
            };
            frame.AddChild(slot);

            try
            {
                MonsterModel mutable = canonical.ToMutable();
                mutable.Rng = Rng.Chaotic;
                mutable.RunRng = new RunRngSet(Rng.Chaotic);
                _ = new Creature(mutable, CombatSide.Enemy, null);

                NCreatureVisuals visuals = mutable.CreateVisuals();
                slot.AddChild(visuals);
                if (visuals.SpineBody != null)
                {
                    mutable.GenerateAnimator(visuals.SpineBody);
                    visuals.SetUpSkin(mutable);
                }
                visuals.UpdatePhobiaMode(mutable);

                Vector2 bPos;
                Vector2 bSize;
                if (TryGetLocalBounds(visuals, out Vector2 foundPos, out Vector2 foundSize))
                {
                    bPos = foundPos;
                    bSize = foundSize;
                }
                else
                {
                    bPos = new Vector2(-80f, -160f);
                    bSize = new Vector2(160f, 160f);
                }

                float availW = Math.Max(8f, subW - pad * 2f);
                float availH = Math.Max(8f, frameH - pad * 2f);
                float scale = Math.Clamp(Math.Min(availW / bSize.X, availH / bSize.Y), 0.03f, maxScale);
                visuals.Scale = new Vector2(scale, scale);
                Vector2 boundsCenter = bPos + bSize * 0.5f;
                visuals.Position = new Vector2(subW * 0.5f, frameH * 0.5f) - boundsCenter * scale;

                if (dimmed)
                    visuals.Modulate = new Color(0.55f, 0.58f, 0.65f, 0.72f);
            }
            catch
            {
                // Keep frame clean if a modded/unusual monster lacks Spine visuals.
            }
        }
    }

    private static bool TryGetLocalBounds(NCreatureVisuals visuals, out Vector2 pos, out Vector2 size)
    {
        Control? bounds = visuals.Bounds;
        if (bounds == null || bounds.Size.X <= 1f || bounds.Size.Y <= 1f)
        {
            pos = Vector2.Zero;
            size = Vector2.Zero;
            return false;
        }

        Vector2 offset = bounds.Position;
        Node? parent = bounds.GetParent();
        while (parent != null && parent != visuals)
        {
            if (parent is Node2D n2)
                offset += n2.Position;
            else if (parent is Control ctrl)
                offset += ctrl.Position;
            parent = parent.GetParent();
        }

        pos = offset;
        size = bounds.Size;
        return true;
    }
}

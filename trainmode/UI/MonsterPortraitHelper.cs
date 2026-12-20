using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Helpers;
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

        // A resize can run during tree entry, before a newly added Spine scene
        // can receive _Ready and bind its Bounds. Fit the settled frame instead.
        frame.Connect(Control.SignalName.Resized, Callable.From(TryPopulate), (uint)GodotObject.ConnectFlags.Deferred);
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
            // Transform the mount, preserving the scene's authored origin, scale and skin.
            var slot = new Node2D();
            frame.AddChild(slot);

            MonsterModel mutable = canonical.ToMutable();
            mutable.Rng = new Rng(StringHelper.GetDeterministicHashCode(canonical.Id.Entry));
            mutable.RunRng = new RunRngSet(canonical.Id.Entry);
            _ = new Creature(mutable, CombatSide.Enemy, null);

            NCreatureVisuals visuals = mutable.CreateVisuals();
            slot.AddChild(visuals);
            if (visuals.SpineBody != null)
            {
                mutable.GenerateAnimator(visuals.SpineBody);
                visuals.SetUpSkin(mutable);
            }
            visuals.UpdatePhobiaMode(mutable);

            Control bounds = visuals.Bounds;
            Vector2 center = new(subW * (i + 0.5f), frameH * 0.5f);
            void Fit()
            {
                if (!GodotObject.IsInstanceValid(slot) || !slot.IsInsideTree()) return;
                // A container may still be laying out ancestors during _Ready. Measure all
                // four corners in the mount's coordinates, then fit and center in one transform.
                Transform2D relative = slot.GlobalTransform.AffineInverse() * bounds.GetGlobalTransform();
                var box = new Rect2(relative.Origin, Vector2.Zero)
                    .Expand(relative * new Vector2(bounds.Size.X, 0))
                    .Expand(relative * new Vector2(0, bounds.Size.Y))
                    .Expand(relative * bounds.Size);
                if (box.Size.X <= 0 || box.Size.Y <= 0)
                    throw new InvalidOperationException($"Empty visual bounds for {canonical.Id.Entry}.");
                float scale = Math.Min(maxScale, Math.Min((subW - Math.Min(pad * 2, subW * 0.2f)) / box.Size.X,
                    (frameH - Math.Min(pad * 2, frameH * 0.2f)) / box.Size.Y));
                if (!(scale > 0)) throw new InvalidOperationException("No space for the monster portrait.");
                slot.Transform = new Transform2D(Vector2.Right * scale, Vector2.Down * scale,
                    center - box.GetCenter() * scale);
            }
            bounds.Resized += Fit;
            Fit();
            Callable.From(Fit).CallDeferred();

            if (dimmed)
                visuals.Modulate = new Color(0.55f, 0.58f, 0.65f, 0.72f);
        }
    }
}

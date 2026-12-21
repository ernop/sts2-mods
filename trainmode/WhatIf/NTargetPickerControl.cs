using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.UI;

namespace TrainMode.WhatIf;

internal sealed partial class NTargetPickerControl : HBoxContainer
{
    private readonly Button _select = new()
    {
        Name = "TrainModeWhatIfTargetSelect", ClipText = true, Alignment = HorizontalAlignment.Left,
        SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter,
        TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
    };
    private readonly Panel _portrait = MonsterPortraitHelper.CreatePortraitFrame("TrainModeWhatIfTargetPortrait", 192, 118);
    private readonly Label _odds = NPickerPopup.LabelFor("Fight target", TrainModeStyle.LightSlate);
    private readonly OptionButton _hp = new()
    {
        Name = "TrainModeWhatIfEnemyHpSelect", SizeFlagsVertical = SizeFlags.ShrinkCenter,
        TooltipText = "Enemy starting HP multiplier",
    };
    private readonly WhatIfDecisionSession _session;
    private readonly IReadOnlyList<WhatIfTarget> _targets;
    private readonly RunState _state;
    private readonly Control _panel;
    private readonly TargetList _popup;
    internal IReadOnlyList<WhatIfTarget> Targets => _targets;
    internal WhatIfTarget Selected => _targets[_session.SelectedTargetIndex];
    internal event Action? SelectionChanged;

    internal NTargetPickerControl(Control panel, RunState state, WhatIfDecisionSession session)
    {
        _panel = panel;
        _state = state;
        _session = session;
        _targets = TargetCatalog.Build(state, session);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 12);
        AddChild(_portrait);
        CombatMonsterHoverHost.AttachPortraitHover(_portrait, () => Guides(Selected), panel, state);
        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        _odds.Name = "TrainModeTargetOdds";
        _odds.ClipText = true;
        _odds.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        column.AddChild(_odds);
        TrainModeStyle.StyleActionButton(_select, ActionButtonRole.Neutral, TrainModeStyle.SizeTableCell);
        column.AddChild(_select);
        AddChild(column);
        _popup = new TargetList(this);
        for (int i = 0; i < SpecialFightLogic.HpMultipliers.Count; i++)
            _hp.AddItem(SpecialFightLogic.FormatMultiplierOptionLabel(SpecialFightLogic.HpMultipliers[i]), i);
        TrainModeStyle.StyleOptionButton(_hp, TrainModeStyle.SizeCaption, minHeight: 46);
        _hp.Select(session.AltSeeds.SelectedHpMultiplierIndex);
        _hp.ItemSelected += idx =>
        {
            session.AltSeeds.SelectedHpMultiplierIndex = (int)idx;
            SelectionChanged?.Invoke();
        };
        var hpColumn = new VBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        hpColumn.AddChild(NPickerPopup.LabelFor("Enemy HP", TrainModeStyle.MutedGray));
        hpColumn.AddChild(_hp);
        AddChild(hpColumn);
        Select(session.SelectedTargetIndex);
    }

    private IReadOnlyList<MonsterGuide> Guides(WhatIfTarget target) =>
        target.IsRandomWeighted
            ? Array.Empty<MonsterGuide>()
            : GuideResolver.BuildMultiCombatGuide(TargetCatalog.Resolve(target), _state,
                SpecialFightLogic.GetMultiplierAt(_session.AltSeeds.SelectedHpMultiplierIndex)).Monsters;

    private static string BuildPortraitTooltip(WhatIfTarget target)
    {
        if (!target.IsRandomWeighted || target.WeightedPool is not { Count: > 0 } pool)
            return "Monster moves and probabilities";
        var lines = pool.Select(p => $"• {p.DisplayName} ({PublicDistributionMath.FormatPercent(p.Probability)})");
        return $"Random roll from {pool.Count} legal encounters:\n{string.Join("\n", lines)}";
    }

    private void Select(int index)
    {
        _session.SelectedTargetIndex = index;
        var target = Selected;
        _odds.Text = target.WeightedPool is { } pool
            ? TargetCatalogBuilder.DescribeRoll(pool)
            : target.Fantasy ? $"Challenge · {target.Section}" : target.Section;
        _odds.TooltipText = _odds.Text;
        _select.TooltipText = target.Label +
            (target.Chance is { } chance ? $"  {PublicDistributionMath.FormatPercent(chance)}" : "");
        _select.Text = _select.TooltipText + "   ▾";
        _portrait.TooltipText = BuildPortraitTooltip(target);
        CombatMonsterHoverHost.HideOverlayFor(_portrait);
        ClearPortrait(_portrait);
        DrawPortrait(_portrait, target);
        SelectionChanged?.Invoke();
    }

    internal void SetDisabled(bool disabled) => _select.Disabled = _hp.Disabled = disabled;

    private static void ClearPortrait(Panel frame)
    {
        foreach (Node content in frame.GetChildren())
        {
            frame.RemoveChild(content);
            content.QueueFree();
        }
    }

    private static void DrawPortrait(Panel frame, WhatIfTarget target)
    {
        var models = TargetCatalog.Representatives(TargetCatalog.Resolve(target));
        var content = new Control { MouseFilter = MouseFilterEnum.Ignore };
        frame.AddChild(content);
        content.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        int maxShown = target.IsRandomWeighted ? Math.Min(3, models.Count) : models.Count;
        MonsterPortraitHelper.PopulateWhenInTree(content, models, frame.CustomMinimumSize.X,
            frame.CustomMinimumSize.Y, maxShown: maxShown, pad: 2);
    }

    private sealed partial class TargetList : NPickerPopup
    {
        private readonly NTargetPickerControl _owner;
        private readonly List<(HBoxContainer Row, Panel Frame, Button Button, Label Heading)> _rows = new();
        private readonly Label _challenge = LabelFor("Fantasy & Challenge Fights", TrainModeStyle.Gold);
        private readonly Queue<int> _pending = new();
        private bool _scheduled;

        internal TargetList(NTargetPickerControl owner) : base(owner._panel, owner._select,
            "Fight targets", "Target", "Fight, act or enemy name", "No matching fights")
        {
            _owner = owner;
            Name = "TrainModeTargetList";
            Label? heading = null;
            bool fantasy = false;
            for (int i = 0; i < owner._targets.Count; i++)
            {
                var target = owner._targets[i];
                if (target.Fantasy && !fantasy)
                {
                    Rows.AddChild(_challenge);
                    fantasy = true;
                    heading = null;
                }
                if (heading?.Text != target.Section)
                {
                    heading = LabelFor(target.Section, fantasy ? TrainModeStyle.LightSlate : TrainModeStyle.Gold);
                    Rows.AddChild(heading);
                }
                int index = i;
                var row = new HBoxContainer();
                var frame = MonsterPortraitHelper.CreatePortraitFrame($"TrainModeTargetImage_{i}", 116, 76);
                frame.TooltipText = BuildPortraitTooltip(target);
                row.AddChild(frame);
                CombatMonsterHoverHost.AttachPortraitHover(frame, () => owner.Guides(target), owner._panel, owner._state);
                var button = ChoiceButton(target.Label, $"TrainModeTargetRow_{i}");
                button.Alignment = HorizontalAlignment.Left;
                button.SizeFlagsHorizontal = button.SizeFlagsVertical = SizeFlags.ExpandFill;
                button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                row.AddChild(button);
                if (target.Chance is { } chance)
                {
                    var badge = TrainModeStyle.MakeBadgePill(PublicDistributionMath.FormatPercent(chance),
                        TrainModeStyle.CardBg, TrainModeStyle.FrameBorder, TrainModeStyle.Cream);
                    badge.SizeFlagsVertical = SizeFlags.ShrinkCenter;
                    row.AddChild(badge);
                }
                var enemyNames = TargetCatalog.Resolve(target).SelectMany(e => e.CanonicalInstance.AllPossibleMonsters)
                    .DistinctBy(m => m.Id).Select(m => GuideResolver.SafeLocText(m.CanonicalInstance.Title, m.Id.Entry));
                string act = GuideResolver.SafeLocText(target.Owner.Title, target.Owner.Id.Entry);
                string search = $"{act} {target.Section} {target.Label} {string.Join(" ", enemyNames)}";
                AddChoice(row, button, search, () => Pick(index));
                _rows.Add((row, frame, button, heading));
            }
            Scroll.GetVScrollBar().ValueChanged += _ => UpdateViewport();
            Scroll.Resized += UpdateViewport;
            Rows.SortChildren += UpdateViewport;
            VisibilityChanged += UpdateViewport;
        }

        private void Pick(int index)
        {
            _owner.Select(index);
            Close();
        }

        protected override void OnFiltered()
        {
            foreach (var entry in _rows) entry.Heading.Visible = false;
            bool challenge = false;
            for (int i = 0; i < _rows.Count; ++i)
            {
                var entry = _rows[i];
                if (!entry.Row.Visible) continue;
                entry.Heading.Visible = true;
                challenge |= _owner._targets[i].Fantasy;
            }
            _challenge.Visible = challenge;
            UpdateViewport();
        }

        protected override void OnOpen()
        {
            var button = _rows[_owner._session.SelectedTargetIndex].Button;
            foreach (var row in _rows)
                row.Button.AddThemeColorOverride("font_color", row.Button == button ? TrainModeStyle.Gold : TrainModeStyle.Cream);
            Callable.From(() =>
            {
                if (!IsInstanceValid(this) || !IsVisibleInTree() || Search.Text.Length > 0) return;
                Scroll.EnsureControlVisible(button);
                UpdateViewport();
            }).CallDeferred();
        }

        private void UpdateViewport()
        {
            _pending.Clear();
            if (!IsInsideTree()) return;
            Rect2 view = Scroll.GetGlobalRect();
            for (int i = 0; i < _rows.Count; i++)
            {
                Panel frame = _rows[i].Frame;
                if (!IsVisibleInTree() || !frame.IsVisibleInTree() || !view.Intersects(frame.GetGlobalRect()))
                {
                    CombatMonsterHoverHost.HideOverlayFor(frame);
                    ClearPortrait(frame);
                }
                else if (frame.GetChildCount() == 0) _pending.Enqueue(i);
            }
            SchedulePortrait();
        }

        private void SchedulePortrait()
        {
            if (_scheduled || _pending.Count == 0 || !IsInsideTree()) return;
            _scheduled = true;
            GetTree().Connect(SceneTree.SignalName.ProcessFrame, Callable.From(RenderNext), (uint)ConnectFlags.OneShot);
        }

        private void RenderNext()
        {
            _scheduled = false;
            if (!IsInstanceValid(this) || !IsVisibleInTree()) return;
            // Defer Spine creation, with live nodes bounded by the scroll viewport.
            if (_pending.TryDequeue(out int index))
                DrawPortrait(_rows[index].Frame, _owner._targets[index]);
            SchedulePortrait();
        }
    }
}

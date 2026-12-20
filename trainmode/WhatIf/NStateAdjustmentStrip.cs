using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using TrainMode.Core;
using TrainMode.Guides;
using TrainMode.Sandbox;
using TrainMode.UI;

namespace TrainMode.WhatIf;

internal sealed partial class NStateAdjustmentStrip : PanelContainer
{
    private readonly Player _player;
    private readonly WhatIfDecisionSession _session;
    private readonly List<PotionModel> _added = new();
    private readonly Label _hp = NPickerPopup.LabelFor("", TrainModeStyle.Cream);
    private readonly Label _slots = NPickerPopup.LabelFor("", TrainModeStyle.LightSlate);
    private readonly HBoxContainer _icons = new();
    private readonly List<(int Step, Button Button)> _hpButtons = new();
    private readonly Button _resetBtn;
    private readonly Button _add;
    private readonly NPickerPopup _picker;
    private readonly Action _changed;
    private bool _disabled;
    private int OriginalHp => _session.Historical?.EndingHp ?? _player.Creature.CurrentHp;
    private int DefaultStartHp => OriginalHp <= 0 ? MaxHp : OriginalHp;
    private int MaxHp => _player.Creature.MaxHp;
    private int Available => _player.MaxPotionCount - _player.Potions.Count() - _added.Count;
    internal string PotionKey => TrialComparison.PotionKey(_added.Select(p => p.Id.Entry));
    internal int AddedCount => _added.Count;

    internal NStateAdjustmentStrip(Control panel, Player player, WhatIfDecisionSession session, Action changed)
    {
        Name = "TrainModeStateAdjustments";
        _session = session;
        _player = player;
        _changed = changed;
        TrainModeStyle.StyleCardPanel(this, TrainModeStyle.CardBorder, radius: 8, padH: 12, padV: 6);
        var flow = new HFlowContainer();
        flow.AddThemeConstantOverride("h_separation", 28);
        flow.AddThemeConstantOverride("v_separation", 8);
        AddChild(flow);
        var health = new HBoxContainer();
        health.AddThemeConstantOverride("separation", 6);
        flow.AddChild(health);
        _hp.Name = "TrainModeStartingHp";
        health.AddChild(_hp);
        foreach (int step in new[] { -10, -5, -1, 1, 5, 10 })
        {
            var stepBtn = NPickerPopup.Action(step.ToString("+0;-0"), () => Adjust(_session.HpOverride + step),
                $"TrainModeHpStep{step}");
            _hpButtons.Add((step, stepBtn));
            health.AddChild(stepBtn);
        }
        _resetBtn = NPickerPopup.Action("Reset", () => Adjust(DefaultStartHp), "TrainModeHpReset");
        health.AddChild(_resetBtn);

        var belt = new HBoxContainer();
        belt.AddThemeConstantOverride("separation", 8);
        flow.AddChild(belt);
        belt.AddChild(_slots);
        belt.AddChild(_icons);
        _add = NPickerPopup.Action("+ Test potion", BuildPotionList, "TrainModeAddPotion");
        belt.AddChild(_add);
        _picker = new NPickerPopup(panel, _add, "Test potions") { Name = "TrainModePotionPicker" };
        TreeEntered += Subscribe;
        TreeExiting += Unsubscribe;
        Refresh();
    }

    internal void SetDisabled(bool disabled)
    {
        _disabled = disabled;
        if (disabled && _picker.Visible) _picker.Close();
        Refresh();
    }

    private void Subscribe()
    {
        _player.PotionDiscarded += InventoryChanged;
        _player.PotionProcured += InventoryChanged;
        _player.UsedPotionRemoved += InventoryChanged;
    }

    private void Unsubscribe()
    {
        _player.PotionDiscarded -= InventoryChanged;
        _player.PotionProcured -= InventoryChanged;
        _player.UsedPotionRemoved -= InventoryChanged;
    }

    private void InventoryChanged(PotionModel potion) => Callable.From(() =>
    {
        if (IsInstanceValid(this) && IsInsideTree()) UpdateState();
    }).CallDeferred();

    private void Adjust(int hp)
    {
        _session.HpOverride = Math.Clamp(hp, 1, MaxHp);
        _session.UseHpOverride = _session.HpOverride != OriginalHp;
        UpdateState();
    }

    private void UpdateState()
    {
        Refresh();
        _changed();
    }

    private static string Title(PotionModel p) => GuideResolver.SafeLocText(p.Title, p.Id.Entry);

    private void AddTip(Control icon, PotionModel potion)
    {
        var preview = potion.CanonicalInstance.ToMutable();
        preview.Owner = _player;
        icon.MouseEntered += () => NHoverTipSet.CreateAndShow(icon, preview.HoverTips, HoverTipAlignment.Left);
        icon.MouseExited += () => NHoverTipSet.Remove(icon);
        icon.TreeExiting += () => NHoverTipSet.Remove(icon);
    }

    private void Refresh()
    {
        if (!_session.UseHpOverride) _session.HpOverride = DefaultStartHp;
        string source = _session.Historical is { HasFloor: false } ? "Character base"
            : _session.Finished ? "Ending" : "Live";
        bool changed = _session.HpOverride != OriginalHp;
        _hp.Text = $"Starting HP   {_session.HpOverride}/{MaxHp}" + (changed ? $"   ({source} {OriginalHp})" : "");
        _hp.AddThemeColorOverride("font_color", changed ? TrainModeStyle.Gold : TrainModeStyle.Cream);
        _resetBtn.TooltipText = $"Default starting HP · {DefaultStartHp}/{MaxHp}";
        foreach (var (step, button) in _hpButtons)
            button.Disabled = _disabled || (step < 0 ? _session.HpOverride <= 1 : _session.HpOverride >= MaxHp);
        _resetBtn.Disabled = _disabled || _session.HpOverride == DefaultStartHp;
        foreach (Node icon in _icons.GetChildren())
        {
            _icons.RemoveChild(icon);
            icon.QueueFree();
        }
        foreach (var potion in _player.Potions)
        {
            var icon = new TextureRect
            {
                Texture = potion.Image, CustomMinimumSize = new Vector2(44, 44),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = MouseFilterEnum.Stop,
            };
            _icons.AddChild(icon);
            AddTip(icon, potion);
        }
        for (int i = 0; i < _added.Count; i++)
        {
            int index = i;
            var remove = NPickerPopup.Action("Test ×", () =>
            {
                _added.RemoveAt(index);
                UpdateState();
            }, $"TrainModeRemovePotion_{i}");
            remove.Disabled = _disabled;
            remove.Icon = _added[i].Image;
            remove.ExpandIcon = true;
            remove.CustomMinimumSize = new Vector2(120, 44);
            _icons.AddChild(remove);
            AddTip(remove, _added[i]);
        }
        bool blocked = _player.Relics.Any(r => r is Sozu);
        _slots.Text = blocked ? "Potions · Sozu blocks new potions" : $"Potions   {_player.MaxPotionCount - Available}/{_player.MaxPotionCount}";
        _add.Disabled = _disabled || blocked || Available <= 0;
    }

    private LineEdit? _search;

    private void BuildPotionList()
    {
        if (_search == null)
        {
            _search = new LineEdit { Name = "TrainModePotionSearch", PlaceholderText = "Potion name", ClearButtonEnabled = true };
            _picker.Body.AddChild(_search);
            _picker.Body.MoveChild(_search, 1);
            foreach (var potion in PotionFactory.GetPotionOptions(_player).DistinctBy(p => p.Id).OrderBy(Title))
            {
                var button = NPickerPopup.Action(Title(potion), () =>
                {
                    if (Available <= 0) throw new InvalidOperationException("No free potion slot.");
                    _added.Add(potion);
                    _picker.Close();
                    UpdateState();
                }, $"TrainModeTestPotion_{potion.Id.Entry}");
                button.Alignment = HorizontalAlignment.Left;
                button.Icon = potion.Image;
                button.ExpandIcon = true;
                button.AddThemeConstantOverride("icon_max_width", 44);
                button.CustomMinimumSize = new Vector2(0, 56);
                _picker.Rows.AddChild(button);
                AddTip(button, potion);
            }
            _search.TextChanged += filter =>
            {
                foreach (var button in _picker.Rows.GetChildren().OfType<Button>())
                    button.Visible = button.Text.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
                _picker.Scroll.ScrollVertical = 0;
            };
        }
        _search.Text = "";
        _search.EmitSignal(LineEdit.SignalName.TextChanged, "");
        _search.GrabFocus();
    }

    internal WhatIfCandidate Apply(WhatIfCandidate choice)
    {
        if (_added.Count == 0) return choice;
        if (Available < 0 || _player.Relics.Any(r => r is Sozu))
            throw new InvalidOperationException("The selected test potions cannot be obtained with this belt.");
        var additions = _added.Select(p => new HypotheticalMutation(HypotheticalMutationKind.ProcurePotion,
            Title(p), Potion: p));
        return choice with
        {
            Label = $"Test {string.Join(" + ", _added.Select(Title))} · {choice.Label}",
            Mutations = additions.Concat(choice.Mutations).ToArray(),
        };
    }
}

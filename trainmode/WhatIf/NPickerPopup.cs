using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using TrainMode.UI;

namespace TrainMode.WhatIf;

// A child of the simulator, outside its scrolling content. No separate window or screen context.
internal partial class NPickerPopup : ColorRect
{
    private readonly List<(Control Row, Button Button, string Search, Action Select)> _choices = new();
    protected readonly LineEdit Search = new() { ClearButtonEnabled = true, CustomMinimumSize = new Vector2(0, 44) };
    private readonly Label _empty;
    private readonly Label _count = LabelFor("", TrainModeStyle.MutedGray);
    internal readonly ScrollContainer Scroll = new()
    {
        SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        FollowFocus = true,
    };
    internal readonly VBoxContainer Rows = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly Button _opener;

    internal NPickerPopup(Control panel, Button opener, string title, string kind, string placeholder, string empty)
    {
        _opener = opener;
        Color = new Color("000000AC");
        ZIndex = 10;
        Visible = false;
        panel.AddChild(this);
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var frame = new PanelContainer
        {
            AnchorLeft = 0.19f, AnchorRight = 0.81f, AnchorTop = 0.07f, AnchorBottom = 0.93f,
            MouseFilter = MouseFilterEnum.Stop,
        };
        TrainModeStyle.StyleFramePanel(frame, TrainModeStyle.FrameBorder, radius: 10, padH: 20, padV: 16);
        AddChild(frame);
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 10);
        frame.AddChild(body);
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 14);
        header.AddChild(LabelFor(title, TrainModeStyle.Gold));
        _count.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        header.AddChild(_count);
        header.AddChild(Action("Close", Close));
        body.AddChild(header);
        Search.Name = $"TrainMode{kind}Search";
        Search.PlaceholderText = placeholder;
        Search.AddThemeFontSizeOverride("font_size", TrainModeStyle.SizeBody);
        Search.AddThemeColorOverride("font_color", TrainModeStyle.Cream);
        Search.AddThemeColorOverride("font_placeholder_color", TrainModeStyle.MutedGray);
        Search.AddThemeStyleboxOverride("normal", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.HeaderBg, TrainModeStyle.CardBorder, 1, 6, 12, 5));
        Search.AddThemeStyleboxOverride("focus", TrainModeStyle.MakeFlatBox(
            TrainModeStyle.HeaderBg, TrainModeStyle.Gold, 2, 6, 12, 5));
        body.AddChild(Search);
        _empty = LabelFor(empty, TrainModeStyle.MutedGray);
        _empty.Name = $"TrainMode{kind}Empty";
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        body.AddChild(_empty);
        body.AddChild(Scroll);
        Scroll.AddChild(Rows);
        Search.TextChanged += Filter;
        Search.TextSubmitted += _ =>
        {
            var matches = _choices.Where(c => c.Row.Visible).ToList();
            if (matches.Count == 1) matches[0].Select();
            else if (matches.Count > 1) matches[0].Button.GrabFocus();
        };
        GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Close();
        };
        opener.Pressed += () =>
        {
            Show();
            MoveToFront();
            Search.Clear();
            Filter("");
            Search.GrabFocus();
            OnOpen();
        };
    }

    internal void AddChoice(Control row, Button button, string search, Action select)
    {
        _choices.Add((row, button, search, select));
        button.Pressed += select;
        Rows.AddChild(row);
    }

    private void Filter(string query)
    {
        string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int hits = 0;
        foreach (var item in _choices)
        {
            item.Row.Visible = words.All(w => item.Search.Contains(w, StringComparison.CurrentCultureIgnoreCase));
            if (item.Row.Visible) hits++;
        }
        _empty.Visible = hits == 0;
        _count.Text = $"{hits} of {_choices.Count}";
        Scroll.ScrollVertical = 0;
        OnFiltered();
    }

    protected virtual void OnFiltered() { }
    protected virtual void OnOpen() { }

    internal void Close()
    {
        Hide();
        if (_opener.IsInsideTree() && !_opener.Disabled)
            _opener.GrabFocus();
    }

    public override void _Input(InputEvent input)
    {
        if (IsVisibleInTree() && input is InputEventKey { Keycode: Key.Escape, Pressed: true, Echo: false })
        {
            GetViewport().SetInputAsHandled();
            Close();
        }
    }

    internal static Label LabelFor(string text, Color color)
    {
        var label = new Label
        {
            Text = text, SizeFlagsHorizontal = SizeFlags.ExpandFill, VerticalAlignment = VerticalAlignment.Center,
        };
        TrainModeStyle.ApplyLabelStyle(label, TrainModeStyle.SizeTableCell, color, bold: true);
        return label;
    }

    internal static Button ChoiceButton(string text, string? name)
    {
        var button = new Button { Text = text, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        if (name != null) button.Name = name;
        TrainModeStyle.StyleActionButton(button, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, 40, padH: 10, padV: 3);
        return button;
    }

    internal static Button Action(string text, Action onPress, string? name = null)
    {
        var button = ChoiceButton(text, name);
        button.Pressed += onPress;
        return button;
    }
}

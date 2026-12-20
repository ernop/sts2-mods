using System;
using Godot;
using TrainMode.UI;

namespace TrainMode.WhatIf;

// A child of the simulator, outside its scrolling content. No separate window or screen context.
internal partial class NPickerPopup : ColorRect
{
    internal readonly VBoxContainer Body = new();
    internal readonly ScrollContainer Scroll = new()
    {
        SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        FollowFocus = true,
    };
    internal readonly VBoxContainer Rows = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly Button _opener;

    internal NPickerPopup(Control panel, Button opener, string title)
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
        frame.AddChild(Body);
        var header = new HBoxContainer();
        header.AddChild(LabelFor(title, TrainModeStyle.Gold));
        header.AddChild(Action("Close", Close));
        Body.AddChild(header);
        Body.AddChild(Scroll);
        Scroll.AddChild(Rows);
        GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Close();
        };
        opener.Pressed += () =>
        {
            Show();
            MoveToFront();
            OnOpen();
        };
    }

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

    internal static Button Action(string text, Action onPress, string? name = null)
    {
        var button = new Button { Text = text, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        if (name != null) button.Name = name;
        TrainModeStyle.StyleActionButton(button, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, 40, padH: 10, padV: 3);
        button.Pressed += onPress;
        return button;
    }
}

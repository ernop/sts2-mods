using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using TrainMode.Core;

namespace TrainMode.UI;

// The two rows use the history table's existing cells, numbers and tooltips.
internal sealed partial class NAttemptComparison : HBoxContainer
{
    private readonly Button _toggle = new() { Name = "TrainModeCompareAttempts" };
    private readonly OptionButton _first = Picker("TrainModeCompareFirst");
    private readonly OptionButton _second = Picker("TrainModeCompareSecond");
    private readonly Label _versus = new() { Text = "vs", VerticalAlignment = VerticalAlignment.Center };
    private readonly Label _detail = new()
    {
        Name = "TrainModeAttemptDifference", SizeFlagsHorizontal = SizeFlags.ExpandFill,
        VerticalAlignment = VerticalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart,
    };
    private IndexedTrial[] _attempts = Array.Empty<IndexedTrial>();
    private int _total;
    internal AttemptPair? Selection { get; private set; }
    private AttemptPair Current => new(_attempts[_first.Selected], _attempts[_second.Selected]);

    internal NAttemptComparison(Action changed)
    {
        Visible = false;
        AddThemeConstantOverride("separation", 10);
        TrainModeStyle.StyleActionButton(_toggle, ActionButtonRole.Neutral, TrainModeStyle.SizeCaption, 36, padV: 3);
        TrainModeStyle.ApplyLabelStyle(_versus, TrainModeStyle.SizeCaption, TrainModeStyle.MutedGray);
        TrainModeStyle.ApplyLabelStyle(_detail, TrainModeStyle.SizeTableCell, TrainModeStyle.LightSlate);
        AddChild(_toggle);
        AddChild(_first);
        AddChild(_versus);
        AddChild(_second);
        AddChild(_detail);

        void Update(bool comparing)
        {
            Selection = comparing ? Current : null;
            Refresh();
            changed();
        }
        _toggle.Pressed += () => Update(Selection == null);
        // Picking the opposite row reverses the comparison, including with just two attempts.
        _first.ItemSelected += index =>
        {
            if (index == _second.Selected) _second.Select(IndexOf(Selection!.First));
            Update(true);
        };
        _second.ItemSelected += index =>
        {
            if (index == _first.Selected) _first.Select(IndexOf(Selection!.Second));
            Update(true);
        };
    }

    private int IndexOf(IndexedTrial row) => Array.IndexOf(_attempts, row);

    private static OptionButton Picker(string name)
    {
        var picker = new OptionButton
        {
            Name = name, FitToLongestItem = false, ClipText = true,
            CustomMinimumSize = new Vector2(152, 36), TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        TrainModeStyle.StyleOptionButton(picker, TrainModeStyle.SizeCaption, 36);
        return picker;
    }

    internal void SetHistory(IReadOnlyList<SandboxRunSummary> history, SandboxRunSummary? latest)
    {
        Selection = null;
        _total = history.Count;
        _attempts = TrialTableLogic.AssignChronologicalNumbers(history)
            .Where(t => !t.Summary.IsCancelledEffective).ToArray();
        _first.Clear();
        _second.Clear();
        var pair = AttemptPair.Select(_attempts, latest);
        Visible = pair != null;
        if (pair == null) return;
        for (int i = 0; i < _attempts.Length; i++)
        {
            var trial = _attempts[i];
            var s = trial.Summary;
            string text = $"#{trial.TrialNumber}  {TrialTableLogic.ChoiceName(s.CandidateLabel)}";
            string tip = TrialTableLogic.BuildRowTooltip(trial.TrialNumber, s);
            _first.AddItem(text);
            _second.AddItem(text);
            _first.SetItemTooltip(i, tip);
            _second.SetItemTooltip(i, tip);
            if (trial == pair.First) _first.Select(i);
            if (trial == pair.Second) _second.Select(i);
        }
        Refresh();
    }

    private void Refresh()
    {
        bool focused = Selection != null;
        _toggle.Text = focused ? $"All attempts ({_total})" : "Compare attempts";
        _toggle.TooltipText = focused ? "Full history with sorting and exclusions" :
            "Two attempts from this fight. Excluded attempts stay in the full history.";
        _first.Visible = _second.Visible = _versus.Visible = focused;
        var (a, b) = Current;
        _first.TooltipText = _first.Text;
        _second.TooltipText = _second.Text;
        string prefix = focused ? "" : $"#{a.TrialNumber} vs #{b.TrialNumber}   ";
        _detail.Text = prefix + AttemptPair.Describe(a.Summary, b.Summary);
    }
}

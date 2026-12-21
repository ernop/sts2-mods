using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using TrainMode.Core;
using TrainMode.UI;

namespace TrainMode.WhatIf;

internal sealed partial class NCardRewardChoiceStrip : VBoxContainer
{
    private readonly List<(NGridCardHolder Holder, Callable Press)> _holders = new();
    private readonly Dictionary<int, Panel> _frames = new();
    private readonly Dictionary<int, Label> _evidence = new();
    private readonly string _offerId;
    private readonly Button _skip = new()
    {
        Text = "Skip", ToggleMode = true, SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
        CustomMinimumSize = new Vector2(280, 54),
    };
    private readonly WhatIfDecisionSession _session;

    internal NCardRewardChoiceStrip(WhatIfDecisionSession session, Player owner)
    {
        Name = "TrainModeCardRewardChoices";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 10);
        _session = session;
        // Slot number is meaningful only within this ordered set of offers. The actual
        // pick, removing it, and adding the same card can all have similar titles.
        _offerId = StateSnapshotHasher.EvidenceId(session.Candidates.Select(c => new
        {
            Card = c.PreviewCard == null ? null : RunStateRecorder.StampCard(c.PreviewCard.ToSerializable()),
            Changes = c.Mutations.Select(m => new { m.Kind, m.DeckCardIndex }),
        }));
        bool isCounterfactual = session.Candidates.Any(c =>
            c.PreviewCard == null
                ? !string.Equals(c.Label, "Skip (Current Deck)", StringComparison.Ordinal)
                : !c.Label.StartsWith("+", StringComparison.Ordinal));
        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            CustomMinimumSize = new Vector2(0, NCard.defaultSize.Y + (isCounterfactual ? 80 : 48)),
        };
        var row = new HBoxContainer { Alignment = AlignmentMode.Center, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 34);
        scroll.AddChild(row);
        AddChild(scroll);
        AddChild(_skip);
        TrainModeStyle.StyleActionButton(_skip, ActionButtonRole.SafeTest, TrainModeStyle.SizeActionButton, minHeight: 54);
        _skip.AddThemeStyleboxOverride("pressed", TrainModeStyle.MakeFlatBox(TrainModeStyle.RowHoverBg, TrainModeStyle.Gold, 3, 8, 12, 4));
        Vector2 restingFrameSize = NCard.defaultSize * NCardHolder.smallScale + new Vector2(18f, 18f);
        bool hasSkip = false;
        for (int i = 0; i < session.Candidates.Count; i++)
        {
            int index = i;
            var choice = session.Candidates[i];
            var line = new Label
            {
                Name = $"TrainModeRewardEvidence_{index}", HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = MouseFilterEnum.Stop, SizeFlagsHorizontal = SizeFlags.ExpandFill,
                ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            };
            TrainModeStyle.ApplyLabelStyle(line, TrainModeStyle.SizeCaption, TrainModeStyle.MutedGray);
            _evidence.Add(index, line);
            if (choice.PreviewCard == null)
            {
                hasSkip = true;
                AddChild(line);
                _skip.Name = $"TrainModeWhatIfCandidateBtn_{index}";
                _skip.Text = string.Equals(choice.Label, "Skip (Current Deck)", StringComparison.Ordinal) ? "Skip" : choice.Label;
                _skip.TooltipText = $"{choice.Label} · {choice.DetailNote}";
                _skip.Pressed += () => Select(index);
                continue;
            }
            var cardColumn = new VBoxContainer
            {
                Alignment = AlignmentMode.Center,
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
            };
            cardColumn.AddThemeConstantOverride("separation", 4);
            row.AddChild(cardColumn);

            var slot = new Control { CustomMinimumSize = NCard.defaultSize + new Vector2(16, 12) };
            cardColumn.AddChild(slot);
            var frame = new Panel
            {
                MouseFilter = MouseFilterEnum.Ignore,
                Size = restingFrameSize,
                CustomMinimumSize = restingFrameSize,
            };
            frame.AddThemeStyleboxOverride("panel", TrainModeStyle.MakeFlatBox(
                new Color("49391766"), TrainModeStyle.Gold, 3, 14, 0, 0));
            slot.AddChild(frame);
            _frames.Add(index, frame);
            // NCard.Model marks owned cards as seen. Bind the private model before assigning its owner.
            var preview = CardModel.FromSerializable(choice.PreviewCard.ToSerializable());
            var card = NCard.Create(preview) ?? throw new InvalidOperationException("Native card unavailable.");
            preview.Owner = owner;
            var holder = NGridCardHolder.Create(card) ?? throw new InvalidOperationException("Native holder unavailable.");
            holder.Name = $"TrainModeRewardHolder_{index}";
            var press = Callable.From<NCardHolder>(_ => Select(index));
            _holders.Add((holder, press));
            holder.Connect(NCardHolder.SignalName.Pressed, press);
            slot.AddChild(holder);
            void CenterSlot()
            {
                Vector2 mid = slot.Size * 0.5f;
                holder.Position = mid;
                frame.Position = mid - restingFrameSize * 0.5f;
            }
            slot.Resized += CenterSlot;
            CenterSlot();

            if (isCounterfactual)
            {
                bool actualPick = choice.Mutations.Count == 0;
                string badgeText = actualPick ? "Actual pick" :
                    choice.Label.StartsWith("Swap for ", StringComparison.Ordinal) ? "Swap in" : "Add to deck";
                var badge = TrainModeStyle.MakeBadgePill(
                    badgeText,
                    actualPick ? TrainModeStyle.HeaderBg : TrainModeStyle.CardBg,
                    actualPick ? TrainModeStyle.Gold : TrainModeStyle.CardBorder,
                    actualPick ? TrainModeStyle.Gold : TrainModeStyle.LightSlate,
                    TrainModeStyle.SizeMicro,
                    bold: actualPick);
                badge.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
                badge.TooltipText = $"{choice.Label} · {choice.DetailNote}";
                cardColumn.AddChild(badge);
            }
            cardColumn.AddChild(line);
        }
        _skip.Visible = hasSkip;
        Ready += InitializeCards;
        TreeExiting += ReleaseCards;
        Select(session.SelectedCandidateIndex);
    }

    internal RewardTest TestFor(WhatIfTarget target) => new(_offerId, target.TestId(),
        SpecialFightLogic.GetMultiplierAt(_session.AltSeeds.SelectedHpMultiplierIndex));

    internal void UpdateEvidence(IReadOnlyList<SandboxRunSummary> decision, WhatIfTarget target)
    {
        var scores = RewardEvidence.ByOption(decision, TestFor(target));
        foreach (var (index, line) in _evidence)
        {
            var stats = scores.GetValueOrDefault(index);
            line.Visible = scores.Count > 0;
            line.Text = RewardEvidence.Caption(stats);
            line.TooltipText = $"{target.Label} · Current setup, this session\n{line.Text}";
            if (stats is { Trials: > 0 })
            {
                line.TooltipText += "\nWins / finished fresh fights. Average net HP change on wins includes healing.";
                if (stats.Exclusions.Length > 0) line.TooltipText += "\n" + stats.Exclusions;
            }
            line.AddThemeColorOverride("font_color", stats is not { Trials: > 0 } ? TrainModeStyle.MutedGray :
                stats.Defeats > 0 ? TrainModeStyle.WarnAmber : TrainModeStyle.Cream);
        }
    }

    private void InitializeCards()
    {
        foreach (var (holder, _) in _holders)
        {
            holder.Scale = holder.SmallScale;
            holder.CardNode!.UpdateVisuals(PileType.None, CardPreviewMode.Normal);
            holder.CardNode.ActivateRewardScreenGlow();
        }
    }

    private void Select(int index)
    {
        _session.SelectedCandidateIndex = index;
        foreach (var (i, frame) in _frames) frame.Visible = index == i;
        _skip.SetPressedNoSignal(!_frames.ContainsKey(index));
    }

    internal void SetDisabled(bool disabled)
    {
        foreach (var (holder, _) in _holders) holder.SetClickable(!disabled);
        _skip.Disabled = disabled;
    }

    internal void ReleaseCards()
    {
        // NGridCardHolder._ExitTree returns its own NCard. Only return the holder here.
        foreach (var (holder, press) in _holders)
        {
            NHoverTipSet.Remove(holder);
            holder.Disconnect(NCardHolder.SignalName.Pressed, press);
            holder.QueueFreeSafely();
        }
        _holders.Clear();
    }
}

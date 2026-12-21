using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Models;
using TrainMode.Core;
using TrainMode.Sandbox;

namespace TrainMode.WhatIf;

internal sealed record WhatIfCandidate(
    string Label,
    IReadOnlyList<HypotheticalMutation> Mutations,
    string DetailNote,
    CardModel? PreviewCard = null);

internal sealed record WhatIfTarget(
    string Label,
    bool IsRandomWeighted,
    string? FixedEncounterId,
    IReadOnlyList<EncounterProbability>? WeightedPool,
    IReadOnlyList<string>? MultiEncounterIds = null)
{
    public ActModel Owner { get; init; } = null!;
    public string Section { get; init; } = "";
    public double? Chance { get; init; }
    public bool Fantasy { get; init; }
    public ModelId? ParentEventId { get; init; }
    public bool ShouldResumeParentEvent { get; init; } = true;
    public bool IsMultiEncounter => MultiEncounterIds is { Count: > 1 };

    internal string TestId() => StateSnapshotHasher.EvidenceId(new
    {
        Act = Owner.Id.Entry, FixedEncounterId, MultiEncounterIds,
        Pool = WeightedPool?.Select(p => new { p.Id, p.Probability }),
        Event = ParentEventId?.Entry, ShouldResumeParentEvent,
    });
}

internal sealed record ShopSimCardItem(
    string Key,
    CardModel Card,
    int Cost,
    bool IsOnSale,
    bool IsColorless)
{
    public int BaseCost { get; init; } = Cost;
}

internal sealed record ShopSimRelicItem(
    string Key,
    RelicModel Relic,
    int Cost)
{
    public int BaseCost { get; init; } = Cost;
}

internal sealed record ShopSimPotionItem(
    string Key,
    PotionModel Potion,
    int Cost)
{
    public int BaseCost { get; init; } = Cost;
}

internal sealed record ShopSimCatalog(
    int PlayerGold,
    int CurrentPotionCount,
    int MaxPotionSlots,
    IReadOnlyList<ShopSimCardItem> Cards,
    IReadOnlyList<ShopSimRelicItem> Relics,
    IReadOnlyList<ShopSimPotionItem> Potions,
    int? CardRemovalCost,
    bool HasShopRefillRelic = false,
    string? ShopRefillRelicName = null)
{
    public int? RemovalBaseCost { get; init; } = CardRemovalCost;
}

internal sealed class WhatIfDecisionSession
{
    public string ScreenTitle { get; }
    public AltSeedSession AltSeeds { get; }
    public IReadOnlyList<WhatIfCandidate> Candidates { get; }
    public WhatIfTarget? PinnedPrimaryTarget { get; }
    public ShopSimCatalog? ShopCatalog { get; }
    public Action? OnClosedCallback { get; }

    public int SelectedCandidateIndex { get; set; }
    public int SelectedTargetIndex { get; set; }
    public bool Finished { get; init; }
    public bool CardChoices { get; init; }
    public HistoricalRun? Historical { get; init; }
    public bool CurrentDeckOnly { get; init; }
    public bool UseHpOverride { get; set; }
    public int HpOverride { get; set; }

    public WhatIfDecisionSession(
        string screenTitle,
        AltSeedSession altSeeds,
        IReadOnlyList<WhatIfCandidate> candidates,
        int currentHp,
        WhatIfTarget? pinnedPrimaryTarget = null,
        ShopSimCatalog? shopCatalog = null,
        Action? onClosedCallback = null)
    {
        ScreenTitle = screenTitle;
        AltSeeds = altSeeds;
        Candidates = candidates;
        PinnedPrimaryTarget = pinnedPrimaryTarget;
        ShopCatalog = shopCatalog;
        OnClosedCallback = onClosedCallback;
        HpOverride = Math.Max(1, currentHp);
    }
}

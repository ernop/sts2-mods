using System.Collections.Generic;
using MegaCrit.Sts2.Core.Models;
using TrainMode.Core;

namespace TrainMode.Sandbox;

internal enum SandboxRoomKind
{
    Combat,
    Event,
}

internal enum HypotheticalMutationKind
{
    AddCard,
    UpgradeDeckCard,
    RemoveDeckCard,
    ObtainRelic,
    ProcurePotion,
    Rest,
}

internal sealed record HypotheticalMutation(
    HypotheticalMutationKind Kind,
    string Description,
    CardModel? Card = null,
    bool Upgraded = false,
    int DeckCardIndex = -1,
    RelicModel? Relic = null,
    PotionModel? Potion = null,
    int Amount = 0)
{
    public int? MerchantBaseCost { get; init; }
}

internal sealed class SandboxScenario
{
    public SandboxRoomKind RoomKind { get; init; } = SandboxRoomKind.Combat;
    public EncounterModel? CanonicalEncounter { get; init; }
    public EventModel? CanonicalEvent { get; init; }
    public string AltSeed { get; init; } = "";
    public string CandidateLabel { get; init; } = "Current State";
    public string TargetName { get; init; } = "";
    public bool IsWhatIf { get; init; }
    public int OriginFloor { get; init; }
    public string? TargetContextTag { get; init; }
    public IReadOnlyList<HypotheticalMutation> Mutations { get; init; } = System.Array.Empty<HypotheticalMutation>();
    public int? OverrideStartHp { get; init; }
    public string? BaseSaveJsonOverride { get; init; }
    public bool PreserveRealSeed { get; init; }
    public string? ParentTrialId { get; init; }
    public bool ReusePracticeSeed { get; init; }
    public bool IsPostFightRefight { get; init; }
    public ModelId? ParentEventIdOverride { get; init; }
    public bool ShouldResumeParentEventOverride { get; init; } = true;

    public string BuildBannerText()
    {
        if (IsPostFightRefight)
            return PreserveRealSeed ? "Refight (same seed)" : "Refight (alt seed)";

        return (ReusePracticeSeed ? "Replay · " : "") + SandboxBannerFormatter.Format(
            IsWhatIf,
            TargetName,
            TargetContextTag,
            CandidateLabel,
            hasMutations: Mutations.Count > 0,
            OverrideStartHp,
            OriginFloor);
    }
}

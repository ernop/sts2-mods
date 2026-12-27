using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Saves.Runs;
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
    public HistoricalRun? Historical { get; init; }
    public ActModel? TargetAct { get; init; }
    public string TestPotionKey { get; init; } = "";
    public RewardPick? Reward { get; init; }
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
    public IReadOnlyList<EncounterModel> AdditionalCanonicalEncounters { get; init; } = System.Array.Empty<EncounterModel>();
    public decimal EnemyHpMultiplier { get; init; } = 1m;
    public bool CapturePostCombatSave { get; init; }
    public bool IsStatsModeAttempt { get; init; }
    public bool PreserveWorldState { get; init; }
    public SerializableRoom? CombatRoomDescriptor { get; init; }
    public string? StatsModeBannerText { get; init; }
    public bool IsMultiEncounter => AdditionalCanonicalEncounters.Count > 0;

    public string EffectiveEncounterId => RoomKind switch
    {
        SandboxRoomKind.Combat when CanonicalEncounter != null && CanonicalEvent == null => SpecialFightLogic.BuildEncounterKey(
            AdditionalCanonicalEncounters.Select(e => e.Id.Entry).Prepend(CanonicalEncounter.Id.Entry).ToArray(),
            EnemyHpMultiplier),
        SandboxRoomKind.Event when CanonicalEvent != null && CanonicalEncounter == null && !IsMultiEncounter && EnemyHpMultiplier == 1m =>
            CanonicalEvent.Id.Entry,
        _ => throw new System.InvalidOperationException("Missing or inconsistent practice target."),
    };

    public string BuildBannerText()
    {
        if (IsStatsModeAttempt && !string.IsNullOrWhiteSpace(StatsModeBannerText))
            return StatsModeBannerText!;

        if (IsPostFightRefight)
        {
            string baseText = PreserveRealSeed ? "Refight (same seed)" : "Refight (alt seed)";
            return EnemyHpMultiplier > 1m
                ? $"{baseText} · {SpecialFightLogic.FormatMultiplier(EnemyHpMultiplier)} HP"
                : baseText;
        }

        if (!IsWhatIf && Mutations.Count == 0 && !OverrideStartHp.HasValue && EnemyHpMultiplier > 1m)
            return $"Training: alt seed · {SpecialFightLogic.FormatMultiplier(EnemyHpMultiplier)} HP";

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

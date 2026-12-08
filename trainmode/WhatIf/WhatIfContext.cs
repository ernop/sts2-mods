using System;
using System.Collections.Generic;
using TrainMode.Core;
using TrainMode.Sandbox;

namespace TrainMode.WhatIf;

internal sealed record WhatIfCandidate(
    string Label,
    IReadOnlyList<HypotheticalMutation> Mutations,
    string DetailNote);

internal sealed record WhatIfTarget(
    string Label,
    bool IsRandomWeighted,
    string? FixedEncounterId,
    IReadOnlyList<EncounterProbability>? WeightedPool);

internal sealed class WhatIfDecisionSession
{
    public string ScreenTitle { get; }
    public AltSeedSession AltSeeds { get; }
    public IReadOnlyList<WhatIfCandidate> Candidates { get; }

    public int SelectedCandidateIndex { get; set; }
    public int SelectedTargetIndex { get; set; }
    public bool UseHpOverride { get; set; }
    public int HpOverride { get; set; }

    public WhatIfDecisionSession(string screenTitle, AltSeedSession altSeeds, IReadOnlyList<WhatIfCandidate> candidates, int currentHp)
    {
        ScreenTitle = screenTitle;
        AltSeeds = altSeeds;
        Candidates = candidates;
        HpOverride = Math.Max(1, currentHp);
    }
}

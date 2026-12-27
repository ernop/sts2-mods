using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrainMode.Core;

internal static class TrialRecordingPolicy
{
    public static bool AllowsRun(bool singlePlayer, int playerCount, bool daily) =>
        singlePlayer && playerCount == 1 && !daily;
}

internal enum TrialSourceKind
{
    RealRoomEntry,
    RealCombat,
    StagingPractice,
    WhatIfSim,
    PostFightRefight,
    PostFightSameSeed,
    StatsModeAttempt,
}

internal sealed record InvalidatedRunRecord(
    string RunId,
    string RealSeed,
    string CharacterId,
    int AscensionLevel,
    string InvalidatedAtUtc,
    int Floor,
    string EncounterId,
    string EncounterName,
    string AcceptedAltSeed,
    bool AcceptedSameSeed,
    int RealEndHp,
    int AcceptedEndHp);

internal enum StateMatchScope
{
    CurrentSession,
    ExactState,
    SameLoadoutWithinHp,
    SameDeckRelics,
}

internal sealed record ModStamp(
    string Id,
    string Version,
    bool AffectsGameplay);

internal sealed record GameVersionStamp(
    string Version,
    string Commit,
    string BuildDateUtc,
    string Branch,
    int MainAssemblyHash,
    List<ModStamp> GameplayMods,
    string GameplayModsHash);

internal sealed record CardStamp(
    string Id,
    int UpgradeLevel,
    string? EnchantmentId,
    int EnchantmentAmount,
    List<string> Props,
    int? FloorAddedToDeck);

internal sealed record RelicStamp(
    string Id,
    List<string> Props,
    int? FloorAddedToDeck);

internal sealed record PotionStamp(
    string Id,
    int SlotIndex);

internal sealed record StateSnapshot(
    int SchemaVersion,
    string StateId,
    string CombatStateHash,
    string LoadoutHash,
    string DeckRelicHash,
    string FirstSeenUtc,
    GameVersionStamp GameVersion,
    string CharacterId,
    int AscensionLevel,
    string GameMode,
    List<string> Modifiers,
    int CurrentHp,
    int MaxHp,
    int MaxEnergy,
    int BaseOrbSlotCount,
    int MaxPotionSlotCount,
    List<CardStamp> Deck,
    List<RelicStamp> Relics,
    List<PotionStamp> Potions)
{
    // Historical snapshots are shared by loadout. Gold belongs to each trial.
    [JsonIgnore] public int? Gold { get; init; }
}

internal sealed record TrialRecord(
    int SchemaVersion,
    string TrialId,
    string TimestampUtc,
    bool IsReal,
    TrialSourceKind SourceKind,
    string StateId,
    string? OriginStateId,
    List<string> AppliedMutations,
    string RunId,
    string RealSeed,
    string ActId,
    int ActIndex,
    int Floor,
    int ActFloor,
    int Gold,
    string RoomType,
    string EncounterId,
    string EncounterName,
    string CandidateLabel,
    string AltSeed,
    bool HasOutcome,
    SandboxOutcome Outcome,
    int TurnsTaken,
    int StartHp,
    int StartMaxHp,
    int EndHpBeforePostCombatHeals,
    int EndHpFinal,
    int EndMaxHp,
    int GoldDelta,
    List<string> PotionsUsed,
    List<string> PotionsGained,
    List<string> DeckChanges,
    List<string> RelicCounterChanges,
    string RemainingEnemiesSummary,
    List<string>? CardsStolen = null,
    bool IsCancelled = false,
    bool ReusePracticeSeed = false,
    int? BeforeChoiceHp = null,
    int? OriginGold = null,
    string? ParentTrialId = null,
    string TestPotionKey = "",
    RewardPick? Reward = null);

internal sealed record TrialStatusUpdate(
    int SchemaVersion,
    string TrialId,
    bool IsCancelled,
    string TimestampUtc);

internal sealed record MatchedTrial(
    TrialRecord Trial,
    StateSnapshot State,
    int HpDiffFromQuery);

internal static class StateSnapshotHasher
{
    public const int CurrentSchemaVersion = 1;

    public static string ComputeGameplayModsHash(IReadOnlyList<ModStamp> mods)
    {
        var sb = new StringBuilder();
        var sorted = mods
            .Where(m => m.AffectsGameplay)
            .OrderBy(m => m.Id, StringComparer.Ordinal)
            .ThenBy(m => m.Version, StringComparer.Ordinal)
            .ToList();
        AppendField(sb, sorted.Count);
        foreach (ModStamp m in sorted)
        {
            AppendField(sb, m.Id);
            AppendField(sb, m.Version);
        }
        return Sha256Hex16(sb.ToString());
    }

    public static StateSnapshot CreateWithHashes(
        GameVersionStamp gameVersion,
        string characterId,
        int ascensionLevel,
        string gameMode,
        IEnumerable<string>? modifiers,
        int currentHp,
        int maxHp,
        int maxEnergy,
        int baseOrbSlotCount,
        int maxPotionSlotCount,
        IEnumerable<CardStamp>? deck,
        IEnumerable<RelicStamp>? relics,
        IEnumerable<PotionStamp>? potions,
        string? firstSeenUtc = null)
    {
        List<string> modList = (modifiers ?? Array.Empty<string>()).ToList();
        List<CardStamp> deckList = (deck ?? Array.Empty<CardStamp>()).Select(NormalizeCard).ToList();
        List<RelicStamp> relicList = (relics ?? Array.Empty<RelicStamp>()).Select(NormalizeRelic).ToList();
        List<PotionStamp> potionList = (potions ?? Array.Empty<PotionStamp>()).ToList();

        string combatHash = ComputeHashInternal(
            gameVersion, characterId, ascensionLevel, gameMode, modList,
            currentHp, maxHp, maxEnergy, baseOrbSlotCount, maxPotionSlotCount,
            deckList, relicList, potionList,
            includeHp: true, includePotions: true);

        string loadoutHash = ComputeHashInternal(
            gameVersion, characterId, ascensionLevel, gameMode, modList,
            currentHp, maxHp, maxEnergy, baseOrbSlotCount, maxPotionSlotCount,
            deckList, relicList, potionList,
            includeHp: false, includePotions: true);

        string deckRelicHash = ComputeHashInternal(
            gameVersion, characterId, ascensionLevel, gameMode, modList,
            currentHp, maxHp, maxEnergy, baseOrbSlotCount, maxPotionSlotCount,
            deckList, relicList, potionList,
            includeHp: false, includePotions: false);

        return new StateSnapshot(
            CurrentSchemaVersion,
            combatHash,
            combatHash,
            loadoutHash,
            deckRelicHash,
            firstSeenUtc ?? DateTimeOffset.UtcNow.ToString("O"),
            gameVersion,
            characterId,
            ascensionLevel,
            gameMode,
            modList,
            currentHp,
            maxHp,
            maxEnergy,
            baseOrbSlotCount,
            maxPotionSlotCount,
            deckList,
            relicList,
            potionList);
    }

    public static StateSnapshot PreviewMutatedState(
        StateSnapshot origin,
        IEnumerable<CardStamp>? addCards = null,
        IEnumerable<(int Index, bool Remove)>? deckOps = null,
        int? overrideHp = null)
    {
        var deck = new List<CardStamp>(origin.Deck);
        if (deckOps != null)
        {
            var removals = new List<int>();
            foreach ((int idx, bool remove) in deckOps)
            {
                if (idx < 0 || idx >= deck.Count)
                    continue;
                if (remove)
                    removals.Add(idx);
                else
                    deck[idx] = deck[idx] with { UpgradeLevel = deck[idx].UpgradeLevel + 1 };
            }
            foreach (int rIdx in removals.Distinct().OrderByDescending(i => i))
                deck.RemoveAt(rIdx);
        }
        if (addCards != null)
            deck.AddRange(addCards);

        int hp = overrideHp.HasValue ? Math.Clamp(overrideHp.Value, 1, origin.MaxHp) : origin.CurrentHp;
        return CreateWithHashes(
            origin.GameVersion,
            origin.CharacterId,
            origin.AscensionLevel,
            origin.GameMode,
            origin.Modifiers,
            hp,
            origin.MaxHp,
            origin.MaxEnergy,
            origin.BaseOrbSlotCount,
            origin.MaxPotionSlotCount,
            deck,
            origin.Relics,
            origin.Potions) with { Gold = origin.Gold };
    }

    public static int ComputeDeckSymmetricDiff(IReadOnlyList<CardStamp> a, IReadOnlyList<CardStamp> b)
    {
        var countsA = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (CardStamp c in a)
        {
            string key = CanonicalCardKey(c);
            countsA[key] = countsA.GetValueOrDefault(key) + 1;
        }
        var countsB = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (CardStamp c in b)
        {
            string key = CanonicalCardKey(c);
            countsB[key] = countsB.GetValueOrDefault(key) + 1;
        }

        int diff = 0;
        foreach (string key in countsA.Keys.Union(countsB.Keys, StringComparer.Ordinal))
            diff += Math.Abs(countsA.GetValueOrDefault(key) - countsB.GetValueOrDefault(key));
        return diff;
    }

    private static string ComputeHashInternal(
        GameVersionStamp gameVersion,
        string characterId,
        int ascensionLevel,
        string gameMode,
        IReadOnlyList<string> modifiers,
        int currentHp,
        int maxHp,
        int maxEnergy,
        int baseOrbSlotCount,
        int maxPotionSlotCount,
        IReadOnlyList<CardStamp> deck,
        IReadOnlyList<RelicStamp> relics,
        IReadOnlyList<PotionStamp> potions,
        bool includeHp,
        bool includePotions)
    {
        var sb = new StringBuilder(512);
        AppendField(sb, CurrentSchemaVersion);
        AppendField(sb, gameVersion.Version);
        AppendField(sb, gameVersion.MainAssemblyHash);
        AppendField(sb, gameVersion.GameplayModsHash);
        AppendField(sb, characterId);
        AppendField(sb, ascensionLevel);
        AppendField(sb, gameMode);

        List<string> sortedMods = modifiers.OrderBy(m => m, StringComparer.Ordinal).ToList();
        AppendField(sb, sortedMods.Count);
        foreach (string mod in sortedMods)
            AppendField(sb, mod);

        if (includeHp)
            AppendField(sb, currentHp);
        AppendField(sb, maxHp);
        AppendField(sb, maxEnergy);
        AppendField(sb, baseOrbSlotCount);
        AppendField(sb, maxPotionSlotCount);

        // Ignore deck draw/acquisition order & FloorAddedToDeck when hashing combat state.
        List<string> cardKeys = deck.Select(CanonicalCardKey).OrderBy(k => k, StringComparer.Ordinal).ToList();
        AppendField(sb, cardKeys.Count);
        foreach (string ck in cardKeys)
            AppendField(sb, ck);

        // Preserve relic order (some STS2 relics trigger sequentially) while ignoring FloorAddedToDeck.
        AppendField(sb, relics.Count);
        foreach (RelicStamp r in relics)
        {
            AppendField(sb, r.Id);
            List<string> sortedProps = r.Props.OrderBy(p => p, StringComparer.Ordinal).ToList();
            AppendField(sb, sortedProps.Count);
            foreach (string p in sortedProps)
                AppendField(sb, p);
        }

        if (includePotions)
        {
            // Ignore slot index when hashing combat state.
            List<string> sortedPotions = potions.Select(p => p.Id).OrderBy(p => p, StringComparer.Ordinal).ToList();
            AppendField(sb, sortedPotions.Count);
            foreach (string pid in sortedPotions)
                AppendField(sb, pid);
        }

        return Sha256Hex16(sb.ToString());
    }

    private static string CanonicalCardKey(CardStamp c)
    {
        string props = c.Props.Count == 0
            ? ""
            : string.Join(",", c.Props.OrderBy(p => p, StringComparer.Ordinal));
        return $"{c.Id}|u{c.UpgradeLevel}|{c.EnchantmentId ?? ""}:{c.EnchantmentAmount}|{props}";
    }

    private static CardStamp NormalizeCard(CardStamp c) =>
        c with { Props = c.Props.OrderBy(p => p, StringComparer.Ordinal).ToList() };

    private static RelicStamp NormalizeRelic(RelicStamp r) =>
        r with { Props = r.Props.OrderBy(p => p, StringComparer.Ordinal).ToList() };

    private static void AppendField(StringBuilder sb, string value)
    {
        sb.Append(value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        sb.Append(':');
        sb.Append(value);
        sb.Append(';');
    }

    private static void AppendField(StringBuilder sb, int value) =>
        AppendField(sb, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    internal static string EvidenceId<T>(T selection) => Sha256Hex16(JsonSerializer.Serialize(selection));

    private static string Sha256Hex16(string payload)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }
}

/// <summary>
/// Crash-resilient append-only JSONL database backed by an in-RAM multi-hash index for O(1) exact
/// combat state lookup, O(k) loadout-within-delta-HP lookup, and deck/relic pool relaxation.
/// </summary>
internal sealed class StateTrialStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _gate = new();
    private readonly string _directoryPath;
    private readonly string _statesPath;
    private readonly string _trialsPath;
    private readonly string _updatesPath;

    private readonly Dictionary<string, StateSnapshot> _statesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TrialRecord>> _trialsByCombatHash = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TrialRecord>> _trialsByLoadoutHash = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TrialRecord>> _trialsByDeckRelicHash = new(StringComparer.Ordinal);
    private readonly Dictionary<(string RunId, string Seed), string> _firstPracticeBySeed = new();
    private readonly HashSet<string> _trialIds = new(StringComparer.Ordinal);
    private readonly List<TrialRecord> _allTrials = new();

    public string DirectoryPath => _directoryPath;
    public int LoadedSkippedLines { get; private set; }

    public int StateCount
    {
        get { lock (_gate) return _statesById.Count; }
    }

    public int TrialCount
    {
        get { lock (_gate) return _allTrials.Count; }
    }

    public StateTrialStore(string directoryPath)
    {
        _directoryPath = directoryPath;
        _statesPath = Path.Combine(directoryPath, "states.jsonl");
        _trialsPath = Path.Combine(directoryPath, "trials.jsonl");
        _updatesPath = Path.Combine(directoryPath, "trial_updates.jsonl");
        ReloadFromDisk();
    }

    public void ReloadFromDisk()
    {
        lock (_gate)
        {
            _statesById.Clear();
            _trialsByCombatHash.Clear();
            _trialsByLoadoutHash.Clear();
            _trialsByDeckRelicHash.Clear();
            _trialIds.Clear();
            _firstPracticeBySeed.Clear();
            _allTrials.Clear();
            LoadedSkippedLines = 0;

            if (File.Exists(_statesPath))
            {
                foreach (string rawLine in File.ReadLines(_statesPath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(rawLine))
                        continue;
                    try
                    {
                        StateSnapshot? st = JsonSerializer.Deserialize<StateSnapshot>(rawLine, JsonOptions);
                        if (st != null && !string.IsNullOrEmpty(st.StateId))
                            _statesById.TryAdd(st.StateId, st);
                        else
                            LoadedSkippedLines++;
                    }
                    catch (JsonException)
                    {
                        LoadedSkippedLines++;
                    }
                }
            }

            if (File.Exists(_trialsPath))
            {
                foreach (string rawLine in File.ReadLines(_trialsPath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(rawLine))
                        continue;
                    try
                    {
                        TrialRecord? tr = JsonSerializer.Deserialize<TrialRecord>(rawLine, JsonOptions);
                        if (tr != null && !string.IsNullOrEmpty(tr.TrialId))
                            IndexTrialLocked(tr);
                        else
                            LoadedSkippedLines++;
                    }
                    catch (JsonException)
                    {
                        LoadedSkippedLines++;
                    }
                }
            }

            if (File.Exists(_updatesPath))
            {
                foreach (string rawLine in File.ReadLines(_updatesPath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(rawLine))
                        continue;
                    try
                    {
                        TrialStatusUpdate? upd = JsonSerializer.Deserialize<TrialStatusUpdate>(rawLine, JsonOptions);
                        if (upd != null && !string.IsNullOrEmpty(upd.TrialId))
                            ApplyTrialCancelledLocked(upd.TrialId, upd.IsCancelled);
                        else
                            LoadedSkippedLines++;
                    }
                    catch (JsonException)
                    {
                        LoadedSkippedLines++;
                    }
                }
            }
        }
    }

    public bool TryGetState(string stateId, out StateSnapshot? state)
    {
        lock (_gate)
            return _statesById.TryGetValue(stateId, out state);
    }

    public void RecordState(StateSnapshot snapshot)
    {
        lock (_gate)
            RecordStateLocked(snapshot);
    }

    public void RecordTrial(StateSnapshot effectiveState, TrialRecord trial, StateSnapshot? originState = null)
    {
        lock (_gate)
        {
            if (originState != null)
                RecordStateLocked(originState);
            RecordStateLocked(effectiveState);

            if (_trialIds.Contains(trial.TrialId))
                return;

            AppendLineLocked(_trialsPath, JsonSerializer.Serialize(trial, JsonOptions));
            IndexTrialLocked(trial);
        }
    }

    public bool SetTrialCancelled(string trialId, bool isCancelled)
    {
        if (string.IsNullOrEmpty(trialId))
            return false;

        lock (_gate)
        {
            if (!_trialIds.Contains(trialId))
                return false;

            var update = new TrialStatusUpdate(
                StateSnapshotHasher.CurrentSchemaVersion,
                trialId,
                isCancelled,
                DateTimeOffset.UtcNow.ToString("O"));
            AppendLineLocked(_updatesPath, JsonSerializer.Serialize(update, JsonOptions));
            return ApplyTrialCancelledLocked(trialId, isCancelled);
        }
    }

    public List<MatchedTrial> QueryMatchingTrials(
        StateSnapshot queryState,
        string? encounterId,
        StateMatchScope scope,
        int maxHpDiff = 5,
        string testPotionKey = "")
    {
        if (scope == StateMatchScope.CurrentSession)
            return new List<MatchedTrial>();

        lock (_gate)
        {
            List<TrialRecord>? bucket = scope switch
            {
                StateMatchScope.ExactState => _trialsByCombatHash.GetValueOrDefault(queryState.CombatStateHash),
                StateMatchScope.SameLoadoutWithinHp => _trialsByLoadoutHash.GetValueOrDefault(queryState.LoadoutHash),
                StateMatchScope.SameDeckRelics => _trialsByDeckRelicHash.GetValueOrDefault(queryState.DeckRelicHash),
                _ => null,
            };

            if (bucket == null || bucket.Count == 0)
                return new List<MatchedTrial>();

            var results = new List<MatchedTrial>(bucket.Count);
            foreach (TrialRecord tr in bucket)
            {
                if (!tr.HasOutcome || tr.SourceKind == TrialSourceKind.RealRoomEntry || tr.TestPotionKey != testPotionKey ||
                    (queryState.Gold.HasValue && queryState.Gold != tr.Gold))
                    continue;
                if (!string.IsNullOrEmpty(encounterId) && !string.Equals(tr.EncounterId, encounterId, StringComparison.Ordinal))
                    continue;
                if (!_statesById.TryGetValue(tr.StateId, out StateSnapshot? matchedState))
                    continue;

                int hpDiff = matchedState.CurrentHp - queryState.CurrentHp;
                if (scope == StateMatchScope.SameLoadoutWithinHp && Math.Abs(hpDiff) > maxHpDiff)
                    continue;

                if (tr.StartHp != matchedState.CurrentHp || tr.StartMaxHp != matchedState.MaxHp)
                    continue;
                results.Add(new MatchedTrial(tr, matchedState with { Gold = tr.Gold }, hpDiff));
            }

            results.Sort((a, b) => string.Compare(b.Trial.TimestampUtc, a.Trial.TimestampUtc, StringComparison.Ordinal));
            return results;
        }
    }

    public static SandboxRunSummary ToSandboxRunSummary(MatchedTrial match, bool isCurrentSession = false)
    {
        TrialRecord t = match.Trial;
        string targetName = !string.IsNullOrEmpty(t.EncounterName) ? t.EncounterName : t.EncounterId;
        return new SandboxRunSummary(
            t.AltSeed,
            t.CandidateLabel,
            targetName,
            t.Outcome,
            t.TurnsTaken,
            t.StartHp,
            t.StartMaxHp,
            t.EndHpBeforePostCombatHeals,
            t.EndHpFinal,
            t.EndMaxHp,
            t.GoldDelta,
            t.PotionsUsed,
            t.PotionsGained,
            t.DeckChanges,
            t.RelicCounterChanges,
            t.RemainingEnemiesSummary,
            IsReal: t.IsReal,
            IsCrossRun: !isCurrentSession,
            SourceFloor: t.Floor,
            HpDiffFromCurrent: match.HpDiffFromQuery,
            RecordedAtUtc: t.TimestampUtc,
            EncounterId: t.EncounterId,
            TrialId: t.TrialId,
            CardsStolen: t.CardsStolen ?? (IReadOnlyList<string>)Array.Empty<string>(),
            IsCancelled: t.IsCancelled || t.Outcome == SandboxOutcome.Cancelled,
            IsSameSeedReplay: t.SourceKind == TrialSourceKind.PostFightSameSeed,
            SourceKind: t.SourceKind,
            EffectiveStateId: t.StateId,
            StartGold: t.Gold,
            ReusePracticeSeed: t.ReusePracticeSeed,
            BeforeChoiceHp: t.BeforeChoiceHp,
            OriginStateId: t.OriginStateId,
            OriginGold: t.OriginGold,
            ParentTrialId: t.ParentTrialId,
            TestPotionKey: t.TestPotionKey,
            EffectiveDeckRelicHash: match.State.DeckRelicHash,
            Reward: t.Reward);
    }

    private bool ApplyTrialCancelledLocked(string trialId, bool isCancelled)
    {
        int idx = _allTrials.FindIndex(t => string.Equals(t.TrialId, trialId, StringComparison.Ordinal));
        if (idx < 0)
            return false;

        TrialRecord prev = _allTrials[idx];
        SandboxOutcome updatedOutcome = !isCancelled && prev.Outcome == SandboxOutcome.Cancelled
            ? SandboxOutcome.EndedEarly
            : prev.Outcome;
        TrialRecord updated = prev with { IsCancelled = isCancelled, Outcome = updatedOutcome };
        _allTrials[idx] = updated;

        if (_statesById.TryGetValue(updated.StateId, out StateSnapshot? st))
        {
            ReplaceInBucket(_trialsByCombatHash, st.CombatStateHash, updated);
            ReplaceInBucket(_trialsByLoadoutHash, st.LoadoutHash, updated);
            ReplaceInBucket(_trialsByDeckRelicHash, st.DeckRelicHash, updated);
        }
        return true;
    }

    private static void ReplaceInBucket(Dictionary<string, List<TrialRecord>> dict, string key, TrialRecord updated)
    {
        if (!dict.TryGetValue(key, out List<TrialRecord>? list))
            return;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].TrialId, updated.TrialId, StringComparison.Ordinal))
            {
                list[i] = updated;
                break;
            }
        }
    }

    private void RecordStateLocked(StateSnapshot snapshot)
    {
        if (_statesById.ContainsKey(snapshot.StateId))
            return;

        AppendLineLocked(_statesPath, JsonSerializer.Serialize(snapshot, JsonOptions));
        _statesById[snapshot.StateId] = snapshot;
    }

    private void IndexTrialLocked(TrialRecord tr)
    {
        if (!_trialIds.Add(tr.TrialId))
            return;
        // Old records predate the explicit reuse flag. Preserve the first exposure
        // in append order, before queries split by encounter, choice, or HP.
        if (!tr.IsReal && tr.SourceKind != TrialSourceKind.PostFightSameSeed)
        {
            string seed = AltSeedSession.CanonicalizeSeed(tr.AltSeed);
            if (seed.Length > 0 && seed == AltSeedSession.CanonicalizeSeed(tr.RealSeed))
                tr = tr with { ReusePracticeSeed = true };
            else if (seed.Length > 0 && !_firstPracticeBySeed.TryAdd((tr.RunId, seed), tr.TrialId))
                tr = tr with
                {
                    ReusePracticeSeed = true,
                    ParentTrialId = tr.ParentTrialId ?? _firstPracticeBySeed[(tr.RunId, seed)],
                };
        }
        _allTrials.Add(tr);

        if (_statesById.TryGetValue(tr.StateId, out StateSnapshot? st))
        {
            AddToBucket(_trialsByCombatHash, st.CombatStateHash, tr);
            AddToBucket(_trialsByLoadoutHash, st.LoadoutHash, tr);
            AddToBucket(_trialsByDeckRelicHash, st.DeckRelicHash, tr);
        }
    }

    private static void AddToBucket(Dictionary<string, List<TrialRecord>> dict, string key, TrialRecord tr)
    {
        if (!dict.TryGetValue(key, out List<TrialRecord>? list))
        {
            list = new List<TrialRecord>();
            dict[key] = list;
        }
        list.Add(tr);
    }

    private void AppendLineLocked(string path, string jsonLine)
    {
        Directory.CreateDirectory(_directoryPath);
        using var sw = new StreamWriter(path, append: true, Encoding.UTF8);
        sw.WriteLine(jsonLine);
        sw.Flush();
    }
}

/// <summary>
/// Read-only exclusions for saves whose outcomes were replaced in older builds.
/// </summary>
internal sealed class InvalidatedRunStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private readonly object _gate = new();
    private readonly string _directoryPath;
    private readonly string _filePath;
    private readonly Dictionary<string, InvalidatedRunRecord> _byRunId = new(StringComparer.Ordinal);

    public string DirectoryPath => _directoryPath;
    public int LoadedSkippedLines { get; private set; }

    public int Count
    {
        get { lock (_gate) return _byRunId.Count; }
    }

    public InvalidatedRunStore(string directoryPath)
    {
        _directoryPath = directoryPath;
        _filePath = Path.Combine(directoryPath, "invalidated_runs.jsonl");
        ReloadFromDisk();
    }

    public void ReloadFromDisk()
    {
        lock (_gate)
        {
            _byRunId.Clear();
            LoadedSkippedLines = 0;
            if (!File.Exists(_filePath))
                return;

            foreach (string rawLine in File.ReadLines(_filePath, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(rawLine))
                    continue;
                try
                {
                    InvalidatedRunRecord? rec = JsonSerializer.Deserialize<InvalidatedRunRecord>(rawLine, JsonOptions);
                    if (rec != null && !string.IsNullOrEmpty(rec.RunId))
                        _byRunId[rec.RunId] = rec;
                    else
                        LoadedSkippedLines++;
                }
                catch (JsonException)
                {
                    LoadedSkippedLines++;
                }
            }
        }
    }

    public bool IsInvalidated(string? runId)
    {
        if (string.IsNullOrEmpty(runId))
            return false;
        lock (_gate)
            return _byRunId.ContainsKey(runId);
    }

    public InvalidatedRunRecord? GetRecord(string? runId)
    {
        if (string.IsNullOrEmpty(runId))
            return null;
        lock (_gate)
            return _byRunId.TryGetValue(runId, out InvalidatedRunRecord? rec) ? rec : null;
    }

    public bool Excludes(string runId, long startedAtSeconds)
    {
        // The old key grouped every run on a seed. A new attempt started after
        // an override must not inherit the previous attempt’s exclusion.
        var record = GetRecord(runId);
        if (record == null) return false;
        return !DateTimeOffset.TryParse(record.InvalidatedAtUtc, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var changed) ||
            startedAtSeconds <= changed.ToUnixTimeSeconds();
    }
}

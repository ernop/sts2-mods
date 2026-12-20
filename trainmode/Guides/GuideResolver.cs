using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.MonsterMoves;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Data;

namespace TrainMode.Guides;

internal enum MoveIntentKind
{
    Unknown,
    Attack,
    MultiAttack,
    Debuff,
    Buff,
    Block,
    Status,
    Summon,
    Escape,
    Sleep,
}

internal sealed record MoveIntentIconSpec(
    IntentType IntentType,
    string Label,
    int LiveDamage,
    int BaseDamage,
    int Repeats,
    int StatusCards);

internal sealed record MonsterMoveGuide(
    string StateId,
    string IntentsSummary,
    string ExtractedDetails,
    string FollowUpText,
    string DisplayName = "",
    MoveIntentKind PrimaryIntent = MoveIntentKind.Unknown,
    string NextStateId = "",
    bool MustPerformOnce = false,
    IReadOnlyList<MoveIntentIconSpec>? IntentSpecs = null);

internal sealed record MonsterRandomOption(
    string StateId,
    string DisplayName,
    double Probability,
    string RuleText,
    MoveRepeatType RepeatType = MoveRepeatType.CanRepeatForever,
    int MaxTimes = 0,
    int Cooldown = 0,
    float RawWeight = 1f);

internal sealed record MonsterBranchGuide(
    string BranchId,
    bool IsRandom,
    IReadOnlyList<MonsterRandomOption> RandomOptions,
    IReadOnlyList<string> ConditionalTargets,
    string ConditionHint,
    IReadOnlyList<string>? ConditionalTargetIds = null);

internal sealed record MonsterPatternStep(
    string Label,
    MoveIntentKind IntentKind,
    string IntentBadge,
    bool IsLoopMarker = false);

internal sealed record MonsterGuide(
    string ClassName,
    string Name,
    int MinHp,
    int MaxHp,
    string InitialStateId,
    IReadOnlyList<string> StartingPowers,
    IReadOnlyList<MonsterMoveGuide> Moves,
    IReadOnlyList<string> Branches,
    MonsterModel? CanonicalMonster = null,
    IReadOnlyList<MonsterBranchGuide>? StructuredBranches = null,
    IReadOnlyList<BehaviorHistoryEntry>? StateLog = null,
    IReadOnlyList<string>? RawBranchConditions = null,
    int? AscensionLevel = null);

internal sealed record CombatGuide(
    string EncounterTitle,
    string RoomTypeLabel,
    bool HasVariableComposition,
    string GoldRangeText,
    string PotionChanceText,
    string CardRarityOddsText,
    IReadOnlyList<MonsterGuide> Monsters,
    double? PotionPercent = null,
    double? RarePercent = null,
    double? UncommonPercent = null,
    double? CommonPercent = null,
    string? RarityPityText = null)
{
    public string FormatRichSummary()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Encounter: {EncounterTitle} ({RoomTypeLabel})");
        if (HasVariableComposition)
            sb.AppendLine("Note: Variable enemy composition/order (generated on entry from real seed; hidden until real entry).");
        sb.AppendLine($"Gold Range: {GoldRangeText}");
        sb.AppendLine($"Potion Drop Chance: {PotionChanceText}");
        sb.AppendLine($"Next card roll: {CardRarityOddsText}");
        sb.AppendLine();

        foreach (MonsterGuide mg in Monsters)
        {
            string hpText = mg.MinHp == mg.MaxHp ? $"{mg.MinHp} HP" : $"{mg.MinHp}-{mg.MaxHp} HP";
            sb.AppendLine($"=== {mg.Name} ({hpText}) ===");
            if (mg.StartingPowers.Count > 0)
                sb.AppendLine("  Starting Powers: " + string.Join(", ", mg.StartingPowers));
            if (!string.IsNullOrEmpty(mg.InitialStateId))
                sb.AppendLine($"  Initial State: {mg.InitialStateId}");
            foreach (MonsterMoveGuide mv in mg.Moves)
            {
                string detailPart = string.IsNullOrEmpty(mv.ExtractedDetails) ? "" : $" | {mv.ExtractedDetails}";
                string nextPart = string.IsNullOrEmpty(mv.FollowUpText) ? "" : $" -> {mv.FollowUpText}";
                sb.AppendLine($"  * {mv.StateId}: [{mv.IntentsSummary}]{detailPart}{nextPart}");
            }
            foreach (string br in mg.Branches)
                sb.AppendLine($"  ? {br}");
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }
}

internal sealed record EventGuide(
    string Title,
    string Description,
    string IsAllowedNote,
    IReadOnlyList<string> OptionSummaries,
    CombatGuide? LinkedCombatGuide)
{
    public string FormatRichSummary()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Event: {Title}");
        if (!string.IsNullOrEmpty(IsAllowedNote))
            sb.AppendLine($"Requirement: {IsAllowedNote}");
        if (!string.IsNullOrEmpty(Description))
        {
            sb.AppendLine();
            sb.AppendLine(Description);
        }
        sb.AppendLine();
        sb.AppendLine("Possible options and base effects");
        if (OptionSummaries.Count == 0)
            sb.AppendLine("  (Dynamic/procedural options — try Alt Seed preview to inspect)");
        else
            foreach (string opt in OptionSummaries)
                sb.AppendLine($"  * {opt}");

        if (LinkedCombatGuide != null)
        {
            sb.AppendLine();
            sb.AppendLine("--- Linked Event Combat ---");
            sb.AppendLine(LinkedCombatGuide.FormatRichSummary());
        }
        return sb.ToString().TrimEnd();
    }
}

internal static class GuideResolver
{
    private static readonly MethodInfo GenerateMoveStateMachineMethod =
        Reflect.Method(typeof(MonsterModel), "GenerateMoveStateMachine", Type.EmptyTypes);

    private static readonly FieldInfo InitialStateField =
        Reflect.Field(typeof(MonsterMoveStateMachine), "_initialState");

    private static readonly MethodInfo ConditionalStatesGetter =
        Reflect.PropertyGetter(typeof(ConditionalBranchState), "States");

    private static readonly FieldInfo ConditionalBranchIdField =
        AccessTools.Field(typeof(ConditionalBranchState).GetNestedType("ConditionalBranch", BindingFlags.NonPublic)!, "id")
        ?? throw new MissingFieldException("ConditionalBranch.id");

    internal static CombatGuide BuildCombatGuide(EncounterModel encounter, IRunState runState, decimal hpMultiplier = 1m)
    {
        EncounterModel canonical = encounter.CanonicalInstance;
        string baseTitle = SafeLocText(canonical.Title, canonical.Id.Entry);
        string title = SpecialFightLogic.FormatTargetName(new[] { baseTitle }, hpMultiplier);
        string roomTypeLabel = canonical.RoomType switch
        {
            RoomType.Boss => "Boss",
            RoomType.Elite => "Elite",
            RoomType.Monster => canonical.IsWeak ? "Weak Pool" : "Regular Pool",
            _ => canonical.RoomType.ToString(),
        };

        bool variable = IsVariableEncounter(canonical);
        string goldRange = canonical.ShouldGiveRewards
            ? (canonical.MinGoldReward == canonical.MaxGoldReward
                ? $"{canonical.MinGoldReward}g"
                : $"{canonical.MinGoldReward}–{canonical.MaxGoldReward}g")
            : "None";

        Player? me = LocalContext.GetMe(runState);
        var (potionPct, potionText) = ComputePotionChance(me, runState, canonical.RoomType, canonical.ShouldGiveRewards);
        (double? rarePct, double? uncPct, double? comPct, string? pityText) = ComputeCardRarityBreakdown(me, canonical.RoomType, canonical.ShouldGiveRewards);
        string cardOddsText = rarePct.HasValue
            ? $"Rare {rarePct * 100:0.#}% | Uncommon {uncPct * 100:0.#}% | Common {comPct * 100:0.#}% ({pityText})"
            : "N/A";

        var monsters = new List<MonsterGuide>();
        var seenTypes = new HashSet<Type>();
        foreach (MonsterModel canonicalMonster in canonical.AllPossibleMonsters)
        {
            if (!seenTypes.Add(canonicalMonster.GetType()))
                continue;
            monsters.Add(BuildMonsterGuide(canonicalMonster, canonical, runState, hpMultiplier: hpMultiplier));
        }

        return new CombatGuide(
            title, roomTypeLabel, variable, goldRange, potionText, cardOddsText, monsters,
            potionPct, rarePct, uncPct, comPct, pityText);
    }

    internal static CombatGuide BuildMultiCombatGuide(
        IReadOnlyList<EncounterModel> encounters,
        IRunState runState,
        decimal hpMultiplier = 1m)
    {
        if (encounters.Count == 1)
            return BuildCombatGuide(encounters[0], runState, hpMultiplier);

        var names = new List<string>(encounters.Count);
        var monsters = new List<MonsterGuide>();
        var seenTypes = new HashSet<Type>();
        bool variable = false;

        foreach (EncounterModel enc in encounters)
        {
            EncounterModel canonical = enc.CanonicalInstance;
            names.Add(SafeLocText(canonical.Title, canonical.Id.Entry));
            if (IsVariableEncounter(canonical))
                variable = true;
            foreach (MonsterModel canonicalMonster in canonical.AllPossibleMonsters)
            {
                if (!seenTypes.Add(canonicalMonster.GetType()))
                    continue;
                monsters.Add(BuildMonsterGuide(canonicalMonster, canonical, runState, hpMultiplier: hpMultiplier));
            }
        }

        return new CombatGuide(
            SpecialFightLogic.FormatTargetName(names, hpMultiplier),
            $"Multi-Elite ({encounters.Count})",
            variable,
            "Practice",
            "N/A",
            "N/A",
            monsters);
    }

    internal static EventGuide BuildEventGuide(EventModel eventModel, IRunState runState)
    {
        EventModel canonical = eventModel.CanonicalInstance;
        string title = SafeLocText(canonical.Title, canonical.Id.Entry);
        // Never invoke CanonicalInstance InitialDescription getter directly: AncientEventModel and
        // several Act 2/3 events dereference Owner.RunState when RunManager.IsInProgress is true.
        var initialDescLoc = new LocString(
            canonical is AncientEventModel ? "ancients" : "events",
            $"{canonical.Id.Entry}.pages.INITIAL.description");
        // Supply only public inputs. Trial.CalculateVars would consume RNG to assign a number.
        switch (canonical)
        {
            case EndlessConveyor:
                initialDescLoc.Add(canonical.DynamicVars.Gold);
                break;
            case WuppyInTrouble:
                initialDescLoc.Add("IsMultiplayer", runState.Players.Count > 1);
                break;
            case Trial:
                initialDescLoc.Add("EntrantNumber", "?");
                break;
        }
        string desc = SafeLocText(initialDescLoc, "");

        GeneratedGuideData.Events.TryGetValue(canonical.GetType().Name, out EventStaticGuide? staticGuide);
        string allowedNote = staticGuide?.IsAllowedSummary ?? "";
        IReadOnlyList<string> opts = staticGuide?.OptionSummaries ?? Array.Empty<string>();

        CombatGuide? linkedCombat = null;
        if (canonical.CanonicalEncounter != null)
        {
            linkedCombat = BuildCombatGuide(canonical.CanonicalEncounter, runState);
        }
        else if (staticGuide != null && !string.IsNullOrEmpty(staticGuide.EncounterClass))
        {
            EncounterModel? enc = ModelDb.AllEncounters.FirstOrDefault(e => e.GetType().Name == staticGuide.EncounterClass);
            if (enc != null)
                linkedCombat = BuildCombatGuide(enc, runState);
        }

        return new EventGuide(title, desc, allowedNote, opts, linkedCombat);
    }

    internal static MonsterGuide BuildSingleMonsterGuide(
        MonsterModel monster,
        IRunState? runState,
        EncounterModel? encounter = null,
        MonsterMoveStateMachine? liveStateMachine = null,
        Creature? liveCreature = null)
    {
        MonsterModel target = liveStateMachine != null ? monster : monster.CanonicalInstance;
        return BuildMonsterGuide(target, encounter, runState, liveStateMachine, liveCreature);
    }

    private static MonsterGuide BuildMonsterGuide(
        MonsterModel monsterModel,
        EncounterModel? canonicalEncounter,
        IRunState? runState,
        MonsterMoveStateMachine? liveStateMachine = null,
        Creature? liveCreature = null,
        decimal hpMultiplier = 1m)
    {
        MonsterModel mutable = liveStateMachine != null ? monsterModel : monsterModel.ToMutable();
        // NibbitsWeak sets this before building the opener. Do the same on our preview copy.
        if (liveStateMachine == null && canonicalEncounter is NibbitsWeak && mutable is Nibbit nibbit)
            nibbit.IsAlone = true;
        MonsterModel canonicalRef = monsterModel.CanonicalInstance;
        string className = canonicalRef.GetType().Name;
        string name = SafeLocText(mutable.Title, className);

        int minHp = mutable.MinInitialHp;
        int maxHp = mutable.MaxInitialHp;
        int playerCount = runState?.Players.Count ?? 1;
        if (playerCount > 1 && canonicalEncounter != null && runState != null)
        {
            minHp = (int)Creature.ScaleHpForMultiplayer(minHp, canonicalEncounter, playerCount, runState.CurrentActIndex);
            maxHp = (int)Creature.ScaleHpForMultiplayer(maxHp, canonicalEncounter, playerCount, runState.CurrentActIndex);
        }
        if (hpMultiplier > 1m)
        {
            minHp = SpecialFightLogic.ScaleHp(minHp, hpMultiplier);
            maxHp = SpecialFightLogic.ScaleHp(maxHp, hpMultiplier);
        }

        GeneratedGuideData.Monsters.TryGetValue(className, out MonsterStaticGuide? staticGuide);
        IReadOnlyList<string> startingPowers = staticGuide?.StartingPowers ?? Array.Empty<string>();

        var moves = new List<MonsterMoveGuide>();
        var branches = new List<string>();
        var structuredBranches = new List<MonsterBranchGuide>();
        var stateLog = liveStateMachine?.StateLog.Select(state => new BehaviorHistoryEntry(state.Id, state.IsMove)).ToArray();
        string initialStateId = "";

        // All 122 STS2 MonsterModels build their MoveStateMachine cleanly without live Creature dereferencing;
        // if a third-party modded monster touches Creature/CombatState eagerly, fall back cleanly to static data.
        MonsterMoveStateMachine? sm = liveStateMachine;
        if (sm == null)
        {
            try
            {
                sm = (MonsterMoveStateMachine?)GenerateMoveStateMachineMethod.Invoke(mutable, null);
            }
            catch
            {
                sm = null;
            }
        }

        if (sm != null)
        {
            if (InitialStateField.GetValue(sm) is MonsterState initState)
                initialStateId = initState.Id;

            foreach (KeyValuePair<string, MonsterState> kv in sm.States)
            {
                if (kv.Value is MoveState ms)
                {
                    (string intentsText, List<MoveIntentIconSpec> specs) = FormatIntentsAndSpecs(ms.Intents, liveCreature);
                    MoveIntentKind primaryKind = ClassifyIntent(ms.Intents);
                    string? details = null;
                    staticGuide?.MoveDetails.TryGetValue(ms.StateId, out details);
                    string rawNext = ms.FollowUpState?.Id ?? ms.FollowUpStateId ?? "";
                    string next = rawNext;
                    if (ms.MustPerformOnceBeforeTransitioning && !string.IsNullOrEmpty(next))
                        next += " (once first)";
                    moves.Add(new MonsterMoveGuide(
                        ms.StateId,
                        intentsText,
                        details ?? "",
                        next,
                        DisplayName: MonsterPatternLogic.HumanizeStateName(ms.StateId),
                        PrimaryIntent: primaryKind,
                        NextStateId: rawNext,
                        MustPerformOnce: ms.MustPerformOnceBeforeTransitioning,
                        IntentSpecs: specs));
                }
                else if (kv.Value is RandomBranchState rbs)
                {
                    var options = rbs.States.Select(sw => (Rule: sw, Weight: Math.Max(0f, sw.GetWeight()))).ToArray();
                    float totalWeight = options.Sum(option => option.Weight);

                    var opts = new List<string>();
                    var structOpts = new List<MonsterRandomOption>();
                    foreach (var (sw, w) in options)
                    {
                        double prob = totalWeight > 0f ? w / (double)totalWeight : 0.0;
                        string pct = totalWeight > 0f ? $"{prob * 100.0:0.#}%" : "?%";
                        string repeatRule = sw.repeatType switch
                        {
                            MoveRepeatType.CannotRepeat => "no repeat",
                            MoveRepeatType.UseOnlyOnce => "once",
                            MoveRepeatType.CanRepeatXTimes => $"max {sw.maxTimes}x",
                            MoveRepeatType.CanRepeatForever => "any repeat",
                            _ => sw.repeatType.ToString(),
                        };
                        string cd = sw.cooldown > 0 ? $", cd {sw.cooldown}" : "";
                        opts.Add($"{sw.stateId} ({pct}, {repeatRule}{cd})");
                        structOpts.Add(new MonsterRandomOption(
                            sw.stateId,
                            MonsterPatternLogic.HumanizeStateName(sw.stateId),
                            prob,
                            $"{repeatRule}{cd}",
                            sw.repeatType,
                            sw.maxTimes,
                            sw.cooldown,
                            w));
                    }
                    branches.Add($"Random [{rbs.Id}]: " + string.Join(" | ", opts));
                    structuredBranches.Add(new MonsterBranchGuide(rbs.Id, IsRandom: true, structOpts, Array.Empty<string>(), ""));
                }
                else if (kv.Value is ConditionalBranchState cbs)
                {
                    var targets = new List<string>();
                    if (ConditionalStatesGetter.Invoke(cbs, null) is IList branchList)
                    {
                        foreach (object? item in branchList)
                        {
                            if (item != null && ConditionalBranchIdField.GetValue(item) is string tid)
                                targets.Add(tid);
                        }
                    }
                    var conditions = MonsterPatternLogic.ParsePerTargetBranchConditions(staticGuide?.BranchConditions, cbs.BranchId);
                    string condHint = string.Join(", ", targets.Where(conditions.ContainsKey)
                        .Select(id => $"{conditions[id]} → {MonsterPatternLogic.HumanizeStateName(id)}"));
                    string condSuffix = string.IsNullOrEmpty(condHint) ? "" : $" ({condHint})";
                    branches.Add($"Condition [{cbs.BranchId}] -> {string.Join(" / ", targets)}{condSuffix}");
                    structuredBranches.Add(new MonsterBranchGuide(
                        cbs.BranchId,
                        IsRandom: false,
                        Array.Empty<MonsterRandomOption>(),
                        targets.Select(MonsterPatternLogic.HumanizeStateName).ToList(),
                        condHint,
                        ConditionalTargetIds: targets));
                }
            }
        }
        else if (staticGuide != null)
        {
            foreach (var (mvId, detail) in staticGuide.MoveDetails)
                moves.Add(new MonsterMoveGuide(mvId, "Move", detail, "", DisplayName: MonsterPatternLogic.HumanizeStateName(mvId)));
            foreach (string bc in staticGuide.BranchConditions)
                branches.Add(bc);
        }

        return new MonsterGuide(
            className, name, minHp, maxHp, initialStateId, startingPowers, moves, branches,
            CanonicalMonster: canonicalRef,
            StructuredBranches: structuredBranches,
            StateLog: stateLog,
            RawBranchConditions: staticGuide?.BranchConditions,
            AscensionLevel: runState?.AscensionLevel);
    }

    private static (string Summary, List<MoveIntentIconSpec> Specs) FormatIntentsAndSpecs(
        IReadOnlyList<AbstractIntent> intents,
        Creature? liveOwner)
    {
        if (intents.Count == 0)
            return ("None", new List<MoveIntentIconSpec>());

        var parts = new List<string>(intents.Count);
        var specs = new List<MoveIntentIconSpec>(intents.Count);
        IReadOnlyList<Creature> liveTargets = liveOwner?.CombatState != null
            ? liveOwner.CombatState.Players.Select(p => p.Creature).ToList()
            : Array.Empty<Creature>();

        foreach (AbstractIntent intent in intents)
        {
            switch (intent)
            {
                case MultiAttackIntent multi:
                {
                    int baseDmg = SafeEval(() => (int)(multi.DamageCalc?.Invoke() ?? 0m), -1);
                    bool hasLive = liveOwner?.CombatState != null && liveTargets.Count > 0;
                    int liveDmg = hasLive
                        ? SafeEval(() => multi.GetSingleDamage(liveTargets, liveOwner!), -1)
                        : baseDmg;
                    int rep = SafeEval(() => multi.Repeats, -1);
                    if (hasLive && liveDmg < 0)
                    {
                        string unkLbl = rep > 0 ? $"? × {rep} damage" : "? damage";
                        parts.Add(unkLbl);
                        specs.Add(new MoveIntentIconSpec(multi.IntentType, unkLbl, -1, -1, Math.Max(1, rep), 0));
                    }
                    else if (!hasLive && liveDmg <= 0)
                    {
                        string dynLbl = rep > 0 ? $"?×{rep}" : "Scaling";
                        parts.Add(rep > 0 ? $"Attack ?×{rep} (scaling)" : "Multi-Attack (scaling)");
                        specs.Add(new MoveIntentIconSpec(multi.IntentType, dynLbl, -1, -1, Math.Max(1, rep), 0));
                    }
                    else
                    {
                        string label = (liveDmg >= 0 && rep > 0) ? $"{liveDmg}×{rep} ({liveDmg * rep})" : "Multi";
                        parts.Add((liveDmg >= 0 && rep > 0) ? $"Attack {liveDmg}×{rep} ({liveDmg * rep})" : "Multi-Attack");
                        specs.Add(new MoveIntentIconSpec(multi.IntentType, label, liveDmg, baseDmg, Math.Max(1, rep), 0));
                    }
                    break;
                }
                case SingleAttackIntent single:
                {
                    int baseDmg = SafeEval(() => (int)(single.DamageCalc?.Invoke() ?? 0m), -1);
                    bool hasLive = liveOwner?.CombatState != null && liveTargets.Count > 0;
                    int liveDmg = hasLive
                        ? SafeEval(() => single.GetSingleDamage(liveTargets, liveOwner!), -1)
                        : baseDmg;
                    if (hasLive && liveDmg < 0)
                    {
                        bool isDeathBlow = single.IntentType == IntentType.DeathBlow;
                        string unkLbl = isDeathBlow ? "Death Blow (?)" : "? damage";
                        parts.Add(unkLbl);
                        specs.Add(new MoveIntentIconSpec(single.IntentType, unkLbl, -1, -1, 1, 0));
                    }
                    else if (!hasLive && liveDmg <= 0)
                    {
                        bool isDeathBlow = single.IntentType == IntentType.DeathBlow;
                        string dynLbl = isDeathBlow ? "Death Blow (scaling)" : "Attack (scaling)";
                        parts.Add(dynLbl);
                        specs.Add(new MoveIntentIconSpec(single.IntentType, dynLbl, -1, -1, 1, 0));
                    }
                    else
                    {
                        string label = liveDmg >= 0 ? $"{liveDmg}" : "Attack";
                        parts.Add(liveDmg >= 0 ? $"Attack {liveDmg}" : "Attack");
                        specs.Add(new MoveIntentIconSpec(single.IntentType, label, liveDmg, baseDmg, 1, 0));
                    }
                    break;
                }
                case StatusIntent status:
                {
                    int count = SafeEval(() => status.CardCount, 1);
                    string label = $"{count} Status";
                    parts.Add(label);
                    specs.Add(new MoveIntentIconSpec(status.IntentType, label, -1, -1, 0, count));
                    break;
                }
                default:
                {
                    string lbl = intent.IntentType switch
                    {
                        IntentType.Defend => "Block",
                        IntentType.DebuffStrong => "Strong Debuff",
                        IntentType.CardDebuff => "Card Debuff",
                        IntentType.DeathBlow => "Death Blow",
                        IntentType.StatusCard => "Status",
                        _ => intent.IntentType.ToString(),
                    };
                    parts.Add(lbl);
                    specs.Add(new MoveIntentIconSpec(intent.IntentType, lbl, -1, -1, 0, 0));
                    break;
                }
            }
        }
        return (string.Join(" + ", parts), specs);
    }

    private static MoveIntentKind ClassifyIntent(IReadOnlyList<AbstractIntent> intents)
    {
        if (intents.Count == 0)
            return MoveIntentKind.Unknown;
        foreach (AbstractIntent intent in intents)
        {
            if (intent is MultiAttackIntent) return MoveIntentKind.MultiAttack;
            if (intent is SingleAttackIntent) return MoveIntentKind.Attack;
        }
        foreach (AbstractIntent intent in intents)
        {
            if (intent is StatusIntent) return MoveIntentKind.Status;
            string name = intent.IntentType.ToString();
            if (name.Contains("Debuff", StringComparison.OrdinalIgnoreCase)) return MoveIntentKind.Debuff;
            if (name.Contains("Defend", StringComparison.OrdinalIgnoreCase) || name.Contains("Block", StringComparison.OrdinalIgnoreCase)) return MoveIntentKind.Block;
            if (name.Contains("Buff", StringComparison.OrdinalIgnoreCase)) return MoveIntentKind.Buff;
            if (name.Contains("Summon", StringComparison.OrdinalIgnoreCase)) return MoveIntentKind.Summon;
            if (name.Contains("Escape", StringComparison.OrdinalIgnoreCase)) return MoveIntentKind.Escape;
            if (name.Contains("Sleep", StringComparison.OrdinalIgnoreCase) || name.Contains("Stun", StringComparison.OrdinalIgnoreCase)) return MoveIntentKind.Sleep;
        }
        return MoveIntentKind.Unknown;
    }

    private static (double? Chance, string Text) ComputePotionChance(Player? me, IRunState runState, RoomType roomType, bool shouldGiveRewards)
    {
        if (!shouldGiveRewards || me == null)
            return (null, "N/A");
        if (Hook.ShouldForcePotionReward(runState, me, roomType))
            return (1.0, "100% (guaranteed)");
        float baseCur = me.PlayerOdds.PotionReward.CurrentValue;
        float eliteExtra = roomType == RoomType.Elite ? PotionRewardOdds.eliteBonus * 0.5f : 0f;
        float total = Math.Clamp(baseCur + eliteExtra, 0f, 1f);
        string eliteNote = roomType == RoomType.Elite ? $" (base {baseCur * 100f:0.#}% + {eliteExtra * 100f:0.#}% Elite bonus)" : "";
        return (total, $"{total * 100f:0.#}%{eliteNote} | pity -10% on drop, +10% on miss");
    }

    private static (double? Rare, double? Uncommon, double? Common, string? PityText) ComputeCardRarityBreakdown(
        Player? me, RoomType roomType, bool shouldGiveRewards)
    {
        if (!shouldGiveRewards || me == null)
            return (null, null, null, null);
        if (roomType == RoomType.Boss)
            return (1.0, 0.0, 0.0, "Boss");
        float offset = me.PlayerOdds.CardRarity.CurrentValue;
        float baseRare = roomType == RoomType.Elite ? CardRarityOdds.EliteRareOdds : CardRarityOdds.RegularRareOdds;
        float baseUncommon = roomType == RoomType.Elite ? CardRarityOdds.eliteUncommonOdds : CardRarityOdds.regularUncommonOdds;
        var (rare, uncommon, common) = PublicDistributionMath.CardRollOdds(baseRare, baseUncommon, offset);
        string pity = $"pity {offset * 100f:+0.#;-0.#;0}%";
        return (rare, uncommon, common, pity);
    }

    private static T SafeEval<T>(Func<T> fn, T fallback)
    {
        try { return fn(); }
        catch { return fallback; }
    }

    private static bool IsVariableEncounter(EncounterModel canonical)
    {
        return canonical.GetType().Name is
            "BowlbugsNormal" or "BowlbugsWeak" or
            "CorpseSlugsNormal" or "CorpseSlugsWeak" or
            "DecimillipedeElite" or "FlyconidNormal" or
            "PunchOffEventEncounter" or "RubyRaidersNormal" or
            "ScrollsOfBitingNormal" or "ScrollsOfBitingWeak" or
            "SlimesNormal" or "SlimesWeak" or
            "SlitheringStranglerNormal" or "TwoTailedRatsNormal";
    }

    internal static string SafeLocText(LocString? loc, string fallback)
    {
        if (loc == null) return fallback;
        try
        {
            return loc.Exists() ? loc.GetFormattedText() : fallback;
        }
        catch
        {
            return fallback;
        }
    }
}
